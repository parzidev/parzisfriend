using System;
using static ChefBot.TacoPrep;

internal static class TacoPrepTests
{
    static int checks;

    static void Check(string name, bool condition)
    {
        if (!condition) throw new Exception(name);
        checks++;
    }

    static void Main()
    {
        const int rawMince = -2047874552, rawCheese = -755280170, choppedLettuce = -1397390776;
        int[] plain = { EmptyTray, Tortilla, Meat };
        int[] cheese = { Cheese, Meat, Tortilla, EmptyTray, 0 };

        Check("unused tray", !IsComplete(EmptyTray, Array.Empty<int>()));
        Check("empty group", !IsComplete(Tray, Array.Empty<int>()));
        Check("missing tortilla", !IsComplete(Tray, new[] { EmptyTray, Meat }));
        Check("missing tray", !IsComplete(Tray, new[] { Tortilla, Meat }));
        Check("tortillas only", !IsComplete(Tray, new[] { EmptyTray, Tortilla }));
        Check("raw mince", !IsComplete(Tray, new[] { EmptyTray, Tortilla, rawMince, Cheese }));
        Check("individual serving", !IsComplete(Individual, plain));
        Check("unrelated item", !IsComplete(-1196800934, plain));
        Check("plain complete", IsComplete(Tray, plain));
        Check("cheese complete", IsComplete(Tray, cheese));
        Check("plain stock", MatchesVariant(Tray, plain, false));
        Check("plain is not cheese", !MatchesVariant(Tray, plain, true));
        Check("cheese stock in any order", MatchesVariant(Tray, cheese, true));
        Check("cheese is not plain", !MatchesVariant(Tray, cheese, false));
        Check("raw cheese", !MatchesVariant(Tray, new[] { EmptyTray, Tortilla, Meat, rawCheese }, true));
        Check("other toppings", !MatchesVariant(Tray, new[] { EmptyTray, Tortilla, Meat, choppedLettuce }, false));
        Check("plain order", !WantsCheese(new[] { Tortilla, Meat }, 0));
        Check("cheese in order components", WantsCheese(new[] { Tortilla, Meat, Cheese }, 0));
        Check("raw cheese requested", WantsCheese(new[] { rawCheese }, 0));
        Check("grated cheese extra", WantsCheese(Array.Empty<int>(), Cheese));
        Check("raw cheese extra", WantsCheese(Array.Empty<int>(), rawCheese));
        Check("different extra", !WantsCheese(Array.Empty<int>(), choppedLettuce));
        Check("one group gets table service", !PreferBuffet(1, true));
        Check("matching groups share a buffet", PreferBuffet(2, true));
        Check("full buffet leaves table service available", !PreferBuffet(3, false));
        Console.WriteLine("Passed {0} taco checks.", checks);
    }
}
