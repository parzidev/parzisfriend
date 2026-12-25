using System;
using System.Collections.Generic;
using System.IO;

namespace ChefBot
{
    internal enum JobKind { Finish, Start, Rescue }

    // One thing the chef could do now. Everything is in seconds, read from the recipe and the kitchen.
    internal struct JobOption
    {
        internal JobKind Kind;
        internal float Hands;          // work before the chef is free again
        internal float Cook;           // unattended cooking this starts
        internal float Burn;           // time until food burns: after cooking (Start) or from now (Rescue); 0 = never
        internal float Patience;       // seconds left for the table this helps
        internal float PatienceShare;  // the same as a share of its full patience
        internal float Wait;           // idle waiting inside Hands
        internal int Missing;          // plates that table still lacks
        internal int Useful;           // open plates this job feeds
        internal bool Urgent;          // helps the table with the least time left
    }
    internal struct JobKitchen { internal int FreeStations, Stations, Running, Open; internal float NextBurn; }

    // Scores any number of legal jobs, so a new dish needs no new output. The recipe stays with the
    // solver; this only decides what comes first. Trained in tests/simulation/jobs against Rule().
    internal sealed class JobPolicy
    {
        internal const int Inputs = 21;
        const int Hidden = 24, Net = Inputs * Hidden + Hidden + Hidden + 1, Count = Net * 2;
        const float Lambda = .95f, Clip = .2f;
        readonly float[] w = new float[Count], m1 = new float[Count], m2 = new float[Count];
        int steps;
        internal int Updates { get; private set; }
        internal float Rate = .0003f, Entropy = .005f;

        internal sealed class Step
        {
            internal float[][] X; internal int Action; internal float LogP, Value, Reward, Seconds;
            internal float Advantage, Return;
        }

        static float Unit(float v, float scale) => Math.Max(-1, Math.Min(1, v / scale));
        internal static float[][] Features(IList<JobOption> options, JobKitchen k)
        {
            // What the most impatient table is waiting for gives every other job its deadline.
            float next = 0, soon = 200; int starts = 0;
            foreach (var o in options)
            {
                if (o.Kind == JobKind.Start) starts++;
                if (o.Kind == JobKind.Finish && o.Patience < soon) { soon = o.Patience; next = o.Hands; }
            }
            var x = new float[options.Count][];
            for (int i = 0; i < x.Length; i++) x[i] = Features(options[i], k, next, soon, starts);
            return x;
        }
        static float[] Features(JobOption o, JobKitchen k, float next, float soon, int starts) => new[]
        {
            o.Kind == JobKind.Finish ? 1f : 0, o.Kind == JobKind.Start ? 1f : 0, o.Kind == JobKind.Rescue ? 1f : 0,
            Unit(o.Hands, 40), Unit(o.Cook, 30), o.Burn <= 0 ? 1 : Unit(o.Burn, 20), Unit(o.Patience, 120), Unit(o.PatienceShare, 1),
            Unit(o.Patience - o.Hands - o.Cook, 60), Unit(o.Wait, 30), Unit(o.Missing, 4), Unit(o.Useful, 4), o.Urgent ? 1f : 0,
            k.Stations == 0 ? 0 : (float)k.FreeStations / k.Stations, Unit(k.Running, 4), Unit(k.Open, 8),
            k.NextBurn <= 0 ? 1 : Unit(k.NextBurn - o.Hands, 20),
            Unit(next, 40), Unit(soon - next - o.Hands, 60), Unit(starts, 6),
            o.Burn <= 0 ? 1 : Unit(o.Cook + o.Burn - next, 20)
        };

