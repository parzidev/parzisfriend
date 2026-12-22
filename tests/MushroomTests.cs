using System;
using ChefBot;

internal static class MushroomTests
{
    static void Check(string name, bool condition)
    {
        if (!condition) throw new Exception(name);
    }
    static void Main()
    {
        int pot = MushroomPolicy.Pot, onion = MushroomPolicy.Raw, water = MushroomPolicy.Water;
        Check("resume onion pot", MushroomPolicy.Resumable(MushroomPolicy.RawBroth, new[] { pot, onion }));
        Check("missing water cannot cook", !MushroomPolicy.Complete(MushroomPolicy.RawBroth, new[] { pot, onion }));
        Check("complete broth", MushroomPolicy.Complete(MushroomPolicy.RawBroth, new[] { water, onion, pot }));
        Check("broccoli pot cannot be reused", !MushroomPolicy.Resumable(BroccoliPolicy.RawPot, new[] { pot, BroccoliPolicy.Raw, water }));
        Check("foreign ingredient rejected", !MushroomPolicy.Complete(MushroomPolicy.RawBroth, new[] { pot, onion, 123 }));
        Check("duplicate rejected", !MushroomPolicy.Complete(MushroomPolicy.RawBroth, new[] { pot, onion, onion }));
        Check("cooked broth not assembled again", !MushroomPolicy.Resumable(MushroomPolicy.CookedBroth, new[] { pot, onion, water }));
        Check("portion into empty hand", MushroomPolicy.PortionMatches(new int[0], new[] { MushroomPolicy.Serving }));
        var plate = new[] { 793377380, 123, BroccoliPolicy.Serving };
        Check("retain steak and broccoli", MushroomPolicy.PortionMatches(plate, new[] { MushroomPolicy.Serving, 123, BroccoliPolicy.Serving, 793377380 }));
        Check("lost side rejected", !MushroomPolicy.PortionMatches(plate, new[] { MushroomPolicy.Serving, 123, 793377380 }));
        Check("whole pot rejected", !MushroomPolicy.PortionMatches(new int[0], new[] { MushroomPolicy.CookedPot }));
        Check("duplicate sauce rejected", !MushroomPolicy.PortionMatches(new[] { MushroomPolicy.Serving }, new[] { MushroomPolicy.Serving, MushroomPolicy.Serving }));
        Console.WriteLine("Passed 12 mushroom broth and portion checks.");
    }
}
