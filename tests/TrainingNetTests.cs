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
            var midDay = Path.GetTempFileName();
            try
            {
                Check(net.Dirty, "completed update requires checkpoint");
                net.Save(midDay);
                var restart = new TrainingNet();
                Check(!net.Dirty && restart.Load(midDay) && restart.Updates == 1 && restart.W1[0,0] == net.W1[0,0], "restart before day end preserves weights");
            }
            finally { File.Delete(midDay); }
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
            var review = new TrainingNet();
            review.LearnChoice(0, x, 1, 1);
            Check(review.Remembered == 1 && review.Replays == 0, "single outcome cannot trigger replay");
            review.LearnChoice(0, x, 1, 1);
            Check(review.Remembered == 1 && review.Replays == 1 && review.Updates == 2, "repeat reviews error without adding observed events");
            for (int i=0; i<300; i++) review.LearnChoice(0, new float[] { (i%20)/10f-1, (i/20)/10f-1, 0,0,0 }, 0, 1);
            Check(review.Remembered == 256, "memory is bounded");
            var sparse = new TrainingNet();
            sparse.LearnChoice(0, x, 1, 1);
            sparse.LearnChoice(0, new float[] { -1, 0, 0, 0, 0 }, 0, 0);
            Check(sparse.Replays == 0, "singleton waits for two distinct decisions");
            sparse.Preview(x, 1); float sparseBefore = sparse.Outputs[1];
            sparse.LearnChoice(0, new float[] { 1, -1, 0, 0, 0 }, 2, 0);
            sparse.Preview(x, 1);
            Check(sparse.Replays == 1 && sparse.Outputs[1] > sparseBefore, "sparse nonlocal evidence gets one weak replay");
            int sparseReplays = sparse.Replays;
            sparse.LearnChoice(0, new float[] { 0, 1, 0, 0, 0 }, 2, 0);
            Check(sparse.Replays == sparseReplays, "singleton rehearsal budget exhausted");
            var reversal = new TrainingNet();
            for (int i = 0; i < 10; i++) reversal.LearnChoice(0, x, 1, 1);
            int reversalReplays = reversal.Replays;
            reversal.LearnChoice(0, x, 1, -1);
            Check(reversal.Replays == reversalReplays, "one reversal is not repeatedly confirmed");
            var cross = new TrainingNet();
            var distant = new float[] { -1, -1, 1, 0, 1 };
            cross.LearnChoice(0, x, 1, 1); cross.LearnChoice(0, x, 1, 1);
            cross.LearnChoice(0, x, 3, -1); cross.LearnChoice(0, x, 3, -1);
            cross.Preview(x, 1); float rememberedBefore = cross.Outputs[1];
            int replayBefore = cross.Replays;
            cross.LearnChoice(1, distant, 0, 0);
            Check(cross.Replays == replayBefore + 2 && cross.Updates == 5, "two cross-context priorities replay without new nearby evidence");
            cross.Preview(x, 1);
            Check(cross.Outputs[1] > rememberedBefore, "cross-context replay improves remembered reward");
            replayBefore = cross.Replays;
            for (int i = 0; i < 30; i++) cross.LearnChoice(1, distant, 0, 0);
            Check(cross.Replays - replayBefore <= 16 + 30, "old evidence has finite rehearsal budget");
            replayBefore = cross.Replays;
            for (int i = 0; i < 20; i++) { cross.Preview(x, 1); cross.Choose(x, 1, .99, 0); cross.StartDay(); cross.EndDay(); }
            Check(cross.Replays == replayBefore, "inference and day boundaries never schedule replay");
            cross.LearnChoice(0, x, 1, -1);
            cross.Preview(x, 1);
            Check(cross.Outputs[1] < rememberedBefore, "fresh reversal corrects old positive evidence immediately");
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
            var contextual = new TrainingNet();
            var noContext = new float[] { .2f, .4f, -.1f, 1, 0, 0 };
            var readyTable = new float[] { .2f, .4f, -.1f, 1, 0, 1 };
            contextual.Preview(x, 0); float legacyOutput = contextual.Outputs[0];
            contextual.Preview(readyTable, 0);
            Check(contextual.Outputs[0] == legacyOutput && contextual.W1.GetLength(0) == 5, "optional input starts neutral and UI keeps five weights");
            for (int i = 0; i < 800; i++)
            {
                contextual.LearnChoice(0, noContext, 1, -1); contextual.LearnChoice(0, noContext, 3, 1);
                contextual.LearnChoice(0, readyTable, 1, 1); contextual.LearnChoice(0, readyTable, 3, -1);
            }
            Check(contextual.Choose(noContext, 10, .99, 0) == 3 && contextual.Choose(readyTable, 10, .99, 0) == 1, "sixth input independently distinguishes ready table");
            contextual.Preview(noContext, 0); float zeroContextOutput = contextual.Outputs[0]; contextual.Preview(x, 0);
            Check(contextual.Outputs[0] == zeroContextOutput, "five inputs equal absent sixth after training");
            Reject(() => contextual.Preview(new float[7], 0)); Reject(() => contextual.Choose(new float[4], 10, .99, 0));
            Reject(() => contextual.LearnChoice(0, new float[] { 0, 0, 0, 0, 0, float.NaN }, 1, 1));
            var observedContext = new TrainingNet(); observedContext.Observe(0, readyTable, 1, 20); observedContext.EndDay();
            Check(observedContext.Updates == 1 && observedContext.Inputs.Length == 6, "six input observation trains terminal transition");
            string path = Path.Combine(Path.GetTempPath(), "training-net-" + Guid.NewGuid().ToString("N"));
            try
            {
                sparse.Save(path);
                var continued = new TrainingNet();
                Check(continued.Load(path), "v4 exhausted singleton checkpoint loads");
                int savedReplays = continued.Replays;
                var nextSparse = new float[] { 0, 0, -1, 0, 0 };
                sparse.LearnChoice(0, nextSparse, 2, 0);
                continued.LearnChoice(0, nextSparse, 2, 0);
                Check(continued.Replays == savedReplays && sparse.Replays == continued.Replays, "reload does not replenish singleton budget");
                sparse.Preview(x, 1); continued.Preview(x, 1);
                Check(sparse.Outputs[1] == continued.Outputs[1], "v4 continuation matches uninterrupted weights");
                var budgeted = new TrainingNet();
                budgeted.LearnChoice(0, x, 1, 1); budgeted.LearnChoice(0, x, 1, 1);
                budgeted.LearnChoice(0, distant, 0, 0);
                budgeted.Save(path);
                var continuedCross = new TrainingNet(); Check(continuedCross.Load(path), "v4 confirmed budgets load");
                for (int i = 0; i < 10; i++) { budgeted.LearnChoice(0, distant, 0, 0); continuedCross.LearnChoice(0, distant, 0, 0); }
                budgeted.Preview(x, 1); continuedCross.Preview(x, 1);
                Check(budgeted.Replays == continuedCross.Replays && budgeted.Outputs[1] == continuedCross.Outputs[1], "confirmed replay continuation preserves remaining budgets");
                terminal.Save(path);
                var v1Bytes = File.ReadAllBytes(path);
                Check(BitConverter.ToInt32(v1Bytes, 4) == 1 && v1Bytes.Length == 268, "five input save preserves v1 layout");
                var legacy = new TrainingNet(); Check(legacy.Load(path), "v1 loads before context use");
                terminal.Preview(x, 0); legacy.Preview(x, 0);
                Check(legacy.Outputs[0] == terminal.Outputs[0], "v1 output loads identically");
                legacy.Save(path); Check(Convert.ToBase64String(v1Bytes) == Convert.ToBase64String(File.ReadAllBytes(path)), "v1 roundtrip byte identical");
                contextual.Save(path);
                var v3 = File.ReadAllBytes(path);
                Check(BitConverter.ToInt32(v3, 4) == 4 && contextual.Replays > 0, "replay data stored");
                // Strip v4 budgets to construct the original v3 replay layout.
                byte[] oldV3;
                using (var source = new BinaryReader(new MemoryStream(v3)))
                using (var destination = new MemoryStream())
                using (var writer = new BinaryWriter(destination))
                {
                    writer.Write(source.ReadBytes(292));
                    writer.Write(source.ReadInt32()); int size = source.ReadInt32(); writer.Write(size);
                    for (int i = 0; i < size; i++)
                    {
                        writer.Write(source.ReadInt32()); writer.Write(source.ReadInt32()); writer.Write(source.ReadSingle());
                        int length = source.ReadInt32(); writer.Write(length);
                        writer.Write(source.ReadBytes(length * 4)); source.ReadInt32();
                    }
                    writer.Flush(); oldV3 = destination.ToArray(); BitConverter.GetBytes(3).CopyTo(oldV3, 4);
                }
                File.WriteAllBytes(path, oldV3);
                var oldReplay = new TrainingNet();
                Check(oldReplay.Load(path) && oldReplay.Remembered == 4 && oldReplay.Replays == contextual.Replays, "old v3 replay layout loads");
                Check(oldReplay.Choose(noContext, 10, .99, 0) == 3 && oldReplay.Choose(readyTable, 10, .99, 0) == 1, "v3 decisions preserved");
                File.WriteAllBytes(path, v3);
                var resumed = new TrainingNet();
                Check(resumed.Load(path) && resumed.Remembered == 4 && resumed.Replays == contextual.Replays && resumed.Updates == 3200, "restart retains four alternatives without inflating updates");
                var invalidBudget = (byte[])v3.Clone(); BitConverter.GetBytes(9).CopyTo(invalidBudget, invalidBudget.Length - 4);
                File.WriteAllBytes(path, invalidBudget);
                Check(!resumed.Load(path) && resumed.Remembered == 4, "invalid persisted budget rejected atomically");
                var truncated = new byte[v3.Length-1]; Array.Copy(v3, truncated, truncated.Length); File.WriteAllBytes(path, truncated);
                Check(!resumed.Load(path) && resumed.Remembered == 4, "truncated replay leaves model intact");
                // Legacy v2 has the same weights and no replay suffix.
                var v2Bytes = new byte[292]; Array.Copy(v3, v2Bytes, v2Bytes.Length);
                BitConverter.GetBytes(2).CopyTo(v2Bytes, 4); File.WriteAllBytes(path, v2Bytes);
                Check(BitConverter.ToInt32(v2Bytes, 4) == 2 && v2Bytes.Length == v1Bytes.Length + 24, "context save uses v2 extra weights");
                Check(legacy.Load(path) && legacy.Choose(noContext, 10, .99, 0) == 3 && legacy.Choose(readyTable, 10, .99, 0) == 1, "v2 context decisions persist");
                legacy.Save(path); Check(Convert.ToBase64String(v2Bytes) == Convert.ToBase64String(File.ReadAllBytes(path)), "v2 roundtrip byte identical");
                File.WriteAllBytes(path, v1Bytes); Check(legacy.Load(path), "v1 replaces prior context model");
                legacy.Preview(readyTable, 0); terminal.Preview(x, 0);
                Check(legacy.Outputs[0] == terminal.Outputs[0], "v1 loading resets prior extra weights");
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
