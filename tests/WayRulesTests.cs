using System;
using System.Collections.Generic;
using System.Linq;
namespace ChefBot
{
    static class WayRulesTests
    {
        static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }
        // Learns from simulated aisles: true seconds per way, noisy.
        static string Learned(double yield, double wait, double other, out int worst)
        {
            var m = new MethodMemory(); var r = new Random(5); var ways = WayRules.Ways(true, true); var guess = ways.Select(WayRules.Guess).ToList();
            var real = new Dictionary<string, double> { ["yield"] = yield, ["wait"] = wait, ["other"] = other }; var last = new List<string>();
            for (int i = 0; i < 60; i++) { string w = ways[m.ChooseMeasured("a", ways, guess, .5)]; m.Observe("a", w, real[w] * (.8 + .4 * r.NextDouble()), true); if (i >= 30) last.Add(w); }
            worst = last.Count(w => real[w] == real.Values.Max()); return last.GroupBy(w => w).OrderByDescending(g => g.Count()).First().Key;
        }
        static int Main()
        {
            // One aisle, z = 3, dead end at x = -1 except for a door below it.
            var free = new HashSet<(int x, int z)>(Enumerable.Range(-1, 7).Select(x => (x, 3)).Concat(new[] { (-1, 2), (-1, 1) }));
            var cook = (0, 3); var route = new[] { (0, 3), (-1, 3) };
            var exit = WayRules.Exit((-1, 3), route, (a, b) => free.Contains(b), c => c == cook);
            Check(exit != null && exit.Count == 1 && exit[0] == (-1, 2), "leaves through the door, not past the cook");
            free.Remove((-1, 2));
            Check(WayRules.Exit((-1, 3), route, (a, b) => free.Contains(b), c => c == cook) == null, "no way out is reported");
            Check(Learned(2, 5, 9, out int bad) == "yield" && bad < 5, "learns that leaving is quickest");
            Check(Learned(8, 2, 9, out bad) == "wait" && bad < 5, "or that waiting is");
            Check(Learned(9, 8, 3, out bad) == "other" && bad < 5, "or that another station is");
            Check(!WayRules.Ways(false, false).Contains("yield"), "a cook at work is not pushed away");
            var memory = new MethodMemory();
            Func<float, float, string> hot = (burn, back) => { string c = WayRules.HotContext(burn, back); return WayRules.HotWays[memory.Choose(c, WayRules.HotWays, WayRules.HotGuess(burn, back), .5)]; };
            Check(hot(4, 8) == "off" && hot(12, 3) == "go", "first guess: food that would burn comes off, the rest stays");
            for (int i = 0; i < 6; i++) memory.Observe(WayRules.HotContext(12, 3), "go", 12, false);
            Check(hot(12, 3) == "off", "burned anyway: learns to take it off");
            Console.WriteLine("way tests passed"); return 0;
        }
    }
}
