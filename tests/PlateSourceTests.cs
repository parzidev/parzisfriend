using System;
using ChefBot;
class PlateSourceTests
{
    static int checks;
    static void Check(bool ok) { checks++; if (!ok) throw new Exception("check " + checks); }
    static void Main()
    {
        var p = new PlateSourceOutcomes<int>();
        Check(!p.Available(52, 0, 0)); // Empty nearer rack cannot shadow another source.
        Check(p.Available(206, 2, 0));
        p.Observe(52, 1, false, 10);
        Check(!p.Available(52, 1, 10));
        Check(!p.Available(52, 1, 12.9f));
        Check(p.Available(206, 1, 10)); // Failure is local to the source.
        Check(p.Available(52, 2, 10)); // Returned plate enables immediate reconsideration.
        Check(p.Available(52, 1, 13)); // Unchanged stock is retried, not banned forever.
        p.Observe(52, 1, true, 11);
        Check(p.Available(52, 1, 11));
        Check(!p.Available(52, 0, 13));
        Console.WriteLine("Plate source checks=" + checks);
    }
}
