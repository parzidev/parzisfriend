using System;
using System.IO;
namespace ChefBot
{
    static class PlatingPolicyTests
    {
        static int checks;
        static void Check(bool ok, string message) { checks++; if (!ok) throw new Exception(message); }
        static readonly string[] Counters = { "near", "far" };
        static readonly float[] Travel = { 1, 8 };
        static void Train(PlatingPolicy p, string winner, int rounds)
        {
            for (int i = 0; i < rounds; i++)
            {
                string choice = p.Choose("meal", Counters, Travel, true);
                Check(p.Observe("meal", choice, choice == winner ? 5 : 18, true), "selected sample accepted");
            }
        }
        static void Main()
        {
            var p = new PlatingPolicy();
            Check(p.Choose("meal", Counters, new float[] { 8, 1 }, false) == "far", "cold travel priority overrides order");
            Check(p.Choose("meal", Counters, Travel, false) == "near", "cold nearest");
            Check(float.IsNaN(p.Estimate("meal", "near")), "unknown estimate");
            Train(p, "far", 96);
            Check(p.Choose("meal", Counters, Travel, false) == "far", "farther measured faster wins");
            Check(p.Samples("meal", "near") + p.Samples("meal", "far") == p.Updates, "only chosen action learns");
            var reverse = new PlatingPolicy(); Train(reverse, "near", 96);
            Check(reverse.Choose("meal", Counters, Travel, false) == "near", "reverse timings reverse choice");
            Train(p, "near", 640);
            Check(p.Choose("meal", Counters, Travel, false) == "near", "adapts after timings reverse");
            var priority = new PlatingPolicy();
            priority.Observe("meal", "near", 5, true); priority.Observe("meal", "far", 8, true);
            priority.Observe("meal", "near", 15, true);
            Check(priority.Choose("meal", Counters, Travel, false) == "far", "slow choice immediately loses priority");
            priority.Observe("meal", "far", 4, false);
            Check(priority.Choose("meal", Counters, Travel, false) == "near", "failed selected choice penalized");
            Check(priority.Estimate("meal", "far") < 30, "failure penalty bounded");
            var unseen = new PlatingPolicy(); unseen.Observe("meal", "far", 10, true);
            Check(unseen.Choose("meal", Counters, Travel, false) == "near", "material unseen travel saving available in rush");
            unseen.Observe("meal", "near", 100, true);
            Check(unseen.Choose("meal", Counters, Travel, false) == "far", "measured total never compared with travel");
            for (int i = 0; i < 20; i++) Check(unseen.Choose("meal", Counters, Travel, false) == "far", "rush stable without exploration");
            Check(unseen.Updates == 2, "selection is not evidence");
            Check(unseen.Choose("other", Counters, Travel, false) == "near", "context isolation");
            Check(unseen.Choose("x", null, null, true) == null && unseen.Choose("x", new string[0], null, true) == null, "empty safe");
            Check(unseen.Choose("x", Counters, new float[] { float.NaN, 2 }, false) == "far", "invalid prediction ignored");
            Check(unseen.Choose("x", Counters, null, false) == null, "missing predictions excluded");
            var shuffled = new PlatingPolicy();
            string[] shuffledCounters = { "far", "near", "mid", "invalid" };
            float[] shuffledTravel = { 8, 1, 1.5f, float.NaN };
            Check(shuffled.Choose("meal", shuffledCounters, shuffledTravel, true) == "near", "cold exploration follows shortest travel, not enumeration");
            shuffled.Observe("meal", "near", 5, true);
            Check(shuffled.Choose("meal", shuffledCounters, shuffledTravel, true) == "mid", "equally undersampled safe candidates use shortest travel");
            for (int i = 1; i < 16; i++)
            {
                string choice = shuffled.Choose("meal", shuffledCounters, shuffledTravel, true);
                Check(choice != "far" && choice != "invalid", "early warm-up avoids long detour and invalid prediction");
                shuffled.Observe("meal", choice, 5, true);
            }
            Check(shuffled.Choose("meal", shuffledCounters, shuffledTravel, true) == "far", "long detour allowed at sparse exploration boundary");
            shuffled.Observe("meal", "far", 2, true);
            Check(shuffled.Choose("meal", shuffledCounters, shuffledTravel, false) == "far", "long route can win from actual faster outcome");
            Check(shuffled.Choose("meal", new[] { "invalid" }, new[] { float.NaN }, true) == null, "invalid predictions never selected");
            int updates = p.Updates;
            foreach (float bad in new[] { float.NaN, float.PositiveInfinity, -1f, 0f, 601f }) Check(!p.Observe("meal", "near", bad, true), "bad duration rejected");
            Check(!p.Observe(null, "near", 3, true) && !p.Observe("meal", "", 3, true) && p.Updates == updates, "invalid keys rejected");
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".bin");
            try
            {
                priority.Save(path); priority.Save(path);
                var q = new PlatingPolicy(); Check(q.Load(path), "reload");
                Check(q.Failed("meal", "far") && !q.Failed("meal", "near")
                    && !q.Failed("meal", "unknown"), "only the failed action is flagged after loading");
                Check(q.Updates == priority.Updates && q.Samples("meal", "far") == priority.Samples("meal", "far") && q.Estimate("meal", "far") == priority.Estimate("meal", "far"), "exact persistence");
                Check(q.Choose("meal", Counters, Travel, false) == "near", "preference survives reload");
                File.WriteAllBytes(path, new byte[] { 1, 2 });
                Check(!q.Load(path) && q.Updates == priority.Updates, "corruption preserves state");
                priority.Save(path); using (var f = new FileStream(path, FileMode.Append)) f.WriteByte(0);
                Check(!q.Load(path), "trailing data rejected");
                using (var w = new BinaryWriter(File.Create(path))) { w.Write(1); w.Write(9000); w.Write(8193); }
                Check(!q.Load(path), "capacity enforced on load");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
            Console.WriteLine("PlatingPolicy: " + checks + " checks passed");
        }
    }
}
