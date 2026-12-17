using System;
using ChefBot;
class PlatePolicyTests
{
    static int checks;
    static void Check(bool value) { if (!value) throw new Exception("check " + checks); checks++; }
    static void Main()
    {
        Check(PlatePolicy.Urgent(0, false));
        Check(PlatePolicy.Urgent(2, true));
        Check(!PlatePolicy.Urgent(3, true));
        Check(!PlatePolicy.Urgent(2, false));
        Check(PlatePolicy.CanReturn(10, 10, 1, 4, false));
        Check(!PlatePolicy.CanReturn(10, 11, 1, 4, false));
        Check(!PlatePolicy.CanReturn(10, 10, 4, 4, false));
        Check(!PlatePolicy.CanReturn(10, 10, 0, 4, true));
        Check(!PlatePolicy.CanReturn(10, 10, 0, 0, false));
        Check(!PlatePolicy.MayCollect(true, false, true));
        Check(PlatePolicy.MayCollect(true, false, false));
        Check(PlatePolicy.MayCollect(false, true, false));
        Console.WriteLine(checks + " plate policy checks passed");
    }
}
