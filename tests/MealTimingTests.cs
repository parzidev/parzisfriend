using System;
using System.IO;
namespace ChefBot
{
    static class MealTimingTests
    {
        static int checks;
        static void Check(bool value, string why) { checks++; if (!value) throw new Exception(why); }
        static void Main()
        {
            Check(MealTimingPolicy.Ready(new[] { "rare", "rare" }, new[] { 1, 1 }, (o, i) => true) == 1,
                "duplicate physical entity only counts once");
            Check(MealTimingPolicy.Ready(new[] { "rare", "well" }, new[] { "rare-1", "rare-2" },
                (o, i) => i.StartsWith(o)) == 1, "wrong variant cannot fill missing seat");
            Check(MealTimingPolicy.Ready(new[] { "rare", "rare", "well" }, new[] { "rare-1", "rare-2", "well-1" },
                (o, i) => i.StartsWith(o)) == 3, "mixed table allocated seat by seat");
            Check(Math.Abs(MealTimingPolicy.State(2, 1, .7f, 1, true)[2] - .7f) < .001f,
                "normalized patience retains actual fraction");
            Check(MealTimingPolicy.CanStage(true, false, false), "idle server may stage a matching portion");
            Check(!MealTimingPolicy.CanStage(false, false, false), "never replace a carried plate");
            Check(!MealTimingPolicy.CanStage(true, true, false), "only one staged plate per table");
            Check(!MealTimingPolicy.CanStage(true, false, true), "competing dining work keeps hands free");
            var fiveMains = new[] { "rare", "rare", "well", "well", "medium" };
            Check(MealTimingPolicy.Ready(fiveMains, new[] { "rare-1", "rare-2", "well-1", "wrong-1" },
                (o, i) => i.StartsWith(o)) == 3, "five diners with mismatched pass count only three ready");
            Check(MealTimingPolicy.ReleaseReason(false, 5, 3, true, 60, false) == null,
                "prefetching a partial large batch does not authorize first delivery");
            var threeRare = new[] { "rare", "rare", "rare" };
            Func<string, string, bool> variant = (o, item) => item.StartsWith(o);
            var group339 = new[] { "R", "M", "BM", "W", "W" };
            var mixed = new[] { "R1", "BM1", "W1", "W2", "BW1" };
            Func<string, bool> plated = item => item != "raw";
            Check(MealTimingPolicy.Ready(group339, mixed, variant) == 4, "339 has four usable plates");
            Check(!MealTimingPolicy.CapacityBlocked(group339, new string[0], mixed, 4, 0, variant, plated),
                "stage from the mixed pass before opening the service timer");
            Check(MealTimingPolicy.CapacityBlocked(group339, new string[0], mixed, 4, 0, variant, plated, true),
                "saturated plated pass when staging is unavailable");
            var refilled = new[] { "BM1", "W1", "W2", "BW1", "BW2" };
            Check(MealTimingPolicy.CapacityBlocked(group339, new[] { "R1" }, refilled, 4, 0, variant, plated),
                "staged meal and two surplus dishes must not block a full pass");
            Check(!MealTimingPolicy.CapacityBlocked(group339, new[] { "R1" }, refilled, 4, 1, variant, plated),
                "a free slot still allows handoff");
            Check(!MealTimingPolicy.CapacityBlocked(group339, new[] { "R1" }, new[] { "W1", "raw" }, 2, 0, variant, plated),
                "a loose ingredient cannot trigger mixed-pass release");
            Check(MealTimingPolicy.CapacityBlocked(threeRare, new[] { "rare-1" }, new[] { "rare-2" }, 2, 0, variant),
                "third portion blocked by saturated single pass releases held first");
            Check(!MealTimingPolicy.CapacityBlocked(new[] { "rare", "rare" }, new[] { "rare-1" }, new string[0], 1, 1, variant),
                "one of two held with empty pass keeps waiting");
            Check(!MealTimingPolicy.CapacityBlocked(threeRare, new[] { "rare-1" }, new[] { "rare-2" }, 2, 1, variant),
                "another free usable pass allows production");
            Check(!MealTimingPolicy.CapacityBlocked(threeRare, new[] { "rare-1" }, new[] { "well-1" }, 1, 0, variant),
                "wrong pass variant cannot trigger release");
            Check(!MealTimingPolicy.CapacityBlocked(new[] { "rare", "well", "well" }, new[] { "rare-1" },
                new[] { "rare-2" }, 1, 0, variant), "surplus correct variant is not an outstanding portion");
            Check(!MealTimingPolicy.CapacityBlocked(threeRare, new[] { "rare-1" }, new string[0], 1, 0, variant),
                "unreachable or claimed stock excluded from pass input cannot trigger release");
            Check(!MealTimingPolicy.CapacityBlocked(threeRare, new[] { "rare-1" }, new[] { "rare-1" }, 1, 0, variant),
                "carried physical item cannot also occupy pass");
            Check(!MealTimingPolicy.CapacityBlocked(threeRare, new[] { "rare-1" }, new[] { "rare-2", "rare-3" }, 3, 0, variant),
                "complete table remains ordinary ready-table release");
            Check(MealTimingPolicy.DeliveryRank(true,false,false) < MealTimingPolicy.DeliveryRank(false,false,true), "finish served table before fresh assignment");
            Check(MealTimingPolicy.DeliveryRank(false,true,false) > MealTimingPolicy.DeliveryRank(true,false,true), "fresh urgent group cannot divert last plate");
            var groups = new System.Collections.Generic.List<int> { 130, 877, 130, 877 };
            var focused = MealTimingPolicy.FinishFirst(groups, g => g, g => g == 877);
            Check(focused.Count == 2 && focused.TrueForAll(g => g == 877), "keep both remaining steaks for started group");
            groups.Remove(877);
            focused = MealTimingPolicy.FinishFirst(groups, g => g, g => g == 877);
            Check(focused.Count == 1 && focused[0] == 877, "three served of four overrides new group");
            groups.Remove(877);
            Check(MealTimingPolicy.FinishFirst(groups, g => g, g => g == 877).Count == 2, "completion releases other group");
            groups.Add(877);
            Check(MealTimingPolicy.FinishFirst(groups, g => g, g => true).Count == 2, "lowest patience among two started groups");
            Check(MealTimingPolicy.FinishFirst(groups, g => g, g => false).Count == 3, "ordinary planning before first delivery");
            var seen = MealTimingPolicy.StartedFirst(new System.Collections.Generic.List<int> { 130, 877, 5, 877 }, g => g, g => g == 877);
            Check(string.Join(",", seen) == "877,877,130,5", "the cook works for the half served table first and still sees the others");
            Check(MealTimingPolicy.StaysWith(true,false,false,1,true) && !MealTimingPolicy.StaysWith(true,false,false,0,true) && !MealTimingPolicy.StaysWith(true,false,false,1,false), "the waiter stays only while there is food to bring");
            Check(MealTimingPolicy.StaysWith(true,true,true,0,false) && !MealTimingPolicy.StaysWith(true,true,false,1,true) && !MealTimingPolicy.StaysWith(false,false,false,1,true), "a carried plate goes where it was meant to go");
            Check(MealTimingPolicy.DeliveryRank(false,false,true) < MealTimingPolicy.DeliveryRank(false,false,false), "keep valid assignment");
            var four = MealTimingPolicy.DecisionState(4, 3, .8f, 4, true, 8);
            var twelve = MealTimingPolicy.DecisionState(12, 9, .8f, 12, true, 24);
            Check(four[1] == twelve[1] && four[3] == twelve[3] && four[5] == twelve[5],
                "batch readiness, capacity and workload scale beyond four seats");
            Check(MealTimingPolicy.DecisionState(12, 9, .8f, 3, true, 0)[3] < twelve[3],
                "physical capacity distinguishes constrained kitchen");
            Check(MealTimingPolicy.DecisionState(16, 1, 1, 2, true, 0)[0] >
                MealTimingPolicy.DecisionState(8, 1, 1, 2, true, 0)[0], "large groups do not saturate at eight");
            Check(MealTimingPolicy.Outcome(true, false, .05f, 8) > MealTimingPolicy.Outcome(true, false, .6f, 50),
                "two successes receive different credit for patience and time");
            Check(MealTimingPolicy.Outcome(false, true, 0, 1) < MealTimingPolicy.Outcome(true, true, .9f, 80),
                "actual failure outweighs partial successful service");
            Check(MealTimingPolicy.AdaptiveWindow(5, 4, .4f), "near ready moderate urgency admits learning");
            Check(!MealTimingPolicy.AdaptiveWindow(5, 1, .4f), "first plate cannot trigger learned early release");
            Check(!MealTimingPolicy.AdaptiveWindow(5, 4, .8f), "healthy incomplete table keeps default hold");
            var nearReady = MealTimingPolicy.DecisionState(5, 4, .4f, 5, true, 0);
            Check(MealTimingPolicy.ChooseDecision(new TrainingNet(), nearReady, 0, .99) == MealTimingPolicy.Serve,
                "bounded exploration actually chooses release");
            Check(MealTimingPolicy.ChooseDecision(new TrainingNet(), nearReady, 0, 0) == MealTimingPolicy.Hold,
                "bounded exploration also executes staging");
            var warmed = new TrainingNet();
            for (int i = 0; i < 12; i++) warmed.LearnChoice(0, nearReady, MealTimingPolicy.Serve, 1);
            Check(warmed.Updates >= 8, "regression uses warmed decision path");
            int warmedChoice = MealTimingPolicy.ChooseDecision(warmed, nearReady, .9, .99);
            Check(warmedChoice == MealTimingPolicy.Hold || warmedChoice == MealTimingPolicy.Serve,
                "warmed inference uses valid exploration roll");
            Check(!MealTimingPolicy.NeedsStagingApproach(true, true), "staged carrier waits without reapproach");
            Check(MealTimingPolicy.NeedsStagingApproach(false, true), "release still approaches for live contact validation");
            Check(MealTimingPolicy.NeedsStagingApproach(true, false), "initial staging may approach table once");
            Check(!MealTimingPolicy.CanCommitRelease(false, false, MealTimingPolicy.Serve),
                "superseded proposal without authorization cannot train");
            Check(!MealTimingPolicy.CanCommitRelease(true, true, MealTimingPolicy.Serve),
                "forced release cannot credit old proposal");
            Check(MealTimingPolicy.CanCommitRelease(true, false, MealTimingPolicy.Serve),
                "current learned release can bind once");
            var net = new TrainingNet();
            var state = MealTimingPolicy.State(2, 1, float.PositiveInfinity, 1, true);
            Check(MealTimingPolicy.Choose(net, state) == MealTimingPolicy.Hold, "rookie waits for second portion");
            Check(!MealTimingPolicy.MustServe(false, 2, 1, true, float.PositiveInfinity, 0), "partial table held");
            Check(!MealTimingPolicy.MustServe(false, 4, 3, true, 30, 3), "not hardcoded to two");
            Check(MealTimingPolicy.MustServe(false, 4, 4, true, 30, 3), "ready table released immediately");
            Check(MealTimingPolicy.MustServe(true, 4, 1, true, 30, 0), "subsequent plates never delayed");
            Check(MealTimingPolicy.MustServe(false, 2, 1, false, 30, 0), "no cook fallback");
            Check(MealTimingPolicy.MustServe(false, 2, 1, true, 8, 0), "urgency fallback");
            Check(!MealTimingPolicy.MustServe(false, 2, 1, true, 30, 25), "elapsed wait never releases healthy partial table");
            Check(MealTimingPolicy.MustServe(false, 1, 1, true, 30, 0), "single diner promptly served");
            for (int i = 0; i < 100; i++)
            {
                net.LearnChoice(0, state, MealTimingPolicy.Serve, MealTimingPolicy.Outcome(false, true));
                net.LearnChoice(0, state, MealTimingPolicy.Hold, MealTimingPolicy.Outcome(true, false));
            }
            Check(MealTimingPolicy.Choose(net, state) == MealTimingPolicy.Hold, "table outcome changes action");
            Check(MealTimingPolicy.ChooseDecision(net, four, 0, .99) == MealTimingPolicy.Hold,
                "exploration cannot bypass incomplete healthy table");
            Check(MealTimingPolicy.ChooseDecision(net, twelve, 0, 0) == MealTimingPolicy.Hold,
                "live exploration can gather more for larger table");
            for (int ready = 1; ready < 4; ready++)
            {
                Check(!MealTimingPolicy.MustServe(false, 4, ready, true, 60, 120), "healthy partial waits beyond 25s: " + ready);
                Check(MealTimingPolicy.ChooseDecision(net, MealTimingPolicy.DecisionState(4, ready, .8f, 5, true, 0), 0, .99)
                    == MealTimingPolicy.Hold, "exploration cannot release " + ready + "/4");
            }
            Check(MealTimingPolicy.ReleaseReason(false, 4, 1, true, float.PositiveInfinity, false) == null,
                "healthy normalized patience has no seconds shortcut");
            Check(MealTimingPolicy.ReleaseReason(false, 4, 1, true, 0, false) == "critical-patience",
                "critical normalized patience releases");
            Check(!MealTimingPolicy.MustServe(false, 4, 1, true, 12, 100), "12 seconds alone is not critical");
            Check(MealTimingPolicy.ReleaseReason(false, 4, 4, true, 60, false) == "all-ready", "4/4 release reason");
            Check(MealTimingPolicy.ReleaseReason(false, 4, 1, true, 60, true) == "pass-capacity-deadlock", "capacity release reason");
            Check(!MealTimingPolicy.CapacityBlocked(threeRare, new string[0], new[] { "rare-1", "raw-meat" }, 1, 0, variant),
                "raw meat on mixed pass does not prove meal capacity deadlock");
            Check(!MealTimingPolicy.CapacityBlocked(threeRare, new[] { "rare-1", "rare-2" }, new[] { "loose-leftover" }, 2, 0, variant),
                "held supply plus loose leftovers cannot prove capacity deadlock");
            int updates = net.Updates;
            for (int i = 0; i < 100; i++) MealTimingPolicy.Choose(net, state);
            Check(net.Updates == updates, "decisions do not train per tick");
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".bin");
            try
            {
                net.Save(path); var loaded = new TrainingNet();
                Check(loaded.Load(path), "weights reload");
                Check(MealTimingPolicy.Choose(loaded, state) == MealTimingPolicy.Hold, "learned choice survives reload");
                for (int i = 0; i < 150; i++)
                {
                    loaded.LearnChoice(0, state, MealTimingPolicy.Hold, -1);
                    loaded.LearnChoice(0, state, MealTimingPolicy.Serve, 1);
                }
                Check(MealTimingPolicy.Choose(loaded, state) == MealTimingPolicy.Hold, "learned serve bias cannot bypass first-serve gate");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
            // 25 December: the second soup went to guests who had just sat down, and the table that had waited for two left.
            var plates = new MethodMemory(); var ways = new[] { "keep", "give" }; string who = MealTimingPolicy.PlateContext(.55f, 2);
            Check(who == "plate:waiting:several" && MealTimingPolicy.PlateContext(.2f, 1) == "plate:urgent:one", "the situation names no dish");
            Check(plates.Choose(who, ways, MealTimingPolicy.PlatePrior(.55f), 0) == 0 && plates.Choose("x", ways, MealTimingPolicy.PlatePrior(.95f), 0) == 1, "first guess: kept for whoever has waited");
            for (int i = 0; i < 5; i++) { plates.Observe(who, "keep", 80, true); plates.Observe(who, "give", 40, true); }
            Check(plates.Choose(who, ways, MealTimingPolicy.PlatePrior(.55f), 0) == 1, "the results decide");
            Console.WriteLine("PASS: " + checks + " meal timing checks");
        }
    }
}
