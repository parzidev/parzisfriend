using System;
using System.Collections.Generic;
using System.IO;
namespace ChefBot
{
    static class DemandForecastTests
    {
        static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }
        static int Main()
        {
            var f = new DemandForecast(); var all = new[] { "rare", "medium", "well" }; var none = new Dictionary<string, int>();
            Check(f.Next(all, none, .3) == null, "nothing is prepared before any order was seen");
            for (int i = 0; i < 12; i++) f.Observe(new[] { "medium", "medium", "medium", "rare" });
            Check(Math.Abs(f.GroupSize - 4) < .01f && Math.Abs(f.Share("medium") - .75f) < .01f, "learns group size and order shares");
            Check(f.Next(all, none, .3) == "medium", "the commonest meal first");
            Check(Math.Abs(f.AtLeast("medium", 1) - (1 - Math.Pow(.25, 4))) < 1e-4 && f.AtLeast("medium", 5) == 0, "chance of use");
            Check(f.Next(all, new Dictionary<string, int> { { "medium", 3 } }, .3) == "rare", "then the next useful one");
            Check(f.Next(all, new Dictionary<string, int> { { "medium", 3 }, { "rare", 1 } }, .33) == null, "stops when more would be wasted");
            for (int i = 0; i < 60; i++) f.Observe(new[] { "well", "well" });
            Check(f.Next(all, none, .3) == "well" && f.Share("medium") < .1f, "follows a changed menu");
            string path = Path.Combine(Path.GetTempPath(), "demand-" + Guid.NewGuid().ToString("N"));
            try
            {
                f.Save(path); var g = DemandForecast.Load(path);
                Check(Math.Abs(g.Share("well") - f.Share("well")) < 1e-5 && Math.Abs(g.GroupSize - f.GroupSize) < 1e-5, "survives a restart");
                File.WriteAllText(path, "demand1\tx\t3"); Check(DemandForecast.Load(path).Guests == 0, "damaged file is ignored");
            }
            finally { File.Delete(path); }
            Console.WriteLine("demand forecast tests passed"); return 0;
        }
    }
}
