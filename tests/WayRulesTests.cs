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
            Check(WayRules.WaiterFirst(5, 14, 0) && WayRules.WaiterFirst(5, 14, 3.9f) && WayRules.WaiterFirst(5, -1, 0), "the nearer waiter takes the last plate");
            Check(!WayRules.WaiterFirst(5, 14, 4) && !WayRules.WaiterFirst(9, 3, 0) && !WayRules.WaiterFirst(-1, 3, 0), "but the table is never left without its meal");
            Check(WayRules.WalkLimit(0) == 4 && WayRules.WalkLimit(3) == 4 && WayRules.WalkLimit(16) > 11 && WayRules.WalkLimit(99) == 20, "a far stain gets the time to walk there");
            var stains = new[] { (5f, 0f), (5f, 1f), (5f, 2f), (-1f, 3f) };
            float one = WayRules.Round((0, 0), (-6, 4), new[] { stains[0] }), all = WayRules.Round((0, 0), (-6, 4), stains);
            Check(all > one && WayRules.PerSpot(all, 4) < one / 2, "a round costs less for each stain than a trip for one");
            Check(WayRules.PerSpot(12, 0) == 12 && WayRules.PerSpot(12, 4) == 3 && WayRules.Round((0, 0), (3, 0), new (float, float)[0]) == 1, "shared time");
            // 25 December: the washer at (3,3) had to leave through (2,2), the cook stood on (2,3) in between.
            var hall = new HashSet<(int x, int z)>(Enumerable.Range(-1, 7).Select(x => (x, 3)).Concat(new[] { (2, 2) })); var asks = (2, 3); var way = new[] { (2, 3), (3, 3), (4, 3), (5, 3) };
            Check(WayRules.Exit((3, 3), way, (a, b) => hall.Contains(b), c => c == asks) == null, "no way out beside the cook");
            var past = WayRules.Exit((3, 3), way, (a, b) => hall.Contains(b), c => false); var give = new HashSet<(int x, int z)>(past) { (3, 3) };
            var back = WayRules.Exit(asks, give, (a, b) => hall.Contains(b), c => c == (3, 3));
            Check(past[past.Count - 1] == (2, 2) && back != null && back[0] == (1, 3), "the cook steps back and the washer gets out");
            Check(Learned(2, 5, 9, out int bad) == "yield" && bad < 5, "learns that leaving is quickest");
            Check(Learned(8, 2, 9, out bad) == "wait" && bad < 5, "or that waiting is");
            Check(Learned(9, 8, 3, out bad) == "other" && bad < 5, "or that another station is");
            Check(!WayRules.Ways(false, false).Contains("yield"), "a cook at work is not pushed away");
            // Mince: cooked after 2.7 s, burnt 2.7 s later. The errands are the ones that burnt it on 25 December.
            foreach (float errand in new[] { 3f, 5.6f, 6.5f, 7.3f }) Check(WayRules.TakeOff(5.4f, errand), "mince comes off before an errand of " + errand);
            Check(!WayRules.TakeOff(30, 10) && WayRules.TakeOff(18, 10), "a pie may stay while there is plenty of time");
            Check(WastePolicy.Burnt(-1960690485) && !WastePolicy.Burnt(177461183), "only burnt food is burnt");
            // The dishwasher helps the cook, 25 December.
            Check(HelpRules.Safe(0) && !HelpRules.Safe(2.7f), "food that can burn is not for the helper");
            Check(HelpRules.HelperLeaves(false, false) && HelpRules.HelperLeaves(false, true) && HelpRules.HelperLeaves(true, true) && !HelpRules.HelperLeaves(true, false), "the cook with empty hands lets a loaded helper through, else the helper leaves");
            Check(HelpRules.Sooner(3, 9) && !HelpRules.Sooner(17, 6) && !HelpRules.Sooner(5, 5), "no help from the far end for a cook without work");
            var help = new MethodMemory(); string when = HelpRules.Context(.6f, true);
            Check(when == "help:calm:busy" && HelpRules.Context(.2f, false) == "help:urgent:free", "the situation names no dish");
            Check(help.Choose(when, HelpRules.Ways, HelpRules.Prior(true), 0) == 0, "first guess: help a busy cook");
            for (int i = 0; i < 6; i++) { help.Observe(when, "help", 90, true); help.Observe(when, "leave", 40, true); }
            Check(help.Choose(when, HelpRules.Ways, HelpRules.Prior(true), 0) == 1, "help that holds the kitchen up stops");
            // Four of five guests wanted soup, and two of three pots held pasta for the fifth.
            int Pots(MethodMemory m, double chance) => m.Choose(HelpRules.PotContext(chance), HelpRules.PotWays, HelpRules.PotPrior(chance), 0);
            var pots = new MethodMemory(); Check(Pots(pots, .8) == 1 && Pots(pots, .3) == 0, "first guess: a second pot of what everybody orders");
            for (int i = 0; i < 5; i++) { pots.Observe(HelpRules.PotContext(.8), "double", 120, true); pots.Observe(HelpRules.PotContext(.8), "one-each", 60, true); }
            Check(Pots(pots, .8) == 0, "the days decide");
            // Soup is taken from the pot by hand; anything with a part, a topping or a side is plated by the cook.
            Check(HelpRules.NoPlating(7, 0, null, null) && HelpRules.NoPlating(7, 0, new[] { 0, 7 }, new int[0]), "a plain portion needs no cook");
            Check(!HelpRules.NoPlating(7, 3, null, null) && !HelpRules.NoPlating(7, 0, new[] { 9 }, null) && !HelpRules.NoPlating(7, 0, null, new[] { 4 }), "a dressed one does");
            Check(HelpRules.FromPot(2, 0, 3) == 2 && HelpRules.FromPot(2, 1, 3) == 1 && HelpRules.FromPot(4, 0, 3) == 3 && HelpRules.FromPot(1, 2, 3) == 0, "portions count once");
            Check(HelpRules.PartsWanted(0) == 2 && HelpRules.PartsWanted(1) == 3 && HelpRules.PartsWanted(9) == 3, "parts lie ready, but not a counter full of them");
            Check(HelpRules.SparePot(2, 3, 3) && !HelpRules.SparePot(2, 3, 4) && !HelpRules.SparePot(1, 3, 0) && HelpRules.Near(5) && !HelpRules.Near(17), "ordered soup is not poured away; no help across the whole shop");
            Check(HelpRules.PotMayTake(1, true) && !HelpRules.PotMayTake(1, false) && HelpRules.PotMayTake(2, false) && !HelpRules.PotMayTake(0, true), "an ordered pot may take the last pass");
            Check(HelpRules.PartsContext(0) != HelpRules.PartsContext(2) && HelpRules.PartsContext(2) != HelpRules.PartsContext(6), "quiet and busy moments are not mixed");
            Console.WriteLine("way tests passed"); return 0;
        }
    }
}
