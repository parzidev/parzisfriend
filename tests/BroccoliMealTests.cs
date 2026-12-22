using System;
using System.Linq;
using ChefBot;

internal static class BroccoliMealTests
{
    static void Check(string name, bool value)
    {
        if (!value) throw new Exception(name);
    }
    static void Main()
    {
        const int broccoli = -1520921913;
        const int rare = 1, medium = 2;
        var sideMeal = MealMatch.Required(new[] { rare }, 0, new[] { broccoli });
        Check("required broccoli rejects naked steak", !MealMatch.Same(sideMeal, new[] { rare }));
        Check("broccoli reaches requested steak", MealMatch.Same(sideMeal, new[] { broccoli, rare }));
        Check("broccoli does not mask wrong doneness", !MealMatch.Same(sideMeal, new[] { broccoli, medium }));
        Check("plain steak remains plain", MealMatch.Same(MealMatch.Required(new[] { rare }, 0, null), new[] { rare }));
        Check("side meal cannot serve plain customer", !MealMatch.Same(MealMatch.Required(new[] { rare }, 0, null), new[] { rare, broccoli }));
        Check("pot is not a serving", !MealMatch.Same(sideMeal, new[] { rare, 98665743 }));
        // Day 10: identical rare mains belong to members 0, 1, 2, but only 1 and 2 want broccoli.
        var waiting = new[] {
            (member: 0, side: false, satisfied: false, item: rare),
            (member: 1, side: false, satisfied: false, item: rare),
            (member: 1, side: true, satisfied: false, item: broccoli),
            (member: 2, side: false, satisfied: false, item: rare),
            (member: 2, side: true, satisfied: false, item: broccoli),
            (member: 3, side: true, satisfied: true, item: broccoli) };
        Func<int, System.Collections.Generic.List<int>> sides = member => MealMatch.SeatSides(waiting,
            member, entry => entry.member, entry => entry.side, entry => entry.satisfied, entry => entry.item);
        Check("plain member keeps no side", sides(0).Count == 0);
        Check("first side belongs to member one", sides(1).SequenceEqual(new[] { broccoli }));
        Check("repeated main retains member two side", sides(2).SequenceEqual(new[] { broccoli }));
        Check("satisfied side is not requested again", sides(3).Count == 0);
        Check("same member repeated side remains repeated", MealMatch.SeatSides(waiting.Concat(waiting),
            1, entry => entry.member, entry => entry.side, entry => entry.satisfied, entry => entry.item)
            .SequenceEqual(new[] { broccoli, broccoli }));
        var platedSide = MealMatch.Required(new[] { 793377380, rare }, 0, new[] { broccoli });
        Check("direct plated steak remains incomplete before portion", !MealMatch.Same(platedSide, new[] { 793377380, rare }));
        Check("direct plated steak completes only with serving", MealMatch.Same(platedSide, new[] { 793377380, rare, broccoli }));
        Check("cooked pot cannot complete directly plated steak", !MealMatch.Same(platedSide, new[] { 793377380, rare, 98665743 }));
        Check("raw pot cannot complete directly plated steak", !MealMatch.Same(platedSide, new[] { 793377380, rare, 2141493703 }));
        Check("direct side retains requested doneness", !MealMatch.Same(platedSide, new[] { 793377380, medium, broccoli }));
        Console.WriteLine("Passed 16 broccoli meal checks.");
    }
}
