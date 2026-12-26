using System;
using System.Collections.Generic;
using System.IO;

namespace ChefBot
{
    // Observation TD(0) and immediate contextual-bandit choice learning.
    internal sealed class TrainingNet
    {
        const float Rate = .025f, Discount = .9f, RewardScale = 20f;
        readonly Dictionary<int, Pending> pending = new Dictionary<int, Pending>();
        float[,] w1 = new float[5, 6], w2 = new float[6, 4];
        float[] contextWeights = new float[6];
        bool usesContext;
        float[] b1 = new float[6], b2 = new float[4];
        public int Updates { get; private set; }
        internal bool Dirty { get; private set; }
        public float[] Inputs { get; private set; } = new float[5];
        public float[] Hidden { get; private set; } = new float[6];
        public float[] Outputs { get; private set; } = new float[4];
        public float[,] W1 { get { return (float[,])w1.Clone(); } }
        public float[,] W2 { get { return (float[,])w2.Clone(); } }
        internal float Weight(bool input, int from, int to) => input ? w1[from,to] : w2[from,to];
        public int Action { get; private set; }
        public int Points { get; private set; }
        public int LastReward { get; private set; }
        public int Events { get; private set; }
        sealed class Pending { public float[] X; public int A; public float Reward; }
        // One bounded, recency-ordered memory per decision network.
        const int Capacity = 256;
        sealed class Experience { public Pending Sample; public int Count; public int Budget = 1; }
        List<Experience> memory = new List<Experience>();
        internal int Remembered => memory.Count;
        internal int Replays { get; private set; }

