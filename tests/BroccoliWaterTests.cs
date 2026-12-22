using System;
using ChefBot;

internal static class BroccoliWaterTests
{
    static void Check(string name, bool condition)
    {
        if (!condition) throw new Exception(name);
    }
    static void Main()
    {
        int pot = BroccoliPolicy.Pot, raw = BroccoliPolicy.Raw, water = BroccoliPolicy.Water;
        int group = BroccoliPolicy.RawPot, serving = BroccoliPolicy.Serving;
        Check("resume raw pot left in sink", BroccoliPolicy.Resumable(group, new[] { raw, pot }));
        Check("missing water cannot cook", !BroccoliPolicy.Complete(group, new[] { raw, pot }));
        Check("water alone is incomplete", !BroccoliPolicy.Complete(group, new[] { water, pot }));
        Check("filled raw pot can cook", BroccoliPolicy.Complete(group, new[] { raw, pot, water }));
        Check("foreign ingredient rejected", !BroccoliPolicy.Resumable(group, new[] { raw, pot, 123 }));
        Check("duplicate rejected", !BroccoliPolicy.Complete(group, new[] { pot, raw, raw }));
        Check("cooked pot not assembled again", !BroccoliPolicy.Resumable(BroccoliPolicy.CookedPot, new[] { pot, raw, water }));
        Check("empty hand receives serving", BroccoliPolicy.PortionMatches(new int[0], new[] { serving }));
        Check("steak plate receives serving", BroccoliPolicy.PortionMatches(new[] { 10, 20 }, new[] { serving, 20, 10 }));
        Check("whole pot is not serving", !BroccoliPolicy.PortionMatches(new int[0], new[] { BroccoliPolicy.CookedPot }));
        Check("lost steak rejected", !BroccoliPolicy.PortionMatches(new[] { 10, 20 }, new[] { 10, serving }));
        Check("double side rejected", !BroccoliPolicy.PortionMatches(new[] { 10, serving }, new[] { 10, serving, serving }));
        Console.WriteLine("Passed 12 broccoli water and portion checks.");
    }
}
