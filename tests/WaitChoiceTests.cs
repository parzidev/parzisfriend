using System;
using System.Linq;
namespace ChefBot
{
    static class WaitChoiceTests
    {
        static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }
        static int Main()
        {
            var ways = new[] { "work", "wait" }; var m = new MethodMemory();
            Func<float, float, float, int> pick = (w, h, p) => { string c = WaitChoice.Context(w, h, p, false); return m.Choose(c, ways, m.OnSameLevel(c, ways, WaitChoice.Prior(w, h, p)), p < .5f ? 0 : .5); };
            Check(pick(16, 10, .9f) == 0, "pasta fits into the soup's cooking time");
            Check(pick(4, 25, .9f) == 1, "long work does not fit a short wait");
            Check(pick(16, 20, .2f) == 1 && pick(16, 20, .9f) == 0, "an urgent table is not made late");
            Check(WaitChoice.Context(16, 10, .9f, false) != WaitChoice.Context(16, 10, .2f, false), "urgent tables are learned apart");
            string calm = WaitChoice.Context(16, 10, .9f, false);
            for (int i = 0; i < 8; i++) { m.Observe(calm, "work", 40 + i % 2, true); m.Observe(calm, "wait", 20 + i % 2, true); }
            Check(pick(16, 10, .9f) == 1, "stops doing it when guests waited longer because of it");
            for (int i = 0; i < 40; i++) { m.Observe(calm, "work", 12 + i % 2, true); if (i % 4 == 0) m.Observe(calm, "wait", 20, true); }
            Check(pick(16, 10, .9f) == 0, "and starts again when it helps");
            Check(WaitChoice.Due(9, 2.5f) && WaitChoice.Due(9, 0), "a pot that gets ready ends the wait");
            Check(!WaitChoice.Due(9, 5) && !WaitChoice.Due(0, 0), "a pot still cooking, or done before the wait began, does not");
            Console.WriteLine("wait choice tests passed"); return 0;
        }
    }
}
