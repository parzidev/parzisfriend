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
            var rounds = new OrderRounds<int>();
            Check(rounds.Fresh(new[] { 1, 2 }).Count == 2 && rounds.Fresh(new[] { 1, 2 }).Count == 0, "one course is counted once");
            Check(rounds.Fresh(new[] { 2 }).Count == 0 && string.Join(",", rounds.Fresh(new[] { 1, 2 })) == "1", "the main course after the soup is counted too");
            Check(rounds.Course(1) == 2 && string.Join(",", rounds.OnFirst) == "2", "tables that still have their second course to come");
            var l = new DemandForecast(); for (int i = 0; i < 20; i++) { l.Started(2); l.Observe(new[] { "bolo", i % 2 == 0 ? "bolo" : "pomo" }); }
            var both = new[] { "bolo", "pomo" }; var ahead = new Dictionary<string, int>();
            Check(l.NextLater(both, ahead, 2, .4) == "bolo" && l.NextLater(both, ahead, 0, .4) == null, "plates are made ahead only for guests who still eat their first course");
            Check(l.NextLater(both, new Dictionary<string, int> { { "bolo", 2 } }, 2, .4) != "bolo", "never more than they can order");
            var q = new DemandForecast(); for (int i = 0; i < 20; i++) q.Started(2); q.Observe(new[] { "bolo", "bolo", "bolo", "bolo", "bolo" });
            Check(q.NextLater(both, ahead, 2, .4) == null, "where few order again nothing is plated ahead");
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
            var g3 = new DemandForecast(); for (int i = 0; i < 20; i++) g3.Observe(new[] { i % 6 == 0 ? "2:0::" : "1:0::" }, new[] { 1, 2 });
            double other = g3.Chance(2, 3); g3.Observe(new[] { "1:0::" }, new[] { 1, 2, 3 });
            Check(g3.Chance(3, 3) > .2 && g3.Chance(3, 3) > g3.Chance(2, 3) && other > 0, "a dish new on the menu is expected like any other");
            for (int i = 0; i < 20; i++) g3.Observe(new[] { "1:0::" }, new[] { 1, 2, 3 });
            Check(g3.Chance(3, 3) < .1, "and becomes rare only when guests pass it over");
            string path = Path.Combine(Path.GetTempPath(), "demand-" + Guid.NewGuid().ToString("N"));
            try
            {
                l.Save(path); Check(Math.Abs(DemandForecast.Load(path).Again - l.Again) < 1e-5, "what follows survives a restart");
                f.Save(path); var g = DemandForecast.Load(path);
                Check(Math.Abs(g.Share("well") - f.Share("well")) < 1e-5 && Math.Abs(g.GroupSize - f.GroupSize) < 1e-5, "survives a restart");
                g3.Save(path); Check(Math.Abs(DemandForecast.Load(path).Chance(3, 3) - g3.Chance(3, 3)) < 1e-5, "so does what is new on the menu");
                File.WriteAllText(path, "demand1\tx\t3"); Check(DemandForecast.Load(path).Guests == 0, "damaged file is ignored");
            }
            finally { File.Delete(path); }
            Console.WriteLine("demand forecast tests passed"); return 0;
        }
    }
}
