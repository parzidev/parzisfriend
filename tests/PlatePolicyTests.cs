using System;
using ChefBot;
class PlatePolicyTests
{
    static int checks;
    static void Check(bool value) { if (!value) throw new Exception("check " + checks); checks++; }
    static void Main()
    {
        Check(!PlatePolicy.ShouldStepAsideWithDish(float.PositiveInfinity));
        Check(!PlatePolicy.ShouldStepAsideWithDish(9f));
        Check(!PlatePolicy.ShouldStepAsideWithDish(1.44f));
        Check(PlatePolicy.ShouldStepAsideWithDish(1f));
        Check(PlatePolicy.ShouldStepAsideWithDish(0f));
        Check(!PlatePolicy.StartDishwasher(1,4,6,2));
        Check(!PlatePolicy.StartDishwasher(1,4,1,1));
        Check(!PlatePolicy.StartDishwasher(3,4,3,0));
        Check(PlatePolicy.StartDishwasher(4,4,6,0));
        Check(PlatePolicy.StartDishwasher(1,4,0,1));
        Check(PlatePolicy.StartDishwasher(1,4,1,2));
        Check(!PlatePolicy.StartDishwasher(0,4,0,1));
        Check(!PlatePolicy.StartDishwasher(1,0,0,1));
        Check(!PlatePolicy.StartDishwasher(1,4,6,2,true)); // Fill from available dishes.
        Check(!PlatePolicy.StartDishwasher(3,4,3,0,true));
        Check(PlatePolicy.StartDishwasher(1,4,6,2,false)); // No useful collection remains.
        Check(PlatePolicy.StartDishwasher(3,4,3,0,false));
        Check(PlatePolicy.StartDishwasher(4,4,6,0,true)); // Full overrides collection.
        Check(PlatePolicy.StartDishwasher(1,4,0,1,true)); // Shortage overrides collection.
        Check(PlatePolicy.StartDishwasher(1,4,1,2,true));
        Check(!PlatePolicy.StartDishwasher(0,4,0,1,false));
        Check(!PlatePolicy.StartDishwasher(1,0,0,1,false));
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
        var batches = new WasherBatchPolicy();
        batches.Observe(1, 1, 4, 8, 0, true, true, false, 0, 0, .99);
        Check(!batches.Allowed(1, 1)); // Never run a spare-rich singleton.
        batches.Observe(2, 2, 4, 3, 0, true, true, false, 0, 0, .99);
        Check(batches.Allowed(2, 2)); // Exploration can test a partial batch.
        batches.Observe(2, 2, 4, 3, 0, true, true, false, 10, 0, 0);
        Check(batches.Allowed(2, 2)); // Same pending load does not resample.
        Check(batches.Net.Updates == 0);
        batches.Started(2, 2, 4);
        batches.Observe(2, 2, 4, 3, 0, true, false, false, 12, 0, 0);
        Check(batches.Net.Updates == 0); // Activation is not clean output.
        batches.Observe(2, 2, 4, 3, 0, false, true, true, 20, 0, 0);
        Check(batches.Net.Updates == 1);
        batches.Observe(2, 2, 4, 3, 0, false, true, true, 21, 0, 0);
        Check(batches.Net.Updates == 1);
        Check(WasherBatchPolicy.State(3, 6, 6, 3)[0] == WasherBatchPolicy.State(2, 4, 4, 2)[0]);
        Check(WasherBatchPolicy.Reward(4, 4, false, 20) > WasherBatchPolicy.Reward(1, 4, false, 20));
        Check(WasherBatchPolicy.Reward(4, 4, false, 20) > WasherBatchPolicy.Reward(4, 4, true, 20));
        var skipped = new WasherBatchPolicy();
        skipped.Observe(10, 2, 4, 3, 0, true, true, false, 0, 0, .99);
        Check(skipped.Allowed(10, 2));
        skipped.Observe(10, 3, 4, 3, 0, true, true, false, 1, 0, 0);
        Check(!skipped.Allowed(10, 3));
        Check(!skipped.ShouldStart(10, 3, 4, 3, 0, false, 1));
        skipped.Observe(10, 4, 4, 3, 0, true, true, false, 2, 0, 0);
        skipped.Started(10, 4, 4);
        skipped.Observe(10, 4, 4, 3, 0, false, true, true, 20, 0, 0);
        Check(skipped.Net.Updates == 1); // Only wait-at-three was executed; start-at-two was skipped.
        var singleton = new WasherBatchPolicy();
        singleton.Observe(11, 1, 4, 8, 0, true, true, false, 0, 0, .99);
        singleton.Started(11, 4, 4);
        singleton.Observe(11, 4, 4, 8, 0, false, true, true, 20, 0, 0);
        Check(singleton.Net.Updates == 0); // Forced singleton hold supplies no sampled trace.
        var state = WasherBatchPolicy.State(2, 4, 3, 0);
        for (int i = 0; i < 100; i++)
        {
            batches.Net.LearnChoice(0, state, 0, 1);
            batches.Net.LearnChoice(0, state, 1, -1);
        }
        batches.Observe(4, 2, 4, 3, 0, true, true, false, 0, .999, 0);
        Check(!batches.Allowed(4, 2));
        for (int i = 0; i < 100; i++)
        {
            batches.Net.LearnChoice(0, state, 0, -1);
            batches.Net.LearnChoice(0, state, 1, 1);
        }
        batches.Observe(5, 2, 4, 3, 0, true, true, false, 0, .999, 0);
        Check(batches.Allowed(5, 2));
        Check(batches.ShouldStart(5, 2, 4, 3, 0, false, 1));
        Check(!batches.ShouldStart(5, 2, 4, 3, 0, true, 1)); // Fill from a reachable plate first.
        Check(!batches.ShouldStart(4, 2, 4, 3, 0, false, 1));
        Check(batches.ShouldStart(4, 2, 4, 3, 0, false, 7)); // Bounded wait.
        Check(batches.ShouldStart(4, 2, 4, 0, 1, true, 1));
        Check(batches.ShouldStart(4, 4, 4, 5, 0, true, 1));
        Check(!batches.ShouldStart(4, 0, 4, 0, 1, false, 1));
        Check(!singleton.ShouldStart(12, 1, 4, 8, 0, false, 0));
        Check(singleton.ShouldStart(12, 1, 4, 0, 1, false, 0));
        var forced = new WasherBatchPolicy();
        forced.Observe(9, 2, 4, 3, 0, true, true, false, 0, 0, 0);
        forced.Started(9, 2, 4);
        forced.Observe(9, 2, 4, 3, 0, false, true, true, 5, 0, 0);
        Check(forced.Net.Updates == 0); // A wait that never happened earns no reward.
        int trained = batches.Net.Updates;
        batches.Observe(3, 2, 4, 3, 0, true, true, false, 0, 0, 0);
        batches.Reset();
        Check(!batches.Allowed(3, 2) && batches.Net.Updates == trained);
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".bin");
        try
        {
            batches.Net.Save(path);
            var reload = new WasherBatchPolicy();
            Check(reload.Net.Load(path) && reload.Net.Updates == batches.Net.Updates);
        }
        finally { if (System.IO.File.Exists(path)) System.IO.File.Delete(path); }
        Console.WriteLine(checks + " plate policy checks passed");
    }
}
