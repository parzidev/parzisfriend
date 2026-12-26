using System;
using System.Collections.Generic;
using System.IO;

namespace ChefBot
{
    // A separate contextual bandit for competing jobs. Forced jobs never update
    // these values, and there is no simulated or replayed experience.
    internal sealed class DutyMemory
    {
        sealed class Value { internal int Count, Seen; internal float Mean; }
        readonly Dictionary<int, Value> values = new Dictionary<int, Value>();
        public int Updates { get; private set; }
        public static int Context(float[] state, bool ready, bool retry, bool blockedMeal, bool queue)
        {
            int risk = state[4] >= .75f ? 2 : state[4] >= .35f ? 1 : 0;
            return (ready ? 1 : 0) | (retry ? 2 : 0) | (blockedMeal ? 4 : 0) | (queue ? 8 : 0)
                | (risk << 4) | (state[2] < .26f ? 64 : 0) | (state[1] > 0 ? 128 : 0);
        }
        static bool ValidMask(int mask) => mask > 0 && (mask & ~15) == 0;
        static bool Competition(int mask) => ValidMask(mask) && (mask & (mask - 1)) != 0;
        static int Key(int context, int mask, int action) => (context << 6) | (mask << 2) | action;
        static int Scope(int key) => key & ~(48 << 6);
        int ScopeCount(int key)
        {
            int total = 0;
            foreach (var kv in values) if ((Scope(kv.Key) & ~3) == (Scope(key) & ~3)) total += kv.Value.Count;
            return total;
        }
        internal float Estimate(int context, int mask, int action, float[] prior)
        {
            float p = prior[action];
            p = float.IsNaN(p) || float.IsInfinity(p) ? 0 : Math.Max(-.2f, Math.Min(.2f, p));
            int key = Key(context, mask, action), total = ScopeCount(key);
            if (values.TryGetValue(key, out var v))
                return p + (v.Mean - p) * (float)Math.Pow(.94, Math.Max(0, total - v.Seen));
            // Transfer a modest prior only between risk buckets of the same job
            // competition; ready, retry and resource constraints stay distinct.
            float sum = 0, weight = 0;
            foreach (var kv in values) if (Scope(kv.Key) == Scope(key))
            {
                float w = (float)Math.Pow(.94, Math.Max(0, total - kv.Value.Seen));
                sum += kv.Value.Mean * w; weight += w;
            }
            if (weight == 0) return p;
            // A waiting follow-up plate is the same choice across patience buckets.
            // Give observed outcomes more weight than the network in this sparse case.
            float transfer = (context & 1) != 0 ? .8f : .35f;
            return (1f - transfer) * p + transfer * sum / weight;
        }
        public int Choose(int context, int mask, float[] networkValues, double exploreRoll, double choiceRoll, bool highRisk)
        {
            if (!ValidMask(mask) || context < 0 || context > 255 || networkValues == null || networkValues.Length < 4)
                throw new ArgumentException("Invalid duty choice");
            if (double.IsNaN(exploreRoll) || exploreRoll < 0 || exploreRoll >= 1 || double.IsNaN(choiceRoll) || choiceRoll < 0 || choiceRoll >= 1)
                throw new ArgumentOutOfRangeException("exploreRoll");
            int best = -1, count = 0;
            for (int a = 0; a < 4; a++) if ((mask & (1 << a)) != 0)
            {
                if (values.TryGetValue(Key(context, mask, a), out var v)) count += v.Count;
                if (best < 0 || Estimate(context, mask, a, networkValues) > Estimate(context, mask, best, networkValues)) best = a;
            }
            double epsilon = (highRisk ? .002 : .02) / (1 + count / 16.0);
            if (LearningSwitch.On && Competition(mask) && exploreRoll < epsilon)
            {
                var candidates = new List<int>();
                float bestValue = Estimate(context, mask, best, networkValues);
                for (int a = 0; a < 4; a++) if ((mask & (1 << a)) != 0
                    && (!highRisk || Estimate(context, mask, a, networkValues) >= bestValue - .15f)) candidates.Add(a);
                return candidates[(int)(choiceRoll * candidates.Count)];
            }
            return best;
        }
        public bool Observe(int context, int mask, int action, float reward)
        {
            if (!LearningSwitch.On) return false;
            if (context < 0 || context > 255 || !Competition(mask) || action < 0 || action > 3 || (mask & (1 << action)) == 0
                || float.IsNaN(reward) || float.IsInfinity(reward) || reward < -1 || reward > 1) return false;
            int key = Key(context, mask, action);
            if (!values.TryGetValue(key, out var v)) values[key] = v = new Value();
            // First result replaces the prior immediately; recent changed conditions
            // then have more influence than a long history of easier jobs.
            v.Seen = ScopeCount(key) + 1;
            v.Mean = v.Count == 0 ? reward : v.Mean + .65f * (reward - v.Mean);
            v.Count = Math.Min(1000000, v.Count + 1);
            if (Updates < int.MaxValue) Updates++;
            return true;
        }
        public string Summary => "DUTY_MEMORY updates=" + Updates + " values=" + values.Count + "\n";
        public void Save(string path)
        {
            string temp = path + ".tmp";
            using (var w = new BinaryWriter(File.Create(temp)))
            {
                w.Write(1); w.Write(Updates); w.Write(values.Count);
                foreach (var kv in values) { w.Write(kv.Key); w.Write(kv.Value.Count); w.Write(kv.Value.Seen); w.Write(kv.Value.Mean); }
            }
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }
        public void Load(string path)
        {
            if (!File.Exists(path)) return;
            try
            {
                var loaded = new Dictionary<int, Value>(); int updates;
                using (var r = new BinaryReader(File.OpenRead(path)))
                {
                    if (r.ReadInt32() != 1) return;
                    updates = r.ReadInt32(); int count = r.ReadInt32();
                    if (updates < 0 || count < 0 || count > 16384) return;
                    for (int i = 0; i < count; i++)
                    {
                        int key = r.ReadInt32(), n = r.ReadInt32(), seen = r.ReadInt32(); float mean = r.ReadSingle();
                        int mask = (key >> 2) & 15, action = key & 3;
                        if (key < 0 || key >= 16384 || !Competition(mask) || (mask & (1 << action)) == 0 || n <= 0 || n > 1000000 || seen <= 0 || seen > 16000000
                            || float.IsNaN(mean) || float.IsInfinity(mean) || mean < -1 || mean > 1 || loaded.ContainsKey(key)) return;
                        loaded.Add(key, new Value { Count = n, Seen = seen, Mean = mean });
                    }
                }
                values.Clear(); foreach (var kv in loaded) values.Add(kv.Key, kv.Value);
                Updates = updates;
            }
            catch (IOException) { }
            catch (ArgumentException) { }
        }
    }
}
