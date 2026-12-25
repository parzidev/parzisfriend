using System;
using System.Collections.Generic;
using System.IO;
namespace ChefBot
{
    static class MannersPolicyTests
    {
        static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }
        static int Main()
        {
            Check(MannersPolicy.LostTime(1, 0, 0, 0, .8f, 0, .2f, 3) > .19f, "a blocked cook loses the whole time");
            Check(MannersPolicy.LostTime(1, 0, .6f, 0, .8f, 0, .2f, 3) == 0, "a cook walking freely loses nothing");
            Check(MannersPolicy.LostTime(1, 0, 0, 0, -.8f, 0, .2f, 3) == 0, "somebody behind is not in the way");
            Check(MannersPolicy.LostTime(1, 0, 0, 0, 2f, 0, .2f, 3) == 0, "nor somebody far away");
            Check(MannersPolicy.LostTime(0, 0, 0, 0, .5f, 0, .2f, 3) == 0, "standing still on purpose is no loss");
            var m = new MannersPolicy();
            Check(m.TileCost("1,1") == 0, "no tile is bad before evidence");
            for (int i = 0; i < 30; i++) { m.Stood("1,1", .2f, .15f); m.Stood("5,5", .2f, 0); }
            Check(m.TileCost("1,1") > .3f && m.TileCost("5,5") == 0, "learns the tile that costs time");
            for (int i = 0; i < 3000; i++) m.Stood("1,1", .2f, 0);
            Check(m.TileCost("1,1") < .05f, "forgets it once it stops hurting");
            var walk = new Dictionary<string, float> { { "near", 1f }, { "far", 2.5f } };
            Check(m.Choose(walk, 1, 0) == "near", "the near counter while nothing is known");
            for (int i = 0; i < 400; i++) { m.Used("near", true, .5f); m.Used("far", false, .5f); }
            Check(m.Choose(walk, 1, 0) == "far", "a counter the kitchen keeps using is left free without trying it");
            for (int i = 0; i < 12; i++) m.Parked("far", 4f);
            for (int i = 0; i < 12; i++) m.Parked("near", 0f);
            Check(m.Choose(walk, 1, 0) == "near", "measured results outweigh the first guess");
            Check(MannersPolicy.Penalty(2) < MannersPolicy.Penalty(1) && MannersPolicy.Penalty(99) == -1 && MannersPolicy.Penalty(0) == 0, "longer delays cost more, within a limit");
            for (int i = 0; i < 30; i++) m.Waited(10);
            Check(m.WaitSeconds > 9, "learns how long the sink stays busy");
            string path = Path.Combine(Path.GetTempPath(), "manners-" + Guid.NewGuid().ToString("N"));
            try
            {
                m.Save(path); var n = MannersPolicy.Load(path);
                Check(Math.Abs(n.ParkCost("far") - m.ParkCost("far")) < 1e-4 && Math.Abs(n.TileCost("1,1") - m.TileCost("1,1")) < 1e-4 && !n.Dirty, "survives a restart");
                File.WriteAllText(path, "manners1\t4\t0\ntile\t1,1\tx\t2"); Check(MannersPolicy.Load(path).TileCost("1,1") == 0, "damaged file is ignored");
            }
            finally { File.Delete(path); }
            var outcome = new CleaningOutcome { Executed = true, Collected = 1, Freed = 1 }; float clean = outcome.Reward;
            outcome.Hindered = 2; Check(outcome.Reward < clean - .3f, "useful work that blocks a teammate is worth less");
            var memory = new CleaningChoiceMemory(); memory.Observe(1, 1, new CleaningOutcome { Executed = true }, 5);
            Check(memory.Failed(1, 1, 8) && !memory.Failed(1, 1, 30), "a failed cleanup rests before the next try");
            var dirt = new MannersPolicy();
            Check(dirt.DirtCost("0,0") == 0, "dirt nobody walks through costs nothing");
            for (int i = 0; i < 40; i++) { dirt.Tick(1); dirt.Walked("1,3", .4f, .2f); if (i % 10 == 0) dirt.Walked("6,0", .4f, .2f); dirt.Walked("4,4", .4f, 0); }
            Check(dirt.DirtCost("1,3") > 3 * dirt.DirtCost("6,0") && dirt.DirtCost("1,3") > dirt.DirtCost("4,4") && dirt.DirtCost("4,4") > dirt.DirtCost("0,0"), "the spot that slows the team most comes first");
            float before = dirt.DirtCost("1,3"); dirt.Tick(600); Check(dirt.DirtCost("1,3") < before * .05f, "and is forgotten when the work moves elsewhere");
            var spot = new CleaningOutcome { Executed = true, Cleaned = true, Worth = 4 }; var corner = new CleaningOutcome { Executed = true, Cleaned = true };
            Check(spot.Reward > corner.Reward + .5f, "cleaning a busy spot is worth more than an empty corner");
            dirt = new MannersPolicy(); dirt.Walked("1,3", 2, 1); path = Path.Combine(Path.GetTempPath(), "dirt-" + Guid.NewGuid().ToString("N"));
            try { dirt.Save(path); Check(Math.Abs(MannersPolicy.Load(path).DirtCost("1,3") - dirt.DirtCost("1,3")) < 1e-3, "busy tiles survive a restart"); } finally { File.Delete(path); }
            Console.WriteLine("manners policy tests passed"); return 0;
        }
    }
}
