using System.Linq;
using System.Collections.Generic;
using System;
using ChefBot;

internal static class MealMatchTests
{
    static int checks;
    static void Check(string name, bool value)
    {
        if (!value) throw new Exception(name);
        checks++;
    }
    static void Main()
    {
        Check("same multiset", MealMatch.Same(new[] { 1, 2, 1 }, new[] { 2, 1, 1 }));
        Check("missing repeated scoop", !MealMatch.Same(new[] { 1, 2 }, new[] { 1, 1, 2 }));
        Check("wrong topping", !MealMatch.Same(new[] { 1, 2 }, new[] { 1, 3 }));
        Check("unexpected topping", !MealMatch.Same(new[] { 1, 2 }, new[] { 1 }));
        Check("zero placeholders", MealMatch.Same(new[] { 0, 1, 0 }, new[] { 1 }));
        Check("empty simple item", MealMatch.Same(null, new int[0]));
        Check("extra already in components", MealMatch.Same(MealMatch.Required(new[] { 1, 1 }, 1, null), new[] { 1, 1 }));
        Check("separate extra", MealMatch.Same(MealMatch.Required(new[] { 1 }, 2, null), new[] { 1, 2 }));
        Check("repeated sides", MealMatch.Same(MealMatch.Required(new[] { 1 }, 0, new[] { 2, 2 }), new[] { 1, 2, 2 }));
        Check("side same as topping", MealMatch.Same(MealMatch.Required(new[] { 1 }, 0, new[] { 1 }), new[] { 1, 1 }));
        Check("recovery requires same live group", !MealMatch.SameOrder(1, 10, 0, new[]{20}, new[]{30},
            2, 10, 0, new[]{20}, new[]{30}));
        Check("recovery requires exact live sides", !MealMatch.SameOrder(1, 10, 0, new[]{20}, new[]{30},
            1, 10, 0, new[]{20}, new int[0]));
        Check("recovery requires exact doneness", !MealMatch.SameOrder(1, 10, 0, new[]{20}, new[]{30},
            1, 10, 0, new[]{21}, new[]{30}));
        // The waiter with the soup pot: the nearest counter was behind the wall.
        var ways = new Dictionary<string, int> { { "behind the wall", -1 }, { "near", 3 }, { "far", 6 } }; var failed = new List<string>();
        Check("a counter it can walk to", PutDown.Next(ways.Keys, s => ways[s], failed) == "near"); failed.Add("near");
        Check("then the next one", PutDown.Next(ways.Keys, s => ways[s], failed) == "far"); failed.Add("far");
        Check("nothing left", PutDown.Next(ways.Keys, s => ways[s], failed) == null);
        Check("pot of the neighbour counter", PutDown.Mistaken(130, 88, 246, 247, 0) && !PutDown.Mistaken(88, 88, 247, 247, 0) && !PutDown.Mistaken(130, 88, 247, 247, 0) && !PutDown.Mistaken(0, 88, 0, 247, 0));
        Check("empty hand grabs aimed plate", PickupRetry<int>.CanPress(true,true,true,true));
        Check("never put a late pickup back", !PickupRetry<int>.CanPress(false,true,true,true));
        Check("moved plate", !PickupRetry<int>.CanPress(true,false,true,true));
        Check("wrong counter", !PickupRetry<int>.CanPress(true,true,false,true));
        Check("blocked approach", !PickupRetry<int>.CanPress(true,true,true,false));
        Check("recover exact outstanding meal", MealMatch.CanRecover(true, true, true, 2, 1));
        Check("no recovery for other group", !MealMatch.CanRecover(false, true, true, 2, 0));
        Check("no recovery for wrong sides", !MealMatch.CanRecover(true, false, true, 2, 0));
        Check("no recovery without space", !MealMatch.CanRecover(true, true, false, 2, 0));
        Check("no overcommit", !MealMatch.CanRecover(true, true, true, 1, 1));
        Check("no recovery for satisfied demand", !MealMatch.CanRecover(true, true, true, 0, 0));
        Check("one alternate section", MealMatch.CanRetrySection(1, true, true));
        Check("bounded section retries", !MealMatch.CanRetrySection(2, true, true));
        Check("changed hand stops retry", !MealMatch.CanRetrySection(1, false, true));
        Check("changed demand stops retry", !MealMatch.CanRetrySection(1, true, false));
        var retry = new PickupRetry<int>();
        var tried = new HashSet<int>();
        int[] counters = { 1026, 1029 };
        retry.Miss(1, 1026, 10);
        Check("prefer alternative", retry.Rank(1, counters, tried, 11).First() == 1029);
        Check("independent waiter", retry.Rank(2, counters, tried, 11).First() == 1026);
        Check("only source stays usable", retry.Rank(1, new[]{1026}, tried, 11).Single() == 1026);
        Check("expiry restores route cost", retry.Rank(1, counters, tried, 17).First() == 1026);
        tried.Add(1026);
        Check("same trip never loops back", retry.Rank(1, counters, tried, 20).Single() == 1029);
        tried.Add(1029);
        Check("bounded when exhausted", !retry.Rank(1, counters, tried, 21).Any());
        Console.WriteLine("Passed {0} meal matching checks.", checks);
    }
}