        static bool Nearby(float[] a, float[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
                if (Math.Abs(a[i] - b[i]) > .06f) return false;
            return true;
        }
        void Review(float[] x, int action, float reward)
        {
            int index = memory.FindLastIndex(e => e.Sample.A == action && Nearby(e.Sample.X, x));
            Experience entry;
            if (index < 0)
            {
                if (memory.Count == Capacity) memory.RemoveAt(0);
                entry = new Experience { Sample = new Pending { X = (float[])x.Clone(), A = action } };
            }
            else { entry = memory[index]; memory.RemoveAt(index); }
            entry.Count = Math.Min(1000000, entry.Count + 1);
            // A changed outcome must not keep rehearsing an obsolete reward.
            if (reward * entry.Sample.Reward < 0) { entry.Sample.Reward = reward; entry.Count = 1; }
            else entry.Sample.Reward += (reward - entry.Sample.Reward) / Math.Min(4, entry.Count);
            entry.Budget = entry.Count >= 2 ? 8 : 1;
            memory.Add(entry);

            // Preserve immediate local correction, then rehearse up to two other
            // contexts. No work is scheduled by inference or by replay itself.
            Rehearse(x, true, null);
            var first = Rehearse(x, false, null);
            Rehearse(x, false, first, first == null || first.Count >= 2);
        }
        Experience Rehearse(float[] x, bool local, Experience excluded, bool allowSingleton = true)
        {
            Experience best = null;
            float largest = 0;
            for (int i = 0; i < memory.Count; i++)
            {
                var e = memory[i]; var sample = e.Sample;
                if (e == excluded || e.Budget == 0 || Nearby(sample.X, x) != local) continue;
                // Sparse outcomes need two intervening distinct decisions and
                // receive only one weak rehearsal until new evidence arrives.
                if (e.Count < 2 && (local || !allowSingleton || memory.Count - 1 - i < 2)) continue;
                Forward(sample.X, out _, out var prediction);
                float error = Math.Abs(sample.Reward - prediction[sample.A]);
                if (error <= (e.Count < 2 ? .25f : .08f)) continue;
                // Repeated real evidence and recent outcomes take priority.
                float priority = error * Math.Min(4, e.Count) * (.25f + .75f * (i + 1) / memory.Count);
                if (priority > largest) { best = e; largest = priority; }
            }
            if (best == null) return null;
            Train(best.Sample, best.Sample.Reward, true, true, best.Count < 2 ? .25f : 1f);
            best.Budget--;
            if (Replays < int.MaxValue) Replays++;
            return best;
        }

        public TrainingNet()
        {
            var random = new Random(1741);
            for (int i = 0; i < 5; i++) for (int j = 0; j < 6; j++) w1[i,j] = (float)(random.NextDouble() - .5) * .5f;
            for (int j = 0; j < 6; j++) for (int a = 0; a < 4; a++) w2[j,a] = (float)(random.NextDouble() - .5) * .5f;
        }
        static bool Finite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }
        static float Clip(float v, float limit) { return Math.Max(-limit, Math.Min(limit, v)); }
        void Forward(float[] x, out float[] h, out float[] y)
        {
            if (x.Length == 6) usesContext = true;
            h = new float[6]; y = new float[4];
            for (int j = 0; j < 6; j++) { float sum = b1[j]; for (int i = 0; i < 5; i++) sum += x[i] * w1[i,j]; if (x.Length == 6) sum += x[5] * contextWeights[j]; h[j] = (float)Math.Tanh(sum); }
            for (int a = 0; a < 4; a++) { float sum = b2[a]; for (int j = 0; j < 6; j++) sum += h[j] * w2[j,a]; y[a] = sum; }
        }
        void Train(Pending previous, float target, bool choice = false, bool replay = false, float replayScale = 1f)
        {
            float[] h, y; Forward(previous.X, out h, out y);
            float error = Clip(target - y[previous.A], 2f);
            float rate = Rate;
            if (choice)
            {
                float norm = 1; foreach (float value in h) norm += value * value;
                rate = (replay ? .09f * replayScale : .3f) / norm;
            }
            // Hidden gradients use the output weights from before this update.
            for (int j = 0; j < 6; j++)
            {
                float gradient = error * w2[j,previous.A] * (1 - h[j] * h[j]);
                for (int i = 0; i < 5; i++) w1[i,j] = Clip(w1[i,j] + rate * gradient * previous.X[i], 10);
                if (previous.X.Length == 6) contextWeights[j] = Clip(contextWeights[j] + rate * gradient * previous.X[5], 10);
                b1[j] = Clip(b1[j] + rate * gradient, 10);
                w2[j,previous.A] = Clip(w2[j,previous.A] + rate * error * h[j], 10);
            }
            b2[previous.A] = Clip(b2[previous.A] + rate * error, 10);
            if (!replay && Updates < int.MaxValue) Updates++;
            Dirty = true;
        }
        static float[] State(float[] state)
        {
            if (state == null || (state.Length != 5 && state.Length != 6)) throw new ArgumentException("Expected five or six inputs.", "state");
            var x = new float[state.Length];
            for (int i = 0; i < x.Length; i++)
            {
                if (!Finite(state[i])) throw new ArgumentException("Inputs must be finite.", "state");
                x[i] = Clip(state[i], 1);
            }
            return x;
        }
        static void ValidateAction(int action)
        {
            if (action < 0 || action >= 4) throw new ArgumentOutOfRangeException("action");
        }
        public void Preview(float[] state, int action)
        {
            var x = State(state); ValidateAction(action);
            Inputs = x; Action = action; Refresh();
        }
        public Func<float[], int, double, int> PolicyChoice { get; set; }
        public int Choose(float[] state, int allowedMask, double exploreRoll, double choiceRoll)
        {
            var x = State(state);
            if (allowedMask <= 0 || (allowedMask & ~15) != 0) throw new ArgumentOutOfRangeException("allowedMask");
            if (double.IsNaN(exploreRoll) || exploreRoll < 0 || exploreRoll >= 1) throw new ArgumentOutOfRangeException("exploreRoll");
            if (double.IsNaN(choiceRoll) || choiceRoll < 0 || choiceRoll >= 1) throw new ArgumentOutOfRangeException("choiceRoll");
            if (PolicyChoice != null)
            {
                int selected = PolicyChoice(state, allowedMask, choiceRoll);
                if (selected < 0 || selected > 3 || (allowedMask & (1 << selected)) == 0) throw new InvalidOperationException("Invalid policy action");
                return selected;
            }
            float[] h, y; Forward(x, out h, out y);
            int best = -1, count = 0;
            for (int a = 0; a < 4; a++) if ((allowedMask & (1 << a)) != 0)
            {
                count++; if (best < 0 || y[a] > y[best]) best = a;
            }
            double epsilon = .05 + .30 / (1 + Updates / 200.0);
            if (LearningSwitch.On && exploreRoll < epsilon)
            {
                int index = (int)(choiceRoll * count);
                for (int a = 0; a < 4; a++) if ((allowedMask & (1 << a)) != 0 && index-- == 0) { best = a; break; }
            }
            Inputs = x; Hidden = h; Outputs = y; Action = best;
            return best;
        }
        public void LearnChoice(int bot, float[] state, int action, float reward)
        {
            if (!LearningSwitch.On) return;
            var x = State(state); ValidateAction(action);
            if (!Finite(reward)) throw new ArgumentException("Reward must be finite.", "reward");
            // The supplied reward belongs to this choice; there is no delayed transition.
            Train(new Pending { X = x, A = action }, Clip(reward, 1), true);
            Review(x, action, Clip(reward, 1));
            Inputs = x; Action = action; Refresh();
        }
        public void ShowEvent(float[] inputs, int action, int points)
        {
            if (!LearningSwitch.On) return;
            Preview(inputs, action);
            long total = (long)Points + points;
            LastReward = points; Points = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, total));
            if (Events < int.MaxValue) Events++;
        }
        public void Observe(int bot, float[] inputs, int action, int points)
        {
            if (!LearningSwitch.On) return;
            var x = State(inputs); ValidateAction(action);
            long total = (long)Points + points;
            LastReward = points; Points = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, total));
            float[] h, y; Forward(x, out h, out y);
            Pending old;
            if (pending.TryGetValue(bot, out old)) Train(old, old.Reward + Discount * y[action]);
            pending[bot] = new Pending { X = x, A = action, Reward = Clip(points / RewardScale, 1) };
            if (Events < int.MaxValue) Events++;
            Inputs = (float[])x.Clone(); Action = action;
            Forward(x, out h, out y); Hidden = h; Outputs = y;
        }
        public void EndDay()
        {
            if (LearningSwitch.On) foreach (var item in pending) Train(item.Value, item.Value.Reward);
            pending.Clear(); Refresh();
        }
        public void StartDay()
        {
            pending.Clear(); Points = LastReward = Events = 0; Action = 0;
            Inputs = new float[5]; Refresh();
        }
        void Refresh() { float[] h, y; Forward(Inputs, out h, out y); Hidden = h; Outputs = y; }
        public void Save(string path)
        {
            string full = Path.GetFullPath(path), temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new BinaryWriter(stream))
                {
                    writer.Write(0x544E4554); writer.Write(memory.Count > 0 ? 4 : usesContext ? 2 : 1); writer.Write(Updates);
                    foreach (float v in w1) writer.Write(v); foreach (float v in w2) writer.Write(v);
                    foreach (float v in b1) writer.Write(v); foreach (float v in b2) writer.Write(v);
                    if (usesContext || memory.Count > 0) foreach (float v in contextWeights) writer.Write(v);
                    if (memory.Count > 0)
                    {
                        writer.Write(Replays); writer.Write(memory.Count);
                        foreach (var e in memory)
                        {
                            writer.Write(e.Count); writer.Write(e.Sample.A); writer.Write(e.Sample.Reward);
                            writer.Write(e.Sample.X.Length);
                            foreach (float value in e.Sample.X) writer.Write(value);
                            writer.Write(e.Budget);
                        }
                    }
                    writer.Flush(); stream.Flush(true);
                }
                if (File.Exists(full)) File.Replace(temp, full, null); else File.Move(temp, full);
                Dirty = false;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        static float ReadWeight(BinaryReader reader)
        {
            float v = reader.ReadSingle(); if (!Finite(v) || Math.Abs(v) > 10) throw new InvalidDataException("Invalid weight."); return v;
        }
        public bool Load(string path)
        {
            try
            {
                var a = new float[5,6]; var b = new float[6,4]; var c = new float[6]; var d = new float[4]; var extra = new float[6]; int count, version, reviews = 0;
                var restored = new List<Experience>();
                using (var stream = File.OpenRead(path)) using (var reader = new BinaryReader(stream))
                {
                    if (reader.ReadInt32() != 0x544E4554) return false;
                    version = reader.ReadInt32(); if (version < 1 || version > 4) return false;
                    count = reader.ReadInt32(); if (count < 0) return false;
                    for (int i = 0; i < 5; i++) for (int j = 0; j < 6; j++) a[i,j] = ReadWeight(reader);
                    for (int j = 0; j < 6; j++) for (int k = 0; k < 4; k++) b[j,k] = ReadWeight(reader);
                    for (int j = 0; j < 6; j++) c[j] = ReadWeight(reader);
                    for (int k = 0; k < 4; k++) d[k] = ReadWeight(reader);
                    if (version >= 2) for (int j = 0; j < 6; j++) extra[j] = ReadWeight(reader);
                    if (version >= 3)
                    {
                        reviews = reader.ReadInt32(); int size = reader.ReadInt32();
                        if (reviews < 0 || size < 1 || size > Capacity) return false;
                        for (int k = 0; k < size; k++)
                        {
                            int n = reader.ReadInt32(), action = reader.ReadInt32();
                            float reward = ReadWeight(reader); int length = reader.ReadInt32();
                            if (n < 1 || n > 1000000 || action < 0 || action > 3 || Math.Abs(reward) > 1
                                || (length != 5 && length != 6)) return false;
                            var state = new float[length];
                            for (int j = 0; j < length; j++)
                            {
                                state[j] = ReadWeight(reader);
                                if (Math.Abs(state[j]) > 1) return false;
                            }
                            int budget = version >= 4 ? reader.ReadInt32() : 1;
                            if (budget < 0 || budget > (n >= 2 ? 8 : 1)) return false;
                            restored.Add(new Experience { Count = n, Budget = budget, Sample = new Pending { X = state, A = action, Reward = reward } });
                        }
                    }
                    if (stream.Position != stream.Length) return false;
                }
                w1 = a; w2 = b; b1 = c; b2 = d; contextWeights = extra; usesContext = version >= 2; memory = restored; Replays = reviews; Updates = count; Dirty = false; StartDay(); return true;
            }
            catch (InvalidDataException) { return false; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
        }
    }
}
