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
        float[] b1 = new float[6], b2 = new float[4];
        public int Updates { get; private set; }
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
            h = new float[6]; y = new float[4];
            for (int j = 0; j < 6; j++) { float sum = b1[j]; for (int i = 0; i < 5; i++) sum += x[i] * w1[i,j]; h[j] = (float)Math.Tanh(sum); }
            for (int a = 0; a < 4; a++) { float sum = b2[a]; for (int j = 0; j < 6; j++) sum += h[j] * w2[j,a]; y[a] = sum; }
        }
        void Train(Pending previous, float target, bool choice = false)
        {
            float[] h, y; Forward(previous.X, out h, out y);
            float error = Clip(target - y[previous.A], 2f);
            float rate = Rate;
            if (choice)
            {
                float norm = 1; foreach (float value in h) norm += value * value;
                rate = .3f / norm;
            }
            // Hidden gradients use the output weights from before this update.
            for (int j = 0; j < 6; j++)
            {
                float gradient = error * w2[j,previous.A] * (1 - h[j] * h[j]);
                for (int i = 0; i < 5; i++) w1[i,j] = Clip(w1[i,j] + rate * gradient * previous.X[i], 10);
                b1[j] = Clip(b1[j] + rate * gradient, 10);
                w2[j,previous.A] = Clip(w2[j,previous.A] + rate * error * h[j], 10);
            }
            b2[previous.A] = Clip(b2[previous.A] + rate * error, 10);
            if (Updates < int.MaxValue) Updates++;
        }
        static float[] State(float[] state)
        {
            if (state == null || state.Length != 5) throw new ArgumentException("Expected five inputs.", "state");
            var x = new float[5];
            for (int i = 0; i < 5; i++)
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
        public int Choose(float[] state, int allowedMask, double exploreRoll, double choiceRoll)
        {
            var x = State(state);
            if (allowedMask <= 0 || (allowedMask & ~15) != 0) throw new ArgumentOutOfRangeException("allowedMask");
            if (double.IsNaN(exploreRoll) || exploreRoll < 0 || exploreRoll >= 1) throw new ArgumentOutOfRangeException("exploreRoll");
            if (double.IsNaN(choiceRoll) || choiceRoll < 0 || choiceRoll >= 1) throw new ArgumentOutOfRangeException("choiceRoll");
            float[] h, y; Forward(x, out h, out y);
            int best = -1, count = 0;
            for (int a = 0; a < 4; a++) if ((allowedMask & (1 << a)) != 0)
            {
                count++; if (best < 0 || y[a] > y[best]) best = a;
            }
            double epsilon = .05 + .30 / (1 + Updates / 200.0);
            if (exploreRoll < epsilon)
            {
                int index = (int)(choiceRoll * count);
                for (int a = 0; a < 4; a++) if ((allowedMask & (1 << a)) != 0 && index-- == 0) { best = a; break; }
            }
            Inputs = x; Hidden = h; Outputs = y; Action = best;
            return best;
        }
        public void LearnChoice(int bot, float[] state, int action, float reward)
        {
            var x = State(state); ValidateAction(action);
            if (!Finite(reward)) throw new ArgumentException("Reward must be finite.", "reward");
            // The supplied reward belongs to this choice; there is no delayed transition.
            Train(new Pending { X = x, A = action }, Clip(reward, 1), true);
            Inputs = x; Action = action; Refresh();
        }
        public void ShowEvent(float[] inputs, int action, int points)
        {
            Preview(inputs, action);
            long total = (long)Points + points;
            LastReward = points; Points = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, total));
            if (Events < int.MaxValue) Events++;
        }
        public void Observe(int bot, float[] inputs, int action, int points)
        {
            if (inputs == null || inputs.Length != 5) throw new ArgumentException("Expected five inputs.", "inputs");
            if (action < 0 || action >= 4) throw new ArgumentOutOfRangeException("action");
            var x = new float[5];
            for (int i = 0; i < 5; i++) { if (!Finite(inputs[i])) throw new ArgumentException("Inputs must be finite.", "inputs"); x[i] = Clip(inputs[i], 1); }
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
            foreach (var item in pending) Train(item.Value, item.Value.Reward);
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
                    writer.Write(0x544E4554); writer.Write(1); writer.Write(Updates);
                    foreach (float v in w1) writer.Write(v); foreach (float v in w2) writer.Write(v);
                    foreach (float v in b1) writer.Write(v); foreach (float v in b2) writer.Write(v);
                    writer.Flush(); stream.Flush(true);
                }
                if (File.Exists(full)) File.Replace(temp, full, null); else File.Move(temp, full);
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
                var a = new float[5,6]; var b = new float[6,4]; var c = new float[6]; var d = new float[4]; int count;
                using (var stream = File.OpenRead(path)) using (var reader = new BinaryReader(stream))
                {
                    if (reader.ReadInt32() != 0x544E4554 || reader.ReadInt32() != 1) return false;
                    count = reader.ReadInt32(); if (count < 0) return false;
                    for (int i = 0; i < 5; i++) for (int j = 0; j < 6; j++) a[i,j] = ReadWeight(reader);
                    for (int j = 0; j < 6; j++) for (int k = 0; k < 4; k++) b[j,k] = ReadWeight(reader);
                    for (int j = 0; j < 6; j++) c[j] = ReadWeight(reader);
                    for (int k = 0; k < 4; k++) d[k] = ReadWeight(reader);
                    if (stream.Position != stream.Length) return false;
                }
                w1 = a; w2 = b; b1 = c; b2 = d; Updates = count; StartDay(); return true;
            }
            catch (InvalidDataException) { return false; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
            catch (ArgumentException) { return false; }
            catch (NotSupportedException) { return false; }
        }
    }
}
