using System;
using ChefBot;

static class WastePolicyTests
{
    static int count;
    static void Check(bool ok, int item)
    {
        if (!ok) throw new Exception("Waste route " + item);
        count++;
    }
    static void Main()
    {
        foreach (int id in new[] { 793377380, 1517992271, 1882569246, -1293050650, -1052104504, -1140210773, -884392267, 0, 1234 })
            Check(!WastePolicy.CanDiscard(id, false, true) && !WastePolicy.CanDiscard(id, true, true), id);
        foreach (int id in new[] { -1660145659, 895813906 })
            Check(!WastePolicy.CanDiscard(id, false, true) && WastePolicy.CanDiscard(id, true, true), id);
        foreach (int id in new[] { 348289471, -1527669626 })
            Check(WastePolicy.Remains(id) && !WastePolicy.Scrap(id) && WastePolicy.CanDiscard(id, false, true), id);
        foreach (int id in new[] { 1075166571, -1724190260, -777417645, -1931641307, -1960690485 })
            Check(WastePolicy.CanDiscard(id, false, true) && !WastePolicy.CanDiscard(id, true, true)
                && !WastePolicy.CanDiscard(id, false, false), id);
        Console.WriteLine(count + " waste checks passed");
    }
}