        // Start long cooking when nothing can burn before the next plate is done, save food that would,
        // otherwise finish the plate of the most impatient table.
        internal static int Rule(IList<JobOption> options)
        {
            float next = 0; float soon = float.PositiveInfinity;
            foreach (var o in options) if (o.Kind == JobKind.Finish && o.Patience < soon) { soon = o.Patience; next = o.Hands; }
            int best = 0; float top = float.NegativeInfinity;
            for (int i = 0; i < options.Count; i++)
            {
                var o = options[i]; float s;
                if (o.Kind == JobKind.Rescue) s = o.Burn < next + 2 ? 300 - o.Burn : -50;
                else if (o.Kind == JobKind.Start)
                    s = (o.Burn <= 0 || o.Cook + o.Burn > next + 3) && o.Hands + 2 < soon - next ? 100 + o.Cook + (o.Urgent ? 40 : 0) : -100;
                else s = 50 - .2f * o.Patience - .1f * o.Hands;
                if (s > top) { top = s; best = i; }
            }
            return best;
        }

        internal JobPolicy(int seed)
        {
            var r = new Random(seed);
            for (int n = 0; n < 2; n++)
            {
                for (int i = 0; i < Inputs * Hidden; i++) w[n * Net + i] = (float)((r.NextDouble() * 2 - 1) * Math.Sqrt(6.0 / (Inputs + Hidden)));
                for (int i = 0; i < Hidden; i++) w[n * Net + Inputs * Hidden + Hidden + i] = (float)((r.NextDouble() * 2 - 1) * .1);
            }
        }
        float Run(int net, float[] x, float[] h)
        {
            int o = net * Net, bias = o + Inputs * Hidden, head = bias + Hidden; float y = w[head + Hidden];
            for (int j = 0; j < Hidden; j++)
            {
                float z = w[bias + j]; for (int i = 0; i < Inputs; i++) z += x[i] * w[o + i * Hidden + j];
                h[j] = (float)Math.Tanh(z); y += h[j] * w[head + j];
            }
            return y;
        }
        void Back(int net, float[] x, float[] h, float d, float[] g)
        {
            int o = net * Net, bias = o + Inputs * Hidden, head = bias + Hidden; g[head + Hidden] += d;
            for (int j = 0; j < Hidden; j++)
            {
                g[head + j] += d * h[j]; float z = d * w[head + j] * (1 - h[j] * h[j]); g[bias + j] += z;
                for (int i = 0; i < Inputs; i++) g[o + i * Hidden + j] += z * x[i];
            }
        }
        static float[] Mean(float[][] x)
        {
            var m = new float[Inputs]; foreach (var o in x) for (int i = 0; i < Inputs; i++) m[i] += o[i] / x.Length; return m;
        }
        float[] Probabilities(float[][] x, float[][] hidden)
        {
            var p = new float[x.Length]; float max = float.NegativeInfinity, sum = 0;
            for (int a = 0; a < x.Length; a++) { p[a] = Run(0, x[a], hidden[a] = new float[Hidden]); max = Math.Max(max, p[a]); }
            for (int a = 0; a < p.Length; a++) sum += p[a] = (float)Math.Exp(p[a] - max);
            for (int a = 0; a < p.Length; a++) p[a] /= sum;
            return p;
        }
        // roll < 0 takes the best job; otherwise the policy is sampled for training.
        internal Step Choose(float[][] x, double roll)
        {
            if (x == null || x.Length == 0) throw new ArgumentException("No legal job.");
            var p = Probabilities(x, new float[x.Length][]); int a = 0;
            if (roll < 0) { for (int i = 1; i < p.Length; i++) if (p[i] > p[a]) a = i; }
            else for (a = 0; a < p.Length - 1 && (roll -= p[a]) >= 0; a++) { }
            return new Step { X = x, Action = a, LogP = (float)Math.Log(Math.Max(1e-20, p[a])), Value = Run(1, Mean(x), new float[Hidden]) };
        }
        void Adam(float[] g, int n)
        {
            double norm = 0; for (int i = 0; i < Count; i++) { g[i] /= n; norm += g[i] * g[i]; }
            float scale = (float)Math.Min(1, .5 / Math.Max(1e-12, Math.Sqrt(norm))); steps++;
            double c1 = 1 - Math.Pow(.9, steps), c2 = 1 - Math.Pow(.999, steps);
            for (int i = 0; i < Count; i++)
            {
                float d = g[i] * scale; m1[i] = .9f * m1[i] + .1f * d; m2[i] = .999f * m2[i] + .001f * d * d;
                w[i] += (float)(Rate * (m1[i] / c1) / (Math.Sqrt(m2[i] / c2) + 1e-8));
            }
        }
        // Copy a demonstrated decision; used only to start from the rule.
        internal void Imitate(IList<Step> batch)
        {
            var g = new float[Count];
            foreach (var s in batch)
            {
                var h = new float[s.X.Length][]; var p = Probabilities(s.X, h);
                for (int a = 0; a < p.Length; a++) Back(0, s.X[a], h[a], (a == s.Action ? 1 : 0) - p[a], g);
            }
            Adam(g, batch.Count);
        }
        // Discounting follows the clock: a ten second job costs ten seconds of future, a grab one.
        internal static void Finish(IList<Step> episode, float perSecond = .997f)
        {
            float gae = 0, next = 0;
            for (int t = episode.Count - 1; t >= 0; t--)
            {
                var s = episode[t]; float gamma = (float)Math.Pow(perSecond, Math.Max(0, Math.Min(120, s.Seconds)));
                gae = s.Reward + gamma * next - s.Value + gamma * Lambda * gae; s.Advantage = gae; s.Return = gae + s.Value; next = s.Value;
            }
        }
        // Stops early when the policy has moved far enough from the one that collected the data.
        internal float Update(List<Step> batch, int seed, int epochs = 4, float maxKl = .02f)
        {
            batch = batch.FindAll(s => s.X != null && s.X.Length > 0 && !float.IsNaN(s.Return) && !float.IsInfinity(s.Return));
            if (batch.Count == 0) return 0;
            double mean = 0, var = 0; foreach (var s in batch) mean += s.Advantage; mean /= batch.Count;
            foreach (var s in batch) var += (s.Advantage - mean) * (s.Advantage - mean);
            float sd = (float)Math.Sqrt(var / batch.Count) + 1e-6f; var r = new Random(seed); float kl = 0;
            for (int e = 0; e < epochs; e++)
            {
                for (int i = batch.Count - 1; i > 0; i--) { int j = r.Next(i + 1); var t = batch[i]; batch[i] = batch[j]; batch[j] = t; }
                double moved = 0;
                for (int start = 0; start < batch.Count; start += 256)
                {
                    int end = Math.Min(batch.Count, start + 256); var g = new float[Count];
                    for (int n = start; n < end; n++)
                    {
                        var s = batch[n]; var h = new float[s.X.Length][]; var p = Probabilities(s.X, h);
                        float logp = (float)Math.Log(Math.Max(1e-20, p[s.Action])), ratio = (float)Math.Exp(Math.Min(10, logp - s.LogP)), adv = (float)(s.Advantage - mean) / sd;
                        moved += s.LogP - logp;
                        if (p.Length > 1)
                        {
                            float d = (adv >= 0 && ratio > 1 + Clip) || (adv < 0 && ratio < 1 - Clip) ? 0 : ratio * adv; double ent = 0;
                            foreach (float q in p) if (q > 0) ent -= q * Math.Log(q);
                            for (int a = 0; a < p.Length; a++)
                                Back(0, s.X[a], h[a], d * ((a == s.Action ? 1 : 0) - p[a]) - Entropy * p[a] * ((float)Math.Log(Math.Max(1e-20, p[a])) + (float)ent), g);
                        }
                        var x = Mean(s.X); var hv = new float[Hidden]; float v = Run(1, x, hv);
                        Back(1, x, hv, .5f * Math.Max(-5, Math.Min(5, s.Return - v)), g);
                    }
                    Adam(g, end - start);
                }
                kl = (float)(moved / batch.Count); if (kl > maxKl) break;
            }
            Updates++; return kl;
        }
        internal void Save(string path)
        {
            string temp = path + ".tmp";
            using (var b = new BinaryWriter(File.Create(temp)))
            {
                b.Write(0x4A4F4231); b.Write(Count); b.Write(Updates); b.Write(steps);
                foreach (var a in new[] { w, m1, m2 }) foreach (float v in a) b.Write(v);
            }
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }
        internal static JobPolicy Load(Stream stream)
        {
            using (var b = new BinaryReader(stream))
            {
                if (b.ReadInt32() != 0x4A4F4231 || b.ReadInt32() != Count) throw new InvalidDataException("Invalid job policy.");
                var p = new JobPolicy(0) { Updates = b.ReadInt32() }; p.steps = b.ReadInt32();
                foreach (var a in new[] { p.w, p.m1, p.m2 })
                    for (int i = 0; i < Count; i++) { a[i] = b.ReadSingle(); if (float.IsNaN(a[i]) || float.IsInfinity(a[i])) throw new InvalidDataException("Invalid job policy."); }
                if (p.Updates < 0 || p.steps < 0) throw new InvalidDataException("Invalid job policy.");
                return p;
            }
        }
        // Decisions wait for an update across sessions: a player who closes the game after two days
        // must not lose what those days taught. They only fit the weights that made them.
        int Mark { get { unchecked { int h = 17; foreach (float v in w) h = h * 31 + v.GetHashCode(); return h; } } }
        internal void SaveWaiting(string path, List<Step> batch)
        {
            if (batch.Count == 0) { if (File.Exists(path)) File.Delete(path); return; }
            string temp = path + ".tmp";
            using (var b = new BinaryWriter(File.Create(temp)))
            {
                b.Write(0x4A4F4257); b.Write(Mark); b.Write(batch.Count);
                foreach (var s in batch)
                {
                    b.Write(s.X.Length); foreach (var x in s.X) foreach (float v in x) b.Write(v);
                    b.Write(s.Action); b.Write(s.LogP); b.Write(s.Value); b.Write(s.Reward); b.Write(s.Seconds); b.Write(s.Advantage); b.Write(s.Return);
                }
            }
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }
        internal List<Step> LoadWaiting(string path)
        {
            var none = new List<Step>();
            if (!File.Exists(path)) return none;
            try
            {
                using (var b = new BinaryReader(File.OpenRead(path)))
                {
                    if (b.ReadInt32() != 0x4A4F4257 || b.ReadInt32() != Mark) return none;
                    int count = b.ReadInt32(); if (count < 0 || count > 4096) return none;
                    var batch = new List<Step>(count);
                    for (int i = 0; i < count; i++)
                    {
                        int options = b.ReadInt32(); if (options < 1 || options > 256) return none;
                        var s = new Step { X = new float[options][] };
                        for (int o = 0; o < options; o++) { s.X[o] = new float[Inputs]; for (int j = 0; j < Inputs; j++) if (!Good(s.X[o][j] = b.ReadSingle())) return none; }
                        s.Action = b.ReadInt32(); if (s.Action < 0 || s.Action >= options) return none;
                        s.LogP = b.ReadSingle(); s.Value = b.ReadSingle(); s.Reward = b.ReadSingle(); s.Seconds = b.ReadSingle(); s.Advantage = b.ReadSingle(); s.Return = b.ReadSingle();
                        if (!Good(s.LogP) || !Good(s.Value) || !Good(s.Reward) || !Good(s.Seconds) || !Good(s.Advantage) || !Good(s.Return)) return none;
                        batch.Add(s);
                    }
                    return batch;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return none; }
        }
        static bool Good(float v) => !float.IsNaN(v) && !float.IsInfinity(v);
    }
}
