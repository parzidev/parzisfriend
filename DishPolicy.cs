using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ChefBot
{
    // Sparse online action values; traces survive individual waiter trips, not days.
    internal sealed class DishPolicy
    {
        sealed class Trace { internal string Key; internal float Weight = 1; internal double At, Started; }
        readonly Dictionary<string, float> priors = new Dictionary<string, float>();
        readonly Dictionary<string, float> values = new Dictionary<string, float>();
        readonly Dictionary<int, List<Trace>> traces = new Dictionary<int, List<Trace>>();
        internal int Updates { get; private set; }
        internal bool Dirty { get; private set; }
        string Key(string state, string action) => state + "|" + action;
        internal string Choose(string state, string[] legal, double explore, double sample)
        {
            if (legal.Length == 0) return null;
            if (LearningSwitch.On && explore < .12) return legal[Math.Min(legal.Length - 1, (int)(sample * legal.Length))];
            float best = legal.Max(a => Value(Key(state, a)));
            var ties = legal.Where(a => Math.Abs(Value(Key(state, a)) - best) < .00001f).ToArray();
            return ties[Math.Min(ties.Length - 1, (int)(sample * ties.Length))];
        }
        internal string Choose(string state, string[] legal, IDictionary<string, float> initial, double explore, double sample)
        {
            foreach(var action in legal)
                if(initial.TryGetValue(action,out float prior))priors[Key(state,action)]=prior;
            return Choose(state,legal,explore,sample);
        }
        // Estimates seed unseen choices only. Actual recovery/failure outcomes can
        // reverse them; they never grant a completion reward or force a station.
        internal static float StationPrior(bool batch, int loaded, int capacity, int reachableDirty,
            int clean, int demand, float travelSeconds, float collectSeconds, float cycleSeconds, int incoming = 0)
        {
            bool urgent=clean==0 || clean<demand;
            // Plates still in front of guests come back too. Without them a machine looks useless for every single
            // plate and is never loaded at all.
            int coming = urgent ? 0 : Math.Max(0, reachableDirty) + Math.Max(0, incoming);
            int count = batch
                ? Math.Min(Math.Max(1, capacity), Math.Max(0, loaded) + 1 + coming)
                : 1 + Math.Min(3, coming);
            int collections = batch ? Math.Max(0, count - loaded - 1) : count - 1;
            float first = travelSeconds + cycleSeconds;
            // Compare the same collection workload: a sink also requires trips for
            // subsequent plates. Only its processing time repeats for every plate.
            // A machine runs unattended: its cycle costs only what outlasts collecting the
            // next load. A sink holds the worker for every plate.
            float perPlate = (travelSeconds + collectSeconds * collections) / count
                + (batch ? Math.Max(0, cycleSeconds - collectSeconds * count) / count : cycleSeconds);
            return .7f / (1 + Math.Max(0, urgent ? first : perPlate) / 4f);
        }
        internal static double PriorSeconds(float prior) => 4 * (.7 / Math.Max(.01, prior) - 1);
        // A washed plate is worth the same wherever it was washed; what differs is how long it kept the worker busy.
        internal static float WashReward(float handSeconds) => .8f - .05f * Math.Max(0, Math.Min(10, handSeconds));
        float Value(string key)
        {
            if (values.TryGetValue(key, out var value)) return value;
            if (priors.TryGetValue(key, out var prior)) return prior;
            // Prefer useful cleanup initially; observed failures can reverse this preference.
            if (key.StartsWith("cycle-floor:", StringComparison.Ordinal) && key.EndsWith("|floor", StringComparison.Ordinal)) return .12f;
            int context = key.IndexOf(":capacity", StringComparison.Ordinal);
            int action = key.LastIndexOf('|');
            return context >= 0 && action > context ? Value(key.Substring(0, context) + key.Substring(action)) : 0;
        }
        internal void Begin(int agent, string state, string action, double now)
        {
            Observe(agent, -.015f, now);
            if (!traces.TryGetValue(agent, out var list)) traces[agent] = list = new List<Trace>();
            foreach (var t in list) t.Weight *= .8f;
            list.Add(new Trace { Key = Key(state, action), At = now, Started = now });
            if (list.Count > 24) list.RemoveAt(0);
        }
        internal void Observe(int agent, float reward, double now)
        {
            if (!LearningSwitch.On) return;
            if (!traces.TryGetValue(agent, out var list)) return;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var t = list[i];
                double elapsed = Math.Max(0, now - t.At);
                if (now - t.Started > 180 || t.Weight < .015f) { list.RemoveAt(i); continue; }
                float target = reward - (float)Math.Min(.25, elapsed * .002);
                values[t.Key] = Value(t.Key) + .18f * t.Weight * (target - Value(t.Key));
                t.At = now;
                t.Weight *= .92f;
                Updates++; Dirty = true;
            }
        }
        // This choice is judged by its own measured result alone, not by whatever happens to follow soonest.
        internal void Withdraw(int agent, string state, string action)
        { if (traces.TryGetValue(agent, out var list)) { string key = Key(state, action); list.RemoveAll(t => t.Key == key); } }
        internal static string[] FinishActions(bool canCollect)
            => canCollect ? new[] { "work", "defer" } : new[] { "work" };
        internal static string[] CycleActions(bool running, bool dishWork, bool mess)
            => running && !dishWork && mess ? new[] { "floor", "wait" } : new string[0];
        internal static string[] CycleActions(bool running, bool dishWork, bool mess, int consecutiveWaits)
            => !running || dishWork || !mess ? new string[0]
                : consecutiveWaits > 0 ? new[] { "floor" } : new[] { "floor", "wait" };
        internal static float FloorReward(bool cleaned, bool interrupted, bool waited, bool messRemains,
            bool toolReturned, double seconds)
            => (cleaned ? .8f : interrupted ? 0 : waited ? (messRemains ? -.2f : 0) : -.35f)
                - (toolReturned ? 0 : .2f) - (float)Math.Min(.25, Math.Max(0, seconds) * .006);
        // A completed floor episode has its own outcome, not the plate-recovery eligibility trace.
        internal void Complete(string state, string action, float reward)
        {
            if (!LearningSwitch.On) return;
            string key = Key(state, action);
            values[key] = Value(key) + .18f * (reward - Value(key));
            Updates++; Dirty = true;
        }
        internal void Reset() => traces.Clear();
        static bool StorageError(Exception error) => error is IOException || error is UnauthorizedAccessException
            || error is ArgumentException || error is NotSupportedException || error is System.Security.SecurityException;
        internal void Save(string path)
        {
            string temporary = null;
            try
            {
                string folder = Path.GetDirectoryName(Path.GetFullPath(path));
                Directory.CreateDirectory(folder);
                temporary = Path.Combine(folder, ".dish-" + Guid.NewGuid().ToString("N") + ".tmp");
                using (var w = new BinaryWriter(File.Create(temporary)))
                {
                    w.Write(1); w.Write(values.Count);
                    foreach (var pair in values) { w.Write(pair.Key); w.Write(pair.Value); }
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
                Dirty = false;
            }
            catch (Exception error) when (StorageError(error)) { }
            finally
            {
                if (temporary != null)
                    try { if (File.Exists(temporary)) File.Delete(temporary); }
                    catch (Exception error) when (StorageError(error)) { }
            }
        }
        internal void Load(string path)
        {
            if (!File.Exists(path)) return;
            try
            {
                var loaded = new Dictionary<string, float>();
                using (var r = new BinaryReader(File.OpenRead(path)))
                {
                    if (r.ReadInt32() != 1) return;
                    int count = r.ReadInt32(); if (count < 0 || count > 100000) return;
                    for (int i = 0; i < count; i++)
                    {
                        string k = r.ReadString(); float v = r.ReadSingle();
                        if (k.Length > 512 || float.IsNaN(v) || float.IsInfinity(v)) return;
                        loaded[k] = v;
                    }
                    if (r.BaseStream.Position != r.BaseStream.Length) return;
                }
                values.Clear(); foreach (var p in loaded) values[p.Key] = p.Value; Dirty = false;
            }
            catch (Exception error) when (StorageError(error) || error is FormatException) { }
        }
        internal string Dump() => "Dish learning: " + Updates + " updates, " + values.Count + " values\n";
    }
}
