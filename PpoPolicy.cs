using System;
using System.Collections.Generic;
using System.IO;

namespace ChefBot
{
    // Shared role-conditioned actor/critic. Rollouts must finish before Update.
    internal sealed class PpoPolicy
    {
        const int Inputs = 14, Hidden = 32, Actions = 4;
        const int Head = Inputs * Hidden + Hidden, ValueHead = Head + Hidden * Actions + Actions;
        const int Count = ValueHead + Hidden + 1;
        const float Gamma = .99f, Lambda = .95f, Clip = .2f;
        readonly object gate = new object();
        readonly float[] weights = new float[Count], moment = new float[Count], variance = new float[Count];
        int optimizerSteps;
        public int Updates { get; private set; }
        // Preserve the original format for starter models and supervised campaigns.
        internal int LastServiceDay { get; private set; } = -1;
        internal bool CanLearnDay(int day) => day >= 0 && day > LastServiceDay;
        internal void MarkServiceDay(int day)
        {
            if (!CanLearnDay(day)) throw new InvalidOperationException("Already scored.");
            LastServiceDay = day;
        }
        public sealed class Step
        {
            public int Role, Action, Mask;
            public float[] State;
            public float Reward, LogP, Value;
        }
        sealed class Sample { public Step Step; public float Advantage, Return; }
        public PpoPolicy(int seed)
        {
            var random = new Random(seed);
            for (int i = 0; i < Inputs * Hidden; i++) weights[i] = (float)((random.NextDouble() * 2 - 1) * Math.Sqrt(6.0 / (Inputs + Hidden)));
            for (int i = Head; i < Head + Hidden * Actions; i++) weights[i] = (float)((random.NextDouble() * 2 - 1) * .02);
            for (int i = ValueHead; i < ValueHead + Hidden; i++) weights[i] = (float)((random.NextDouble() * 2 - 1) * .1);
        }
        static bool Finite(float n) { return !float.IsNaN(n) && !float.IsInfinity(n); }
        static void Validate(int role, float[] state, int mask)
        {
            if (role < 0 || role >= 8 || state == null || (state.Length != 5 && state.Length != 6) || mask <= 0 || (mask & ~15) != 0) throw new ArgumentException("Invalid PPO observation or mask.");
            foreach (float x in state) if (!Finite(x)) throw new ArgumentException("Nonfinite PPO observation.");
        }
        static float[] Input(int role, float[] state)
        {
            var x = new float[Inputs];
            for (int i = 0; i < state.Length; i++) x[i] = Math.Max(-10, Math.Min(10, state[i]));
            x[6 + role] = 1;
            return x;
        }
        void Forward(float[] x, int mask, out float[] h, out float[] p, out float value)
        {
            h = new float[Hidden]; p = new float[Actions];
            for (int j = 0; j < Hidden; j++)
            {
                float z = weights[Inputs * Hidden + j];
                for (int i = 0; i < Inputs; i++) z += x[i] * weights[i * Hidden + j];
                h[j] = (float)Math.Tanh(z);
            }
            float max = float.NegativeInfinity;
            for (int a = 0; a < Actions; a++)
            {
                if ((mask & (1 << a)) == 0) continue;
                float z = weights[Head + Hidden * Actions + a];
                for (int j = 0; j < Hidden; j++) z += h[j] * weights[Head + j * Actions + a];
                p[a] = z; max = Math.Max(max, z);
            }
            float total = 0;
            for (int a = 0; a < Actions; a++) { p[a] = (mask & (1 << a)) == 0 ? 0 : (float)Math.Exp(p[a] - max); total += p[a]; }
            for (int a = 0; a < Actions; a++) p[a] /= total;
            value = weights[Count - 1];
            for (int j = 0; j < Hidden; j++) value += h[j] * weights[ValueHead + j];
        }
        public int Choose(int role, float[] state, int mask, double roll, out float logp, out float value)
        {
            Validate(role, state, mask);
            if (double.IsNaN(roll) || double.IsInfinity(roll)) throw new ArgumentException("Invalid roll.");
            lock (gate)
            {
                float[] h, p; Forward(Input(role, state), mask, out h, out p, out value);
                int selected = -1;
                if (roll < 0)
                { for (int a = 0; a < Actions; a++) if ((mask & (1 << a)) != 0 && (selected < 0 || p[a] > p[selected])) selected = a; }
                else
                {
                    double remaining = Math.Min(roll, .999999999999);
                    for (int a = 0; a < Actions; a++) if ((mask & (1 << a)) != 0) { selected = a; remaining -= p[a]; if (remaining < 0) break; }
                }
                logp = (float)Math.Log(Math.Max(1e-30, p[selected])); return selected;
            }
        }
        // Derivative of min(ratio*A, clippedRatio*A), with respect to log probability.
        internal static float PolicyDerivative(float ratio, float advantage)
        {
            return (advantage >= 0 && ratio > 1 + Clip) || (advantage < 0 && ratio < 1 - Clip) ? 0 : ratio * advantage;
        }
        public void Update(List<List<Step>> episodes, int seed)
        {
            if (episodes == null) throw new ArgumentNullException("episodes");
            var samples = new List<Sample>();
            foreach (var episode in episodes)
            {
                if (episode == null) throw new ArgumentException("Null episode.");
                float gae = 0, next = 0;
                for (int t = episode.Count - 1; t >= 0; t--)
                {
                    Step s = episode[t];
                    if (s == null) throw new ArgumentException("Null step.");
                    Validate(s.Role, s.State, s.Mask);
                    if (s.Action < 0 || s.Action >= 4 || (s.Mask & (1 << s.Action)) == 0 || !Finite(s.Reward) || !Finite(s.LogP) || s.LogP > .0001f || !Finite(s.Value)) throw new ArgumentException("Invalid PPO step.");
                    gae = s.Reward + Gamma * next - s.Value + Gamma * Lambda * gae;
                    if (!Finite(gae) || !Finite(gae + s.Value)) throw new ArgumentException("PPO return overflow.");
                    samples.Add(new Sample { Step = s, Advantage = gae, Return = gae + s.Value }); next = s.Value;
                }
            }
            if (samples.Count == 0) return;
            if (samples.Count > 262144) throw new ArgumentException("PPO batch exceeds 262144 steps.");
            double mean = 0, square = 0;
            foreach (var s in samples) mean += s.Advantage;
            mean /= samples.Count;
            foreach (var s in samples) square += (s.Advantage - mean) * (s.Advantage - mean);
            double deviation = Math.Sqrt(square / samples.Count);
            foreach (var s in samples) s.Advantage = (float)((s.Advantage - mean) / Math.Max(1e-6, deviation));
            lock (gate)
            {
                var random = new Random(seed);
                for (int epoch = 0; epoch < 4; epoch++)
                {
                    for (int i = samples.Count - 1; i > 0; i--) { int j = random.Next(i + 1); var tmp = samples[i]; samples[i] = samples[j]; samples[j] = tmp; }
                    for (int start = 0; start < samples.Count; start += 64)
                    {
                        var gradient = new float[Count]; int end = Math.Min(start + 64, samples.Count);
                        for (int n = start; n < end; n++) Accumulate(samples[n], gradient);
                        double norm = 0;
                        for (int k = 0; k < Count; k++) { gradient[k] /= end - start; norm += gradient[k] * gradient[k]; }
                        float scale = (float)Math.Min(1, .5 / Math.Max(1e-12, Math.Sqrt(norm)));
                        optimizerSteps++;
                        double correction1 = 1 - Math.Pow(.9, optimizerSteps), correction2 = 1 - Math.Pow(.999, optimizerSteps);
                        for (int k = 0; k < Count; k++)
                        {
                            float g = gradient[k] * scale;
                            moment[k] = .9f * moment[k] + .1f * g; variance[k] = .999f * variance[k] + .001f * g * g;
                            weights[k] += (float)(.0003 * (moment[k] / correction1) / (Math.Sqrt(variance[k] / correction2) + 1e-8));
                        }
                    }
                }
                Updates++;
            }
        }
        void Accumulate(Sample sample, float[] g)
        {
            Step s = sample.Step; var x = Input(s.Role, s.State);
            float[] h, p; float value; Forward(x, s.Mask, out h, out p, out value);
            float ratio = (float)Math.Exp(Math.Max(-20, Math.Min(20, Math.Log(Math.Max(1e-30, p[s.Action])) - s.LogP)));
            float policy = PolicyDerivative(ratio, sample.Advantage);
            double entropy = 0;
            for (int a = 0; a < Actions; a++) if (p[a] > 0) entropy -= p[a] * Math.Log(p[a]);
            var dh = new float[Hidden];
            for (int a = 0; a < Actions; a++)
            {
                if ((s.Mask & (1 << a)) == 0) continue;
                float dz = policy * ((a == s.Action ? 1 : 0) - p[a]) - .01f * p[a] * ((float)Math.Log(Math.Max(1e-30, p[a])) + (float)entropy);
                g[Head + Hidden * Actions + a] += dz;
                for (int j = 0; j < Hidden; j++) { g[Head + j * Actions + a] += dz * h[j]; dh[j] += dz * weights[Head + j * Actions + a]; }
            }
            // Half squared value loss, weighted by 0.5, optimized by ascent.
            float dv = .5f * Math.Max(-100, Math.Min(100, sample.Return - value));
            g[Count - 1] += dv;
            for (int j = 0; j < Hidden; j++)
            {
                g[ValueHead + j] += dv * h[j]; dh[j] += dv * weights[ValueHead + j];
                float dz = dh[j] * (1 - h[j] * h[j]); g[Inputs * Hidden + j] += dz;
                for (int i = 0; i < Inputs; i++) g[i * Hidden + j] += dz * x[i];
            }
        }
        uint Checksum()
        {
            uint hash = 2166136261;
            unchecked
            {
                hash = (hash ^ (uint)Updates) * 16777619;
                if (LastServiceDay >= 0) hash = (hash ^ (uint)LastServiceDay) * 16777619;
                hash = (hash ^ (uint)optimizerSteps) * 16777619;
                foreach (var array in new[] { weights, moment, variance })
                    foreach (float x in array) foreach (byte b in BitConverter.GetBytes(x)) hash = (hash ^ b) * 16777619;
            }
            return hash;
        }
        public void Save(string path)
        {
            lock (gate)
            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(LastServiceDay < 0 ? 0x50504F31 : 0x50504F32); writer.Write(Count); writer.Write(Updates); writer.Write(optimizerSteps);
                if (LastServiceDay >= 0) writer.Write(LastServiceDay);
                foreach (var array in new[] { weights, moment, variance }) foreach (float x in array) writer.Write(x);
                writer.Write(Checksum());
            }
        }
        public static PpoPolicy Load(string path)
        {
            using (var stream = File.OpenRead(path))
            using (var reader = new BinaryReader(stream))
            {
                if (stream.Length < 8) throw new InvalidDataException("Truncated PPO checkpoint.");
                int format = reader.ReadInt32();
                bool local = format == 0x50504F32;
                if ((!local && format != 0x50504F31) || stream.Length != (local ? 24 : 20) + Count * 12 || reader.ReadInt32() != Count) throw new InvalidDataException("Invalid PPO checkpoint.");
                var policy = new PpoPolicy(0); policy.Updates = reader.ReadInt32(); policy.optimizerSteps = reader.ReadInt32();
                if (local)
                {
                    policy.LastServiceDay = reader.ReadInt32();
                    if (policy.LastServiceDay < 0) throw new InvalidDataException("Invalid service day.");
                }
                if (policy.Updates < 0 || policy.optimizerSteps < 0) throw new InvalidDataException("Invalid PPO counters.");
                foreach (var array in new[] { policy.weights, policy.moment, policy.variance })
                    for (int i = 0; i < Count; i++) { float x = reader.ReadSingle(); if (!Finite(x) || (array == policy.variance && x < 0)) throw new InvalidDataException("Invalid PPO parameters."); array[i] = x; }
                if (reader.ReadUInt32() != policy.Checksum()) throw new InvalidDataException("PPO checksum mismatch.");
                return policy;
            }
        }
    }
}
