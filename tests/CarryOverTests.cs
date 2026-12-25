using System;
using System.IO;
namespace ChefBot
{
    static class CarryOverTests
    {
        static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }
        static int Main()
        {
            string all = Path.Combine(Path.GetTempPath(), "carry-" + Guid.NewGuid().ToString("N")), first = Path.Combine(all, "a"), next = Path.Combine(all, "b");
            try
            {
                Check(LocalLearning.CarryOver(all, first) == null, "a first restaurant has nothing to take along");
                Directory.CreateDirectory(first); var m = new MethodMemory();
                for (int i = 0; i < 10; i++) { m.Observe("aisle:x", "yield", 2, true); m.Observe("aisle:x", "wait", 9, true); }
                m.Save(Path.Combine(first, "methods-v1.tsv")); File.WriteAllText(Path.Combine(first, "jobs-v1.bin"), "jobs"); File.WriteAllText(Path.Combine(first, "waiter-routes-v1.bin"), "map");
                Check(LocalLearning.CarryOver(all, next) == "a", "taken from the last restaurant");
                var known = MethodMemory.Load(Path.Combine(next, "methods-v1.tsv")); var ways = new[] { "wait", "yield" };
                Check(ways[known.ChooseMeasured("aisle:x", ways, new double[] { 1, 1 }, 0)] == "yield", "still knows what was quickest");
                for (int i = 0; i < 6; i++) { known.Observe("aisle:x", "yield", 20, true); known.Observe("aisle:x", "wait", 1, true); }
                Check(ways[known.Choose("aisle:x", ways, new double[] { 1, 1 }, 0)] == "wait", "a different kitchen overrules it soon");
                Check(File.Exists(Path.Combine(next, "jobs-v1.bin")) && !File.Exists(Path.Combine(next, "waiter-routes-v1.bin")), "routes of the old map stay there");
                File.WriteAllText(Path.Combine(next, "jobs-v1.bin"), "own"); Check(LocalLearning.CarryOver(all, next) == null && File.ReadAllText(Path.Combine(next, "jobs-v1.bin")) == "own", "an existing restaurant is never touched");
                // Fifteen busy days: the memory stays readable and small.
                var longRun = new MethodMemory(); var r = new Random(1); string file = Path.Combine(all, "long.tsv");
                for (int day = 0; day < 15; day++) { for (int i = 0; i < 2000; i++) longRun.Observe("c" + i % 150, "w" + r.Next(3), r.NextDouble() * 60, r.Next(5) > 0); longRun.Save(file); longRun = MethodMemory.Load(file); }
                Check(new FileInfo(file).Length < 100000 && longRun.Tries("c1", "w0") > 0 && longRun.Tries("c1", "w0") < 40, "fifteen days fit");
                Console.WriteLine("carry over tests passed"); return 0;
            }
            finally { if (Directory.Exists(all)) Directory.Delete(all, true); }
        }
    }
}
