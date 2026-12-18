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
            var policy = new TrainingNet();
            Check(policy.Choose(x, 10, 0, 0) == 1 && policy.Choose(x, 10, 0, .999) == 3, "exploration respects mask");
            for (int a = 0; a < 4; a++) Check(policy.Choose(x, 1 << a, .99, 0) == a, "single action mask");
            Reject(() => policy.Choose(x, 0, 0, 0)); Reject(() => policy.Choose(x, 16, 0, 0));
            Reject(() => policy.Choose(x, 10, double.NaN, 0)); Reject(() => policy.Choose(x, 10, 0, 1));
            Reject(() => policy.LearnChoice(0, x, 4, 0)); Reject(() => policy.LearnChoice(0, x, 1, float.NaN));
            Reject(() => policy.Preview(null, 1));
            Check(policy.Updates == 0 && policy.Events == 0, "invalid choice input atomic");
            policy.Preview(x, 1); float oldOutput = policy.Outputs[1];
            policy.LearnChoice(0, x, 1, 1);
            Check(policy.Updates == 1 && policy.Outputs[1] > oldOutput && policy.Events == 0, "choice reward applies immediately");
            for (int i = 0; i < 50; i++) { policy.LearnChoice(i % 2, x, 1, 1); policy.LearnChoice(i % 2, x, 3, -1); }
            Check(policy.Choose(x, 10, .99, 0) == 1, "positive serving reward selects serve");
            for (int i = 0; i < 50; i++) { policy.LearnChoice(0, x, 1, -1); policy.LearnChoice(0, x, 3, 1); }
            Check(policy.Choose(x, 10, .99, 0) == 3, "reward reversal changes next decision");
            var firstContext = new float[] { 1, 1, 1, 0, 1 };
            var secondContext = new float[] { 0, 0, 0, 1, 0 };
            for (int i = 0; i < 600; i++)
            {
                policy.LearnChoice(0, firstContext, 1, 1); policy.LearnChoice(0, firstContext, 3, -1);
                policy.LearnChoice(0, secondContext, 1, -1); policy.LearnChoice(0, secondContext, 3, 1);
            }
            Check(policy.Choose(firstContext, 10, .99, 0) == 1 && policy.Choose(secondContext, 10, .99, 0) == 3, "policy distinguishes contexts");
            Check(policy.Choose(firstContext, 10, .2, .999) == 1, "exploration decays with updates");
            int policyUpdates = policy.Updates;
            policy.ShowEvent(x, 2, 7); policy.Preview(firstContext, 1);
            Check(policy.Events == 1 && policy.Points == 7 && policy.LastReward == 7 && policy.Action == 1 && policy.Inputs[0] == 1 && policy.Updates == policyUpdates, "event and preview display without training");
            policy.EndDay(); Check(policy.Updates == policyUpdates, "choice learning has no pending terminal update");
            policy.StartDay(); Check(policy.Updates == policyUpdates && policy.Events == 0 && policy.Points == 0 && policy.Choose(secondContext, 10, .99, 0) == 3, "reset retains learned policy");
            string path = Path.Combine(Path.GetTempPath(), "training-net-" + Guid.NewGuid().ToString("N"));
            try
            {
                policy.Save(path);
                var restoredPolicy = new TrainingNet();
                Check(restoredPolicy.Load(path) && restoredPolicy.Updates == policy.Updates && restoredPolicy.Choose(firstContext, 10, .99, 0) == 1 && restoredPolicy.Choose(secondContext, 10, .99, 0) == 3, "choice policy persists");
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
