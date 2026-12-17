using System;
using System.Linq;
using ChefBot;
using static ChefBot.FrozenRecipe;
class FrozenRecipeTests
{
    static int checks;
    static void Check(bool ok) { if (!ok) throw new Exception("check " + checks); checks++; }
    static void Main()
    {
        Check(TryParts(Serving, new[] { Vanilla, Vanilla }, 0, out var p) && p.SequenceEqual(new[] { Vanilla, Vanilla }));
        Check(TryParts(Serving, new[] { Chocolate, Vanilla, Chocolate }, 0, out p) && p.SequenceEqual(new[] { Chocolate, Vanilla, Chocolate }));
        Check(!TryParts(Serving, new[] { Vanilla }, 0, out p));
        Check(!TryParts(Serving, new[] { Vanilla, Vanilla, Vanilla, Vanilla }, 0, out p));
        Check(!TryParts(Serving, new[] { Vanilla, Chocolate }, -2056677123, out p));
        Check(!TryParts(Serving, null, 0, out p));
        Check(TryParts(Affogato, null, 0, out p) && p.SequenceEqual(new[] { Coffee, Vanilla }));
        Check(!TryParts(Affogato, new[] { Coffee, Chocolate }, 0, out p));
        Check(TryParts(Sundae, new[] { Vanilla, Vanilla, -2056677123 }, 0, out p) && p.SequenceEqual(new[] { Glass, Vanilla, Vanilla, -2056677123 }));
        Check(!TryParts(Sundae, new[] { Vanilla, Vanilla, -2056677123, -2100850612 }, 0, out p));
        Check(TryParts(Giant, new[] { Vanilla, Chocolate, Strawberry, Vanilla, Chocolate, Strawberry }, 0, out p));
        Check(!TryParts(Giant, new[] { Vanilla, Vanilla, 42 }, 0, out p));
        Check(Same(new[] { Vanilla, Chocolate, Vanilla }, new[] { Vanilla, Vanilla, Chocolate }));
        Check(!Same(new[] { Vanilla, Vanilla }, new[] { Vanilla, Chocolate }));
        Check(!Same(new[] { Vanilla, Vanilla }, new[] { Vanilla }));
        Console.WriteLine(checks + " frozen recipe checks passed");
    }
}
