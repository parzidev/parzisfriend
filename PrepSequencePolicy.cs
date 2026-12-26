using System;
using System.Collections.Generic;
using System.IO;

namespace ChefBot
{
    // Each observation is the elapsed time to hand off the entire initial set.
    // Only the executed first choice receives evidence.
    internal sealed class PrepSequencePolicy
    {
        sealed class Sample { public string Context, First; public float Value; public int Count; }
        readonly Dictionary<string, Sample> data = new Dictionary<string, Sample>();
        const int Capacity = 8192;
        public int Updates { get; private set; }
        static bool Valid(string key) => !string.IsNullOrEmpty(key) && key.Length <= 512;
        static bool Duration(float seconds) => !float.IsNaN(seconds) && !float.IsInfinity(seconds) && seconds >= .05f && seconds <= 600f;
        static string Key(string context, string first) => context.Length + ":" + context + first;
        public int Samples(string context, string first)
            => Valid(context) && Valid(first) && data.TryGetValue(Key(context, first), out var sample) ? sample.Count : 0;
        public float Estimate(string context, string first)
            => Valid(context) && Valid(first) && data.TryGetValue(Key(context, first), out var sample) ? sample.Value : float.NaN;

        public string Choose(string context, IList<string> options, bool explore)
        {
            if (options == null) return null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string fallback = null, best = null, least = null;
            float cost = float.PositiveInfinity;
            int minimum = int.MaxValue;
            long total = 0;
            foreach (string option in options)
            {
                if (!Valid(option) || !seen.Add(option)) continue;
                if (fallback == null) fallback = option;
                int count = Samples(context, option);
                total += count;
                if (count < minimum) { minimum = count; least = option; }
                float estimate = Estimate(context, option);
                if (estimate < cost) { cost = estimate; best = option; }
            }
            // Three balanced warm-up observations per action, then at most one
            // exploratory decision per sixteen completed observations. Rushes
            // always use the best observed action, or original order when cold.
            if (LearningSwitch.On && explore && Valid(context) && least != null &&
                (minimum < 3 || total % 16 == 0)) return least;
            return best ?? fallback;
        }

        public bool Observe(string context, string first, float seconds)
        {
            if (!LearningSwitch.On) return false;
            if (!Valid(context) || !Valid(first) || !Duration(seconds)) return false;
            string key = Key(context, first);
            if (!data.TryGetValue(key, out var sample))
            {
                if (data.Count >= Capacity) return false;
                data.Add(key, sample = new Sample { Context = context, First = first, Value = seconds });
            }
            else sample.Value += .25f * (seconds - sample.Value);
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
                    { w.Write(s.Context); w.Write(s.First); w.Write(s.Value); w.Write(s.Count); }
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
                        var s = new Sample { Context = r.ReadString(), First = r.ReadString(), Value = r.ReadSingle(), Count = r.ReadInt32() };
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
