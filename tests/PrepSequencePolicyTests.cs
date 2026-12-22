using System;
using System.IO;

namespace ChefBot
{
    static class PrepSequencePolicyTests
    {
        static int checks;
        static void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
        static void Train(PrepSequencePolicy p, string context, string[] options, string fastest, int rounds)
        {
            for (int i = 0; i < rounds; i++)
            {
                string first = p.Choose(context, options, true);
                Check(p.Observe(context, first, first == fastest ? 8 : 24), "actual completed set accepted");
            }
        }
        static void Main()
        {
            var p = new PrepSequencePolicy();
            string[] pair = { "rare", "well" };
            Check(p.Choose("table", pair, false) == "rare", "cold preserves input order");
            Check(p.Choose("table", new string[0], true) == null && p.Choose("table", null, true) == null, "empty safe");
            Check(float.IsNaN(p.Estimate("table", "rare")), "unseen estimate unknown");
            Train(p, "table", pair, "well", 96);
            Check(p.Choose("table", pair, false) == "well", "learns well first when actually faster");
            var opposite = new PrepSequencePolicy();
            Train(opposite, "table", pair, "rare", 96);
            Check(opposite.Choose("table", pair, false) == "rare", "reversed measured times reverse preference");
            Train(p, "table", pair, "rare", 1200);
            Check(p.Choose("table", pair, false) == "rare", "continued exploration adapts to changed timings");
            Check(p.Samples("table", "rare") + p.Samples("table", "well") == p.Updates, "only executed action receives sample");
            var three = new PrepSequencePolicy();
            string[] options = { "a", "a", "b", "c" };
            for (int i = 0; i < 9; i++) three.Observe("three", three.Choose("three", options, true), 10);
            Check(three.Samples("three", "a") == 3 && three.Samples("three", "b") == 3 && three.Samples("three", "c") == 3, "balanced distinct warmup for more than two actions");
            Train(three, "three", options, "c", 160);
            Check(three.Choose("three", options, false) == "c", "third alternative can win");
            three.Observe("rush", "b", 4);
            for (int i = 0; i < 64; i++) Check(three.Choose("rush", options, false) == "b", "rush never explores unseen actions");
            Check(three.Samples("rush", "a") == 0 && three.Samples("rush", "c") == 0, "selection alone trains nothing");
            Check(three.Choose("other", options, false) == "a", "context isolated");
            int before = three.Updates;
            foreach (float bad in new[] { float.NaN, float.PositiveInfinity, -1f, 0f, 601f })
                Check(!three.Observe("three", "a", bad), "invalid duration rejected");
            Check(!three.Observe(null, "a", 4) && !three.Observe("three", "", 4) && !three.Observe(new string('x', 513), "a", 4), "invalid keys rejected");
            Check(three.Updates == before, "invalid samples do not update");
            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".bin");
            try
            {
                three.Save(file); three.Save(file);
                var q = new PrepSequencePolicy();
                Check(q.Load(file), "atomic save and replacement reload");
                Check(q.Updates == three.Updates && q.Samples("three", "c") == three.Samples("three", "c") && q.Estimate("three", "c") == three.Estimate("three", "c"), "sample counts and times persist");
                Check(q.Choose("three", options, false) == "c", "learned order survives reload");
                File.WriteAllBytes(file, new byte[] { 1, 2 });
                Check(!q.Load(file) && q.Updates == three.Updates && q.Choose("three", options, false) == "c", "corrupt reload preserves learned state");
                using (var w = new BinaryWriter(File.Create(file))) { w.Write(1); w.Write(10); w.Write(8193); }
                Check(!q.Load(file), "oversized count rejected");
                three.Save(file);
                using (var w = new FileStream(file, FileMode.Append)) w.WriteByte(0);
                Check(!q.Load(file), "trailing data rejected");
            }
            finally { if (File.Exists(file)) File.Delete(file); if (File.Exists(file + ".tmp")) File.Delete(file + ".tmp"); }
            Console.WriteLine("PrepSequencePolicy: " + checks + " checks passed");
        }
    }
}
