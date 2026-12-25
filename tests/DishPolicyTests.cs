using System;
using System.IO;
namespace ChefBot
{
    static class DishPolicyTests
    {
        static void Check(bool ok, string why) { if (!ok) throw new Exception(why); }
        static void Main()
        {
            var p = new DishPolicy();
            var legal = new[] { "work", "defer" };
            for (int i = 0; i < 70; i++)
            {
                p.Reset(); p.Begin(1, "busy", "work", 0); p.Observe(1, -1, 10);
                p.Reset(); p.Begin(1, "busy", "defer", 0); p.Begin(1, "next", "collect", 5); p.Observe(1, 1, 10);
            }
            Check(p.Choose("busy", legal, 1, 0) == "defer", "delayed seats outcome credits earlier defer");
            for (int i = 0; i < 150; i++)
            {
                p.Reset(); p.Begin(1, "busy", "defer", 0); p.Observe(1, -1, 20);
                p.Reset(); p.Begin(1, "busy", "work", 0); p.Observe(1, 1, 10);
            }
            Check(p.Choose("busy", legal, 1, 0) == "work", "same state learns different action from outcomes");
            Check(p.Choose("busy", new[] { "work" }, 0, .9) == "work", "legal mask prevents unavailable shuffle");
            p.Reset(); p.Begin(1, "expired", "work", 0); p.Observe(1, 1, 181);
            Check(p.Choose("expired", legal, 1, 0) == "work", "expired trace gets no delayed reward");
            var legacyState = "finish:2:1:1:1:0";
            var capacityPolicy = new DishPolicy();
            for (int i = 0; i < 70; i++)
            {
                capacityPolicy.Reset(); capacityPolicy.Begin(1, legacyState, "work", 0); capacityPolicy.Observe(1, -1, 10);
                capacityPolicy.Reset(); capacityPolicy.Begin(1, legacyState, "defer", 0); capacityPolicy.Observe(1, 1, 10);
            }
            Check(capacityPolicy.Choose(legacyState + ":capacity1", legal, 1, 0) == "defer", "new capacity context inherits old learning");
            for (int i = 0; i < 150; i++)
            {
                capacityPolicy.Reset(); capacityPolicy.Begin(1, legacyState + ":capacity0", "work", 0); capacityPolicy.Observe(1, 1, 10);
                capacityPolicy.Reset(); capacityPolicy.Begin(1, legacyState + ":capacity0", "defer", 0); capacityPolicy.Observe(1, -1, 20);
            }
            Check(capacityPolicy.Choose(legacyState + ":capacity0", legal, 1, 0) == "work"
                && capacityPolicy.Choose(legacyState + ":capacity1", legal, 1, 0) == "defer", "full and spare capacity learn separate decisions");
            Check(capacityPolicy.Choose(legacyState, legal, 1, 0) == "defer", "capacity learning preserves old state values");
            Check(capacityPolicy.Choose(legacyState + ":capacity1", new[] { "work" }, 0, .99) == "work", "unavailable defer remains masked despite learned preference");
            Check(DishPolicy.FinishActions(true).Length == 2, "actionable table allows learned wash or collect decision");
            Check(DishPolicy.FinishActions(false).Length == 1, "no actionable collection masks idle defer");
            var continuationPolicy = new DishPolicy();
            const string finish = "finish:2:1:1:1:0:capacity2";
            for (int i = 0; i < 80; i++)
            {
                continuationPolicy.Reset();
                continuationPolicy.Begin(1, finish, "defer", 0);
                continuationPolicy.Begin(1, "collect", "table", 2);
                continuationPolicy.Observe(1, 1, 4); // Actual freed table, not a deposit reward.
                continuationPolicy.Reset();
                continuationPolicy.Begin(1, finish, "work", 0);
                continuationPolicy.Observe(1, -.4f, 20);
            }
            Check(continuationPolicy.Choose(finish, DishPolicy.FinishActions(true), 1, 0) == "defer", "table freeing teaches defer");
            int updates = continuationPolicy.Updates;
            for (int i = 0; i < 100; i++) continuationPolicy.Choose(finish, DishPolicy.FinishActions(true), 1, 0);
            Check(continuationPolicy.Updates == updates, "policy evaluation alone never manufactures outcome updates");
            for (int i = 0; i < 150; i++)
            {
                continuationPolicy.Reset(); continuationPolicy.Begin(1, finish, "work", 0); continuationPolicy.Observe(1, .8f, 8);
                continuationPolicy.Reset(); continuationPolicy.Begin(1, finish, "defer", 0); continuationPolicy.Observe(1, -.5f, 20);
            }
            Check(continuationPolicy.Choose(finish, DishPolicy.FinishActions(true), 1, 0) == "work", "plate recovery outcomes reverse defer preference");
            var batchPolicy = new DishPolicy();
            var options = new[] { "sink", "machine" };
            var estimates = new System.Collections.Generic.Dictionary<string, float>();
            estimates["sink"] = DishPolicy.StationPrior(false, 0, 1, 3, 4, 1, 1, 1, 5);
            estimates["machine"] = DishPolicy.StationPrior(true, 0, 4, 3, 4, 1, 1, 1, 10);
            Check(batchPolicy.Choose("batch", options, estimates, 1, 0) == "machine", "four reachable plates make batch useful initially");
            Check(DishPolicy.StationPrior(true, 0, 4, 3, 12, 1, 4.5f, 9.5f, 10) >
                DishPolicy.StationPrior(false, 0, 1, 3, 12, 1, 3.5f, 7.5f, 5), "actual map compares repeated collection for sink and machine equally");
            Check(DishPolicy.StationPrior(true, 0, 4, 3, 11, 4, 6.4f, 9.9f, 18) >
                DishPolicy.StationPrior(false, 0, 1, 3, 11, 4, 5.5f, 9.9f, 3.5f), "an unattended machine beats standing at a fast sink with ample stock");
            Check(DishPolicy.StationPrior(true, 0, 4, 3, 0, 4, 6.4f, 9.9f, 18) <
                DishPolicy.StationPrior(false, 0, 1, 3, 0, 4, 5.5f, 9.9f, 3.5f), "the fast sink still wins while plates have run out");
            Check(DishPolicy.StationPrior(true, 3, 4, 0, 4, 1, 1, 1, 10) >
                DishPolicy.StationPrior(true, 0, 4, 0, 4, 1, 1, 1, 10), "existing load improves batch cost");
            Check(DishPolicy.StationPrior(true, 0, 4, 3, 0, 1, 1, 1, 10) <
                DishPolicy.StationPrior(false, 0, 1, 3, 0, 1, 1, 1, 5), "urgent clean stock favors earlier sink recovery");
            Check(DishPolicy.StationPrior(true, 0, 4, 0, 4, 1, 1, 1, 10) < estimates["sink"], "unavailable dirty supply gives no imaginary batch benefit");
            Check(DishPolicy.StationPrior(true, 0, 4, 3, 4, 1, 30, 1, 10) < estimates["sink"], "long machine travel can favor sink");
            // Measured in a real restaurant: one dirty plate, eleven clean ones, guests still eating.
            Func<int, int, int, float> single = (clean, wanted, eating) => DishPolicy.StationPrior(true, 0, 4, 0, clean, wanted, 2.6f, 6, 10, eating)
                - DishPolicy.StationPrior(false, 0, 1, 0, clean, wanted, 1.1f, 7, 2.7f, eating);
            Check(single(11, 3, 3) > 0, "the first plate goes into the machine when more are on the way");
            Check(single(11, 0, 0) < 0, "the very last plate is quicker in the sink");
            Check(single(2, 3, 3) < 0, "the sink still saves the day when plates run short");
            foreach (bool machineNear in new[] { true, false })
            {
                var learner = new DishPolicy(); var start = new System.Collections.Generic.Dictionary<string, float> { { "sink", .3f }, { "machine", .3f } };
                learner.Choose("w", options, start, 1, 0);
                for (int i = 0; i < 200; i++)
                {
                    double t = i * 200; learner.Reset(); learner.Begin(1, "w", "sink", t); learner.Withdraw(1, "w", "sink"); learner.Observe(1, .8f, t + 6); learner.Complete("w", "sink", DishPolicy.WashReward(6));
                    t += 100; learner.Reset(); learner.Begin(1, "w", "machine", t); learner.Withdraw(1, "w", "machine"); learner.Begin(1, "x", "a", t + 10); learner.Begin(1, "x", "b", t + 25);
                    learner.Observe(1, .8f, t + 50); learner.Complete("w", "machine", DishPolicy.WashReward(machineNear ? 3 : 10));
                }
                Check(learner.Choose("w", options, 1, 0) == (machineNear ? "machine" : "sink"), "the worker's own time decides, not how soon one plate is dry: " + machineNear);
            }
            for (int i = 0; i < 100; i++)
            {
                batchPolicy.Complete("batch", "machine", -.5f);
                batchPolicy.Complete("batch", "sink", .8f);
            }
            Check(batchPolicy.Choose("batch", options, estimates, 1, 0) == "sink", "real outcomes override batch estimates");
            Check(batchPolicy.Choose("new-batch", options, estimates, 1, 0) == "machine", "single-sink history does not dominate unseen batch context");
            Check(batchPolicy.Choose("batch", new[] { "machine" }, estimates, 1, 0) == "machine", "batch selection preserves legal mask");
            var stations = new[] { "processor:dishwasher", "processor:soaker", "processor:manual" };
            var stationPolicy = new DishPolicy();
            string deposit = "deposit:2:0:0:1:1:capacity3";
            foreach (string preferred in new[] { stations[0], stations[1], stations[2] })
            {
                for (int i = 0; i < 100; i++)
                    foreach (string station in stations)
                    {
                        stationPolicy.Reset();
                        stationPolicy.Begin(2, deposit, station, 0);
                        stationPolicy.Observe(2, station == preferred ? .8f : -.5f, 15);
                    }
                Check(stationPolicy.Choose(deposit, stations, 1, 0) == preferred, "wash station preference adapts to observed recovery and failure");
            }
            Check(stationPolicy.Choose(deposit, new[] { stations[0] }, 1, .9) == stations[0], "unavailable learned wash station is masked");
            string stationPath = Path.GetTempFileName();
            try
            {
                stationPolicy.Save(stationPath);
                var loadedStations = new DishPolicy(); loadedStations.Load(stationPath);
                Check(loadedStations.Choose(deposit, stations, 1, 0) == stations[2], "wash station preference persists");
            }
            finally { File.Delete(stationPath); }
            // Floor work is legal only during a real cycle, with an accessible target and no dish task.
            Check(DishPolicy.CycleActions(false, false, true).Length == 0, "idle machine cannot trigger floor work");
            Check(DishPolicy.CycleActions(true, true, true).Length == 0, "dish work masks floor actions");
            Check(DishPolicy.CycleActions(true, false, false).Length == 0, "no mess returns immediately");
            var floorActions = DishPolicy.CycleActions(true, false, true);
            Check(DishPolicy.CycleActions(true, false, true, 0).Length == 2, "cycle allows one brief recheck");
            Check(DishPolicy.CycleActions(true, false, true, 1).Length == 1 && DishPolicy.CycleActions(true, false, true, 1)[0] == "floor", "cycle wait is bounded before floor retry");
            Check(DishPolicy.CycleActions(true, true, true, 1).Length == 0, "dish work still masks bounded cycle actions");
            var floorPolicy = new DishPolicy();
            const string floorState = "cycle-floor:mop:clear";
            Check(floorPolicy.Choose(floorState, floorActions, 1, .99) == "floor", "untrained policy prefers useful cleaning");
            float cleanedReward = DishPolicy.FloorReward(true, false, false, false, true, 5);
            float waitReward = DishPolicy.FloorReward(false, false, true, true, true, .6);
            float failedReward = DishPolicy.FloorReward(false, false, false, true, true, 5);
            Check(cleanedReward > waitReward && waitReward > failedReward, "real removal beats idle waiting and failed cleaning");
            Check(DishPolicy.FloorReward(false, true, false, true, true, 1) > failedReward, "urgent interruption is not a cleaning failure");
            Check(DishPolicy.FloorReward(true, false, false, false, false, 5) < cleanedReward, "stranded mop reduces reward");
            for (int i = 0; i < 80; i++)
            {
                floorPolicy.Complete(floorState, "floor", failedReward);
                floorPolicy.Complete(floorState, "wait", waitReward);
            }
            Check(floorPolicy.Choose(floorState, floorActions, 1, 0) == "wait", "observed cleaning failure can teach waiting");
            for (int i = 0; i < 120; i++)
            {
                floorPolicy.Complete(floorState, "floor", cleanedReward);
                floorPolicy.Complete(floorState, "wait", waitReward);
            }
            Check(floorPolicy.Choose(floorState, floorActions, 1, 0) == "floor", "actual cleaning outcomes reverse learned waiting");
            Check(floorPolicy.Choose(floorState, new string[0], 1, 0) == null, "learned preference cannot bypass legal mask");
            var isolated = new DishPolicy();
            isolated.Begin(1, "plates", "work", 0);
            isolated.Complete(floorState, "floor", cleanedReward);
            Check(isolated.Updates == 1, "floor outcome updates only its decision, not plate traces");
            isolated.Observe(1, 1, 10);
            Check(isolated.Updates == 2, "plate trace survives floor outcome independently");
            string sharedPath = Path.GetTempFileName();
            try
            {
                floorPolicy.Begin(1, deposit, stations[0], 0);
                floorPolicy.Observe(1, 1, 5); // Server's dish experience.
                floorPolicy.Save(sharedPath);
                var newDishwasher = new DishPolicy(); newDishwasher.Load(sharedPath);
                Check(newDishwasher.Choose(deposit, stations, 1, .99) == stations[0], "new dishwasher inherits server station experience");
                Check(newDishwasher.Choose(floorState, floorActions, 1, 0) == "floor", "same file retains learned cycle cleaning");
                newDishwasher.Reset();
                Check(newDishwasher.Choose(deposit, stations, 1, .99) == stations[0], "day change preserves inherited dish values");
            }
            finally { File.Delete(sharedPath); }
            var path = Path.GetTempFileName();
            try { p.Save(path); var q = new DishPolicy(); q.Load(path); Check(q.Choose("busy", legal, 1, 0) == "work", "save reload preserves choice"); }
            finally { File.Delete(path); }
            string folder = Path.Combine(Path.GetTempPath(), "dish-tests-" + Guid.NewGuid().ToString("N"));
            try
            {
                string nested = Path.Combine(folder, "nested", "model.bin");
                p.Save(nested);
                Check(File.Exists(nested), "save creates missing directory");
                p.Save(nested);
                File.WriteAllBytes(nested, new byte[] { 1, 0 });
                p.Load(nested);
                Check(p.Choose("busy", legal, 1, 0) == "work", "corrupt load preserves learned values");
                p.Save("\0invalid");
            }
            finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            p.Reset(); Check(p.Choose("busy", legal, 1, 0) == "work", "day reset retains learning");
            Console.WriteLine("PASS: dish policy checks");
        }
    }
}
