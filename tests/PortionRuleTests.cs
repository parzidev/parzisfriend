using System;
using System.Linq;
namespace ChefBot
{
    static class PortionRuleTests
    {
        static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }
        static int Main()
        {
            const int plate = 1, pot = 2, bowl = 3, meal = 4;
            Check(PortionRule.UseAct(true, false, false) && PortionRule.UseAct(true, true, false), "an empty hand never grabs the pot");
            Check(PortionRule.UseAct(false, false, false) && !PortionRule.UseAct(false, true, false), "a plate grabs only where the dish allows it");
            Check(!PortionRule.UseAct(true, false, true), "respects dishes that block act");
            Check(PortionRule.Taken(0, bowl, true, pot, bowl) && !PortionRule.Taken(0, pot, true, pot, bowl) && !PortionRule.Taken(0, 0, false, pot, bowl), "the whole pot is not a portion");
            Check(PortionRule.Taken(plate, meal, true, pot, bowl) && PortionRule.Taken(meal, meal, true, pot, bowl), "food was added to the plate");
            Check(!PortionRule.Taken(plate, plate, false, pot, bowl) && !PortionRule.Taken(plate, pot, true, pot, bowl) && !PortionRule.Taken(plate, 0, true, pot, bowl), "nothing was added");
            var dish = new[] { 10, 20, 10 }; var time = new[] { 13f, 45f, 20f };
            Check(PortionRule.Order(dish, time, d => .5).SequenceEqual(new[] { 1, 0, 2 }), "the long dish first, a dish keeps its own order");
            Check(PortionRule.Order(dish, time, d => d == 20 ? .1 : .9).SequenceEqual(new[] { 0, 2, 1 }), "a dish nobody orders does not go first");
            Check(PortionRule.Order(dish, new[] { 5f, 5f, 5f }, d => 1).SequenceEqual(new[] { 0, 2, 1 }), "ties keep the menu order");
            var f = new DemandForecast();
            Check(Math.Abs(f.Chance(20, 2) - .5) < 1e-6, "an unseen menu is shared evenly");
            for (int i = 0; i < 10; i++) f.Observe(new[] { "10:0:1:", i % 5 == 0 ? "10:0:2:" : "10:0:1:" });
            Check(f.Chance(10, 2) > .95 && f.Chance(20, 2) < .25 && f.Chance(1, 2) == f.Chance(20, 2), "learns which dish is ordered");
            for (int i = 0; i < 40; i++) f.Observe(new[] { "20:0::" });
            Check(f.Chance(20, 2) > f.Chance(10, 2), "follows new orders");
            Console.WriteLine("portion rule tests passed"); return 0;
        }
    }
}
