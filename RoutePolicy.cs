using System;
using System.Collections.Generic;
using System.IO;

namespace ChefBot
{
    // Costs are seconds. Only measured first-leg walking trains the model; onward
    // steps affect planning but are never credited as observed movement.
    internal sealed class RoutePolicy
    {
        internal static int Turns<T>(IEnumerable<T> cells, Func<T,T,T> delta)
        {
            int turns = 0, count = 0;
            T last = default(T), direction = default(T);
            foreach (var cell in cells)
            {
                if (count > 0)
                {
                    var next = delta(cell, last);
                    if (count > 1 && !EqualityComparer<T>.Default.Equals(next, direction)) turns++;
                    direction = next;
                }
                last = cell;
                count++;
            }
            return turns;
        }
        sealed class Sample { public float Value; public int Count; }
        readonly Dictionary<string, Sample> delays = new Dictionary<string, Sample>();
        readonly Dictionary<string, Sample> paces = new Dictionary<string, Sample>();
        public int Updates { get; private set; }
        internal bool Dirty { get; private set; }
        const float InitialPace = .35f;
        static bool Finite(float x) => !float.IsNaN(x) && !float.IsInfinity(x);
        static float Clamp(float x, float lo, float hi) => Math.Max(lo, Math.Min(hi, x));
        static string Scope(string layout, string role) => layout + "|" + role;
        static string Key(string layout, string role, string approach) => Scope(layout, role) + "|" + approach;
        float Pace(string layout, string role) => paces.TryGetValue(Scope(layout, role), out var p) ? p.Value : InitialPace;
        public float Cost(string layout, string role, string approach, int steps, int next = 0)
        {
            if (steps < 0 || next < 0) return float.PositiveInfinity;
            float delay = delays.TryGetValue(Key(layout, role, approach), out var d) ? d.Value : 0;
            return Math.Max(0, ((float)steps + next) * Pace(layout, role) + (steps > 0 ? delay : 0));
        }
        public bool Observe(string layout, string role, string approach, int steps, float seconds, bool reached, float alternative = float.NaN, float onward = 0)
        {
            if (!LearningSwitch.On) return false;
            if (steps <= 0 || steps > 10000 || !Finite(seconds) || seconds < .05f || seconds > 120f
                || string.IsNullOrEmpty(layout) || string.IsNullOrEmpty(role) || string.IsNullOrEmpty(approach)) return false;
            float pace = Pace(layout, role);
            float excess = Clamp(seconds - steps * pace, -steps * pace * .5f, 12f);
            if (reached && Finite(alternative) && alternative >= 0 && Finite(onward) && onward >= 0)
                excess = Clamp(excess + .25f * Clamp(seconds + onward - alternative, 0, 4f), -steps * pace * .5f, 12f);
            // A failed walk is evidence of an obstructed approach, never a faster pace.
            if (!reached) excess = Math.Max(2f, excess);
            Update(delays, Key(layout, role, approach), excess, 0f);
            if (reached) Update(paces, Scope(layout, role), Clamp(seconds / steps, .1f, .8f), InitialPace);
            Updates++; Dirty = true;
            return true;
        }
        // Path comparisons already update their executed delay; only pace and the
        // actual-walk count remain when there is no enclosing target observation.
        public bool ObservePace(string layout, string role, int steps, float seconds)
        {
            if (!LearningSwitch.On) return false;
            if (steps <= 0 || steps > 10000 || !Finite(seconds) || seconds < .05f || seconds > 120f
                || string.IsNullOrEmpty(layout) || string.IsNullOrEmpty(role)) return false;
            Update(paces, Scope(layout, role), Clamp(seconds / steps, .1f, .8f), InitialPace);
            Updates++; Dirty = true;
            return true;
        }
        // Correct only the executed path's forecast. The alternative is a frozen
        // forecast, never an observation; global walking pace is trained by EndRoute.
        public bool Compare(string layout, string role, string path, int steps, float seconds,
            float expected, float alternative, bool reached = true)
        {
            if (!LearningSwitch.On) return false;
            if (steps <= 0 || !Finite(seconds) || seconds < .05f || seconds > 120f
                || !Finite(expected) || !Finite(alternative) || expected < 0 || alternative < 0) return false;
            float error = seconds - expected;
            float regret = Clamp(seconds - alternative, 0, 4f);
            if (!reached) error = Math.Max(2f, error);
            string key = Key(layout, role, path);
            float prior = delays.TryGetValue(key, out var old) ? old.Value : 0;
            Update(delays, key, Clamp(prior + error + .25f * regret, -steps * Pace(layout, role) * .5f, 12f), 0);
            return true;
        }
        public float EdgeDelay(string layout, string role, string edge)
            => delays.TryGetValue(Key(layout, role, "edge:" + edge), out var sample) ? Math.Max(0, sample.Value) : 0;
        public void ObserveEdge(string layout, string role, string edge, bool clear)
        {
            if (!LearningSwitch.On) return;
            string key = Key(layout, role, "edge:" + edge);
            if (clear && !delays.ContainsKey(key)) return;
            // A measured blockage affects every candidate sharing this directed edge.
            // Successful traversal gradually removes it; neither event trains pace/count.
            Update(delays, key, clear ? 0 : 8f, 0);
            Dirty = true;
        }
        static void Update(Dictionary<string, Sample> map, string key, float value, float prior)
        {
            if (!map.TryGetValue(key, out var sample))
            {
                if (map.Count >= 8192) return;
                map[key] = sample = new Sample { Value = prior };
            }
            sample.Value += .25f * (value - sample.Value);
            sample.Count = Math.Min(1000000, sample.Count + 1);
        }
        public void Save(string path)
        {
            string temp = path + ".tmp";
            try
            {
                using (var w = new BinaryWriter(File.Create(temp)))
                {
                    w.Write(1); w.Write(Updates); Write(w, paces); Write(w, delays);
                }
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
                Dirty = false;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        static void Write(BinaryWriter w, Dictionary<string, Sample> data)
        {
            w.Write(data.Count);
            foreach (var pair in data) { w.Write(pair.Key); w.Write(pair.Value.Value); w.Write(pair.Value.Count); }
        }
        static Dictionary<string, Sample> Read(BinaryReader r, bool pace)
        {
            int count = r.ReadInt32();
            if (count < 0 || count > 8192) throw new InvalidDataException();
            var result = new Dictionary<string, Sample>();
            for (int i = 0; i < count; i++)
            {
                string key = r.ReadString(); float value = r.ReadSingle(); int updates = r.ReadInt32();
                if (key.Length > 512 || !Finite(value) || value < (pace ? .1f : -5000f)
                    || value > (pace ? .8f : 12f) || updates < 1 || updates > 1000000) throw new InvalidDataException();
                result.Add(key, new Sample { Value = value, Count = updates });
            }
            return result;
        }
        public bool Load(string path)
        {
            try
            {
                using (var r = new BinaryReader(File.OpenRead(path)))
                {
                    if (r.ReadInt32() != 1) return false;
                    int updates = r.ReadInt32(); if (updates < 0) return false;
                    var p = Read(r, true); var d = Read(r, false);
                    if (r.BaseStream.Position != r.BaseStream.Length) return false;
                    paces.Clear(); delays.Clear();
                    foreach (var pair in p) paces.Add(pair.Key, pair.Value);
                    foreach (var pair in d) delays.Add(pair.Key, pair.Value);
                    Updates = updates; Dirty = false;
                    return true;
                }
            }
            catch (Exception) { return false; }
        }
    }
}
