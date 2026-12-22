using System;
namespace ChefBot
{
    static class CleaningOutcomeTests
    {
        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
        static void Main()
        {
            var freed = new CleaningOutcome { Executed = true, Freed = 1 };
            freed.Tick(5, 2, 2);
            var mop = new CleaningOutcome { Executed = true, Cleaned = true };
            mop.Tick(5, 2, 2);
            Check(freed.Reward > mop.Reward, "freed table outweighs optional mopping under equal pressure");
            var slow = new CleaningOutcome { Executed = true, Washed = 1 };
            slow.Tick(44.9, 2, 2);
            Check(slow.Reward > 0, "confirmed wash remains useful despite delay");
            var partial = new CleaningOutcome { Executed = true, Collected = 1 };
            partial.Tick(1, 0, 1);
            Check(partial.Reward > 0, "actual partial stack decrease earns collection progress");
            var quick = new CleaningOutcome { Executed = true, Washed = 1 };
            quick.Tick(3, 0, 0);
            Check(quick.Reward > slow.Reward, "quick washing earns more than slow pressured washing");
            var failed = new CleaningOutcome { Executed = true };
            failed.Tick(3, 0, 0);
            Check(failed.Reward < 0, "attempt alone earns no progress");
            var idleFloor = new CleaningOutcome { Cleaned = true };
            idleFloor.Tick(3, 0, 0);
            Check(idleFloor.Reward == 0, "unexecuted work cannot earn reward");
            partial.Tick(10.6, 0, 1);
            Check(partial.Reward > 0, "day 10 partial stack collection stays positive after 10.6s");
            var memory = new CleaningChoiceMemory();
            memory.Observe(1, 1, failed, 86.7);
            Check(memory.Available(1, 2, 87) == 2, "forced failure does not remove sole real action");
            memory.Observe(1, 1, failed, 91.9);
            Check(memory.Available(1, 3, 92) == 1, "forced failures inform next actual alternative");
            Check(memory.Available(2, 3, 92) == 3, "other bot has independent evidence");
            Check(memory.Available(1, 3, 113) == 3, "failed action is reconsidered after cooldown");
            memory.Observe(1, 0, failed, 114);
            Check(memory.Available(1, 3, 115) == 2, "adaptation applies equally to failed table work");
            memory.Observe(1, 0, partial, 116);
            Check(memory.Available(1, 3, 117) == 3, "confirmed progress clears failure memory");
            memory.Observe(1, 0, failed, 118);
            memory.Observe(1, 1, failed, 119);
            Check(memory.Available(1, 3, 120) == 3, "all failed alternatives remain available for reevaluation");
            Check(memory.Available(1, 3, 0) == 3, "clock reset clears stale failures");
            memory.Observe(1, 1, failed, 1);
            memory.Reset();
            Check(memory.Available(1, 3, 2) == 3, "a new day has no previous failed routes");
            Console.WriteLine("CleaningOutcomeTests passed");
        }
    }
}
