using System;
using System.IO;
using System.Linq;
namespace ChefBot
{
    static class MethodMemoryTests
    {
        static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }
        static int Main()
        {
            var ways = new[] { "a", "b" }; var even = new double[] { 10, 10 }; var random = new Random(4);
            Func<double, double> noisy = t => Math.Max(0, t + (random.NextDouble() + random.NextDouble() + random.NextDouble() - 1.5) * 2);
            Func<MethodMemory, double, double, int, double> play = (m, a, b, n) =>
            {
                int second = 0;
                for (int i = 0; i < n; i++) { int k = m.Choose("x", ways, even); if (k == 1 && i >= n / 2) second++; m.Observe("x", ways[k], noisy(k == 0 ? a : b), true); }
                return second / (n - n / 2.0);
            };
            var one = new MethodMemory();
            Check(one.Choose("x", ways, new double[] { 5, 9 }) == 0 && one.Choose("x", ways, new double[] { 9, 5 }) == 1, "starts from the best guess");
            double use = play(one, 10, 9, 400);
            Check(use > .6, "one second faster is noticed: " + use);
            use = play(one, 7, 9, 300);
            Check(use < .4, "gives up an old habit when the other way gets better: " + use);
            var fail = new MethodMemory();
            for (int i = 0; i < 3; i++) fail.Observe("x", "a", 1, false);
            Check(fail.Choose("x", ways, new double[] { 1, 3 }) == 1, "a way that fails is replaced");
            Check(fail.Trouble("x", "a") > 0 && fail.Trouble("x", "b") == 0, "repeated failure makes the planner look elsewhere");
            for (int i = 0; i < 6; i++) fail.Observe("x", "a", 1, true);
            Check(fail.Trouble("x", "a") == 0, "the planner uses it again once it works");
            for (int i = 0; i < 30; i++) fail.Observe("x", "a", 1, true);
            Check( fail.Cost("x", "a", 1) < 3 && fail.Choose("x", ways, new double[] { 1, 3 }, 0) == 0, "and it is forgiven once it works");
            var lucky = new MethodMemory();
            for (int i = 0; i < 20; i++) lucky.Observe("x", "a", 9.5 + i % 2, true);
            lucky.Observe("x", "b", 9.6, true);
            Check(lucky.Cost("x", "b", 10) > 9.8, "one lucky try is not proof");
            var day = new MethodMemory(); var guess = new double[] { 3, 10 };
            day.Observe("x", "a", 55, true);
            Check(day.Choose("x", ways, day.OnSameLevel("x", ways, guess), .5) == 0, "a busy minute is not blamed on the dish that was tried");
            for (int i = 0; i < 6; i++) { day.Observe("x", "a", 55 + i % 2, true); day.Observe("x", "b", 35 + i % 2, true); }
            Check(day.Choose("x", ways, day.OnSameLevel("x", ways, guess), .5) == 1, "but a really better order wins over the first guess");
            var pots = new MethodMemory(); var flat = new double[] { 5, 5 };
            int firstWay = pots.ChooseMeasured("p", ways, flat); pots.Observe("p", ways[firstWay], 1, true);
            Check(pots.ChooseMeasured("p", ways, flat) != firstWay, "the other way is timed too, however good the first one was");
            foreach (int better in new[] { 0, 1 })
            {
                var m = new MethodMemory(); int used = 0;
                for (int i = 0; i < 40; i++) { int k = m.ChooseMeasured("p", ways, flat); if (i >= 10 && k == better) used++; m.Observe("p", ways[k], noisy(k == better ? 5 : 8), true); }
                Check(used >= 24, "the faster way becomes the habit: " + better + " " + used);
                string kept = Path.GetTempFileName();
                try { m.Save(kept); Check(MethodMemory.Load(kept).ChooseMeasured("p", ways, flat, 0) == better, "and is still known after a restart"); } finally { File.Delete(kept); }
            }
            var refused = new MethodMemory(); int fills = 0;
            for (int i = 0; i < 20; i++) { int k = refused.ChooseMeasured("p", ways, flat); if (k == 0) fills++; refused.Observe("p", ways[k], 5, k != 0); }
            Check(fills <= 3, "a way the game refuses is dropped: " + fills);
            var early = new MethodMemory(); early.Observe("old", "a", 10, true); var morning = early.Copy();
            for (int i = 0; i < 4; i++) { early.Observe("new", "fast", 5, true); early.Observe("new", "slow", 20, true); early.Observe("old", "a", 30, true); early.Observe("one", "do", 2, false); }
            double kept5 = early.Tries("new", "fast"); int faded = early.KeepEfficient(morning);
            Check(faded == 2 && early.Tries("new", "fast") == kept5 && early.Tries("new", "slow") < 1 && early.Tries("one", "do") < 1, "an unfinished day keeps the good way and fades the slow one");
            Check(early.ChooseMeasured("new", new[] { "slow", "fast" }, new double[] { 1, 1 }, 0) == 1, "the slow way is not tried again at once");
            Check(early.Cost("old", "a", 10) > 15 && morning.Tries("old", "a") == 1, "a known way that got worse is remembered as worse");
            string path = Path.Combine(Path.GetTempPath(), "methods-" + Guid.NewGuid().ToString("N"));
            try
            {
                one.Save(path); var back = MethodMemory.Load(path);
                Check(Math.Abs(back.Cost("x", "a", 5) - one.Cost("x", "a", 5)) < 1e-6 && back.Seconds("x", "a") > 0, "survives a restart");
                var bad = new MethodMemory(); for (int i = 0; i < 3; i++) bad.Observe("s", "w", 1, false);
                bad.Save(path); Check(MethodMemory.Load(path).Trouble("s", "w") == 0, "old failures are tried again on a new day");
                File.WriteAllText(path, "methods1\nx\ta\tNaN\t1\t1\t1\t1"); Check(!MethodMemory.Load(path).Lines("").Any(), "damaged file is ignored");
            }
            finally { File.Delete(path); }
            // A table was lost right after stock was made: next time the other part of the plate comes first, for any dish.
            var late = new MethodMemory(); string[] kinds = { "part", "stock" }; double[] hunch = { 20, 0 };
            for (int i = 0; i < 3; i++) { late.Observe("p", "stock", 30, true); late.Observe("p", "part", 32, true); }
            Check(late.Choose("p", kinds, hunch, 0) == 1, "stock looked quicker"); double tries = late.Tries("p", "stock");
            late.Blame("p", "stock", 60 * MethodMemory.Share(5, 90));
            Check(late.Choose("p", kinds, new double[] { 0, 0 }, 0) == 0 && late.Tries("p", "stock") == tries, "the lost table changes the choice");
            Check(MethodMemory.Share(90, 90) == 0 && MethodMemory.Share(0, 90) == 1 && MethodMemory.Share(-1, 90) == 0, "only what came shortly before");
            Check(MethodMemory.Urgency(1) == 1 && MethodMemory.Urgency(0) == 4 && MethodMemory.Urgency(.1f) > MethodMemory.Urgency(.6f), "a guest about to leave weighs more");
            Console.WriteLine("method memory tests passed"); return 0;
        }
    }
}
