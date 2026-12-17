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
        Console.WriteLine("Passed {0} meal matching checks.", checks);
    }
}
