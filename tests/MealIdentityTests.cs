using System;
using System.Collections.Generic;
using ChefBot;

static class MealIdentityTests
{
    struct Order
    {
        public int Group, Item, Extra, Position;
        public int[] Components, Sides;
    }
    static bool Same(Order a, Order b) => MealMatch.SameOrder(
        a.Group, a.Item, a.Extra, a.Components, a.Sides,
        b.Group, b.Item, b.Extra, b.Components, b.Sides);
    static int checks;
    static void Check(bool value, string name)
    { if (!value) throw new Exception(name); checks++; }
    static void Main()
    {
        var original = new Order { Group = 323, Item = -1034349623,
            Components = new[] {793377380, 744193417}, Position = 1 };
        var live = original;
        live.Position = 2;
        Check(Same(original, live), "held medium remains valid after representative changes");
        Check(HobService.DemandLive(new[] { original, original }, new[] { live },
            new HashSet<int> { 0 }, Same), "handed off portion and moved remaining demand keep batch live");
        Check(!HobService.DemandLive(new[] { original, original }, new[] { live },
            new HashSet<int>(), Same), "single demand never reserves two portions");
        Check(!HobService.DemandLive(new[] { original }, new Order[0],
            new HashSet<int>(), Same), "served final portion closes demand");
        live.Group++;
        Check(!Same(original, live), "different group"); live = original;
        live.Item++;
        Check(!Same(original, live), "different item"); live = original;
        live.Extra++;
        Check(!Same(original, live), "different extra"); live = original;
        live.Components = new[] {793377380, 1936140106};
        Check(!Same(original, live), "rare cannot replace medium"); live = original;
        live.Sides = new[] {-1520921913};
        Check(!Same(original, live), "broccoli variant remains distinct"); live = original;
        live.Components = new[] {744193417, 793377380};
        Check(Same(original, live), "component order is immaterial");
        Console.WriteLine("Passed {0} meal identity checks.", checks);
    }
}
