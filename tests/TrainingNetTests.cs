using System;
using System.IO;
namespace ChefBot
{
    static class TrainingNetTests
    {
        static int checks;
        static void Check(bool ok, string name) { if (!ok) throw new Exception(name); checks++; }
        static void Reject(Action act) { bool rejected = false; try { act(); } catch (ArgumentException) { rejected = true; } Check(rejected, "bad input rejected"); }
        static void Main()
        {
            var x = new float[] { .2f, .4f, -.1f, 1, 0 };
            var net = new TrainingNet(); var twin = new TrainingNet();
            net.Observe(1, x, 2, 20); twin.Observe(1, x, 2, 20);
            Check(net.Outputs[2] == twin.Outputs[2], "deterministic initialization");
            float initial = net.Outputs[2]; float weight = net.W1[0,0];
            Check(net.Updates == 0 && net.Events == 1, "first observation opens transition");
            net.Observe(2, x, 1, 0); Check(net.Updates == 0, "bot isolation");
            net.Observe(1, x, 2, 20);
            Check(net.Updates == 1 && net.Outputs[2] > initial && net.W1[0,0] != weight, "online backpropagation");
            Check(net.Points == 40 && net.LastReward == 20, "event rewards accumulate");
            net.EndDay(); Check(net.Updates == 3, "terminal flush per bot");
            net.EndDay(); Check(net.Updates == 3, "terminal flush idempotent");
            var terminal = new TrainingNet(); terminal.Observe(0, x, 0, 20); float before = terminal.Outputs[0];
            terminal.EndDay(); Check(terminal.Outputs[0] > before, "terminal retains reward");
            for (int i = 0; i < 150; i++) { terminal.StartDay(); terminal.Observe(0, x, 0, 20); terminal.EndDay(); }
            Check(Math.Abs(terminal.Outputs[0] - 1) < .05, "terminal value converges");
            int updates = net.Updates;
            net.StartDay(); Check(net.Points == 0 && net.Events == 0 && net.Updates == updates, "start day resets counters only");
            Reject(() => net.Observe(0, null, 0, 0)); Reject(() => net.Observe(0, new float[4], 0, 0));
            Reject(() => net.Observe(0, x, 4, 0));
            Reject(() => net.Observe(0, new float[] { float.NaN, 0, 0, 0, 0 }, 0, 0));
            Reject(() => net.Observe(0, new float[] { float.PositiveInfinity, 0, 0, 0, 0 }, 0, 0));
            Check(net.Events == 0 && net.Updates == updates, "invalid input is atomic");
            net.Observe(0, new float[] { 999, -999, 0, 0, 0 }, 0, int.MaxValue);
            net.Observe(0, x, 0, int.MaxValue); Check(net.Points == int.MaxValue && net.Inputs[0] == x[0], "bounded state and totals");
            string path = Path.Combine(Path.GetTempPath(), "training-net-" + Guid.NewGuid().ToString("N"));
            try
            {
                terminal.Save(path); terminal.Save(path);
                var restored = new TrainingNet(); Check(restored.Load(path), "load saved network");
                Check(restored.Updates == terminal.Updates && restored.W1[2,3] == terminal.W1[2,3], "weights and count restored");
                restored.Observe(0, x, 0, 0); terminal.StartDay(); terminal.Observe(0, x, 0, 0);
                Check(restored.Outputs[0] == terminal.Outputs[0], "biases restored");
                float prior = restored.W1[2,3]; int count = restored.Updates;
                File.WriteAllBytes(path, new byte[] { 1, 2 });
                Check(!restored.Load(path) && restored.W1[2,3] == prior && restored.Updates == count, "corrupt load atomic");
                Check(!restored.Load(path + ".missing"), "missing file");
                terminal.Save(path); var bytes = File.ReadAllBytes(path); bytes[12] = 0; bytes[13] = 0; bytes[14] = 128; bytes[15] = 127;
                File.WriteAllBytes(path, bytes); Check(!restored.Load(path), "nonfinite persisted weight rejected");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
            Console.WriteLine("PASS: " + checks + " checks");
        }
    }
}
