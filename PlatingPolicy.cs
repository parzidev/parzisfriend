using System;
using System.Collections.Generic;
using System.IO;

namespace ChefBot
{
    // Each observation is elapsed time from holding the base through handoff.
    // Only the executed first choice receives evidence.
    internal sealed class PlatingPolicy
    {
        sealed class Sample { public string Context, First; public float Value; public int Count; public bool Failed; }
        readonly Dictionary<string, Sample> data = new Dictionary<string, Sample>();
        const int Capacity = 8192;
        public int Updates { get; private set; }
        static bool Valid(string key) => !string.IsNullOrEmpty(key) && key.Length <= 512;
        static bool Duration(float seconds) => !float.IsNaN(seconds) && !float.IsInfinity(seconds) && seconds >= .05f && seconds <= 620f;
        static string Key(string context, string first) => context.Length + ":" + context + first;
        public int Samples(string context, string first)
            => Valid(context) && Valid(first) && data.TryGetValue(Key(context, first), out var sample) ? sample.Count : 0;
        public bool Failed(string context, string choice)
            => Valid(context) && Valid(choice) && data.TryGetValue(Key(context, choice), out var sample) && sample.Failed;
        public float Estimate(string context, string first)
            => Valid(context) && Valid(first) && data.TryGetValue(Key(context, first), out var sample) ? sample.Value : float.NaN;

        // Travel is a cold-start ranking only. Learned costs are complete elapsed
        // outcomes, so they are never compared directly with travel seconds.
        public string Choose(string context, IList<string> counters, IList<float> predictedSeconds, bool explore)
        {
            if (counters == null) return null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string fallback = null, unknown = null, best = null, least = null;
            float travel = float.PositiveInfinity, unknownTravel = float.PositiveInfinity, cost = float.PositiveInfinity, leastTravel = float.PositiveInfinity;
            int minimum = int.MaxValue;
            long total = 0;
            for (int index = 0; index < counters.Count; index++)
            {
                string counter = counters[index];
                if (!Valid(counter) || !seen.Add(counter)) continue;
                float prediction = predictedSeconds != null && index < predictedSeconds.Count ? predictedSeconds[index] : float.NaN;
                if (float.IsNaN(prediction) || float.IsInfinity(prediction) || prediction < 0) continue;
                if (fallback == null || prediction < travel) { fallback = counter; travel = prediction; }
                int count = Samples(context, counter);
                total += count;
                if (count < minimum || (count == minimum && prediction < leastTravel))
                { minimum = count; least = counter; leastTravel = prediction; }
                if (count == 0 && (unknown == null || prediction < unknownTravel)) { unknown = counter; unknownTravel = prediction; }
                float estimate = Estimate(context, counter);
                if (estimate < cost) { cost = estimate; best = counter; }
            }
            // Long detours receive only sparse trials. Warm-up is restricted to
            // nearby counters and tied sample counts prefer the shortest trip.
            if (LearningSwitch.On && explore && Valid(context) && least != null)
            {
                if (total > 0 && total % 16 == 0) return least;
                string safe = null;
                int safeCount = 2;
                float safeTravel = float.PositiveInfinity;
                for (int i = 0; i < counters.Count; i++)
                {
                    float prediction = predictedSeconds != null && i < predictedSeconds.Count ? predictedSeconds[i] : float.NaN;
                    if (!Valid(counters[i]) || float.IsNaN(prediction) || float.IsInfinity(prediction) || prediction < 0 || prediction > travel * 1.75f + .25f) continue;
                    int count = Samples(context, counters[i]);
                    if (count < safeCount || (count == safeCount && count < 2 && prediction < safeTravel))
                    { safe = counters[i]; safeCount = count; safeTravel = prediction; }
                }
                if (safe != null) return safe;
            }
            if (best != null && unknown != null && data[Key(context, best)].Failed) return unknown;
            if (best != null && unknown != null)
            {
                int bestIndex = counters.IndexOf(best);
                float bestTravel = predictedSeconds != null && bestIndex < predictedSeconds.Count ? predictedSeconds[bestIndex] : float.NaN;
                // Until alternatives have observations, a material travel saving is
                // usable evidence. Compare travel with travel, never elapsed cost.
                if (!float.IsNaN(bestTravel) && !float.IsInfinity(bestTravel) && bestTravel >= 0 && unknownTravel + 2f < bestTravel)
                    return unknown;
            }
            return best ?? fallback;
        }

        public bool Observe(string context, string first, float seconds, bool success)
        {
            if (!LearningSwitch.On) return false;
            if (!Valid(context) || !Valid(first) || !Duration(seconds) || seconds > 600f) return false;
            float outcome = success ? seconds : seconds + Math.Max(12f, Math.Min(20f, seconds));
            string key = Key(context, first);
            if (!data.TryGetValue(key, out var sample))
            {
                if (data.Count >= Capacity) return false;
                data.Add(key, sample = new Sample { Context = context, First = first, Value = outcome, Failed = !success });
            }
            else
            {
                // A bad chosen action loses priority immediately; recovery is gradual.
                sample.Value += (outcome > sample.Value ? .8f : .25f) * (outcome - sample.Value);
                sample.Failed = !success;
            }
            sample.Count = Math.Min(1000000, sample.Count + 1);
            Updates = Math.Min(int.MaxValue - 1, Updates) + 1;
            return true;
        }

        public void Save(string path)
        {
            string temp = path + ".tmp";
            try
            {
                using (var w = new BinaryWriter(File.Create(temp)))
                {
                    w.Write(1); w.Write(Updates); w.Write(data.Count);
                    foreach (var s in data.Values)
                    { w.Write(s.Context); w.Write(s.First); w.Write(s.Value); w.Write(s.Count); w.Write(s.Failed); }
                }
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public bool Load(string path)
        {
            try
            {
                using (var stream = File.OpenRead(path))
                using (var r = new BinaryReader(stream))
                {
                    if (stream.Length > 32 * 1024 * 1024 || r.ReadInt32() != 1) return false;
                    int updates = r.ReadInt32(), count = r.ReadInt32();
                    if (updates < 0 || count < 0 || count > Capacity || updates < count) return false;
                    var loaded = new Dictionary<string, Sample>();
                    for (int i = 0; i < count; i++)
                    {
                        var s = new Sample { Context = r.ReadString(), First = r.ReadString(), Value = r.ReadSingle(), Count = r.ReadInt32(), Failed = r.ReadBoolean() };
                        if (!Valid(s.Context) || !Valid(s.First) || !Duration(s.Value) || s.Count < 1 || s.Count > 1000000 || s.Count > updates) return false;
                        loaded.Add(Key(s.Context, s.First), s);
                    }
                    if (stream.Position != stream.Length) return false;
                    data.Clear();
                    foreach (var pair in loaded) data.Add(pair.Key, pair.Value);
                    Updates = updates;
                    return true;
                }
            }
            catch (Exception) { return false; }
        }
    }
}
