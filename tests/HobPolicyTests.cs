using System;
using System.IO;
using System.Collections.Generic;
namespace ChefBot
{
    static class HobPolicyTests
    {
        static int checks;
        static void Check(bool ok, string message) { checks++; if (!ok) throw new Exception(message); }
        static void Train(HobPolicy p, bool winner, int rounds)
        {
            for (int i = 0; i < rounds; i++)
            {
                bool choice = p.ChooseParallel("pair", true, true);
                Check(p.Observe("pair", choice, choice == winner ? 12 : 30, true), "actual sample accepted");
            }
        }
        static float[,] Routes(int n, float seconds)
        {
            var result = new float[n,n];
            for (int i = 0; i < n; i++) for (int j = 0; j < n; j++) result[i,j] = i == j ? 0 : seconds;
            return result;
        }
        static void CheckSchedule(float[] durations, float[] legs, float[,] drains, float[] returns,
            float[] starts, int[] order)
        {
            Check(starts.Length == durations.Length && starts[0] == 0, "fixed ignition origin");
            var seen = new HashSet<int>();
            for (int i = 0; i < order.Length; i++)
            {
                Check(seen.Add(order[i]), "each portion drains once");
                if (i > 0)
                {
                    Check(starts[i] + .001f >= starts[i-1] + legs[i], "ignition route covered");
                    int from = order[i-1], to = order[i];
                    Check(starts[to] + durations[to] + .001f >= starts[from] + durations[from] + drains[from,to] + 1.5f,
                        "drain route and safety margin covered");
                }
            }
            Check(starts[starts.Length-1] + returns[order[0]] + 1.5f < starts[order[0]] + durations[order[0]],
                "first finish return and safety margin covered");
        }
        static void FlexibleSchedules()
        {
            var legs = new[] { 0f, 1f, 1f };
            var drains = Routes(3, 1f);
            var returns = new[] { .8f, .8f, .8f };
            foreach (float fast in new[] { 3f, 4f })
            {
                var durations = new[] { 10f / .75f, 10f / .75f, fast };
                Check(HobSchedule.PlanFlexible(durations, legs, drains, returns, out var starts, out var order),
                    "two slow wells and fast rare/medium fit neighboring hobs");
                Check(order[0] == 2, "fast portion drains before slow wells");
                Check(starts[1] > legs[1], "well starts delayed to separate matching deadlines");
                CheckSchedule(durations, legs, drains, returns, starts, order);
            }
            // Same route geometry across rare, medium and well durations, at each supported width.
            foreach (int n in new[] { 2, 3, 4 })
                foreach (float duration in new[] { 3f, 4f, 10f / .75f })
                {
                    var durations = new float[n]; var startLegs = new float[n]; var returnLegs = new float[n];
                    for (int i = 0; i < n; i++) { durations[i] = duration; startLegs[i] = i == 0 ? 0 : .5f; returnLegs[i] = .2f; }
                    var routes = Routes(n, .5f);
                    bool expected = duration > (n-1) * 2f + 1.7f;
                    bool feasible = HobSchedule.PlanFlexible(durations, startLegs, routes, returnLegs, out var starts, out var order);
                    Check(feasible == expected, "uniform doneness width respects real drain and return margins");
                    if (feasible) CheckSchedule(durations, startLegs, routes, returnLegs, starts, order);
                    durations[n-1] = 3f;
                    feasible = HobSchedule.PlanFlexible(durations, startLegs, routes, returnLegs, out starts, out order);
                    if (feasible) CheckSchedule(durations, startLegs, routes, returnLegs, starts, order);
                }
            var realDurations = new[] {12f,12f,3.5f};
            var realLegs = new[] {0f,2.6f,2.6f};
            var realReturns = new[] {.8f,.8f,.8f};
            var windows = new[] {3.33f,3.33f,.5f};
            Check(!HobSchedule.PlanFlexible(realDurations, realLegs, Routes(3,3.1f), realReturns, out _, out _),
                "zero tolerance retains requested stage deadlines");
            Check(HobSchedule.PlanFlexible(realDurations, realLegs, Routes(3,3.1f), realReturns,
                out var tolerantStarts, out var tolerantOrder, windows), "bounded stage windows permit nearby flexible triple");
            double pickup = tolerantStarts[2] + realReturns[tolerantOrder[0]] + 1.51;
            for (int i = 0; i < tolerantOrder.Length; i++)
            {
                int portion = tolerantOrder[i];
                if (i > 0) pickup += 3.1 + 1.5;
                double stage = tolerantStarts[portion] + (double)realDurations[portion];
                pickup = Math.Max(pickup, stage);
                Check(pickup <= stage + windows[portion] + .001, "each pickup respects its single stage window");
            }
            Check(!HobSchedule.PlanFlexible(realDurations, realLegs, Routes(3,3.3f), realReturns,
                out _, out _, windows), "reported F9 longer drains cannot repeatedly reuse tolerance");
            Check(!HobSchedule.PlanFlexible(realDurations, realLegs, Routes(3,3.1f), realReturns,
                out _, out _, new[]{3.33f}), "mismatched tolerance dimensions rejected");
            foreach (float invalid in new[]{-1f,float.NaN,float.PositiveInfinity})
                Check(!HobSchedule.PlanFlexible(realDurations, realLegs, Routes(3,3.1f), realReturns,
                    out _, out _, new[]{3.33f,invalid,.5f}), "invalid stage tolerance rejected");
            var pair = new[] { 4f, 4f };
            Check(!HobSchedule.PlanFlexible(pair, new[] {0f, 1f}, Routes(2, 1f), new[] {0f, 0f}, out _, out _),
                "exact return margin equality remains unsafe");
            Check(!HobSchedule.PlanFlexible(new[] {13.33f,13.33f,3f}, new[] {0f,8f,8f}, drains, returns, out _, out _),
                "distant raw ignition cannot be rescued by reordering");
            Check(!HobSchedule.PlanFlexible(pair, new[] {0f,1f}, Routes(2, .1f), new[] {9f,9f}, out _, out _),
                "distant first finish return rejected");
            Check(!HobSchedule.PlanFlexible(null, legs, drains, returns, out _, out _), "null schedule rejected");
            Check(!HobSchedule.PlanFlexible(new float[0], new float[0], new float[0,0], new float[0], out _, out _), "empty schedule rejected");
            Check(!HobSchedule.PlanFlexible(pair, legs, drains, returns, out _, out _), "mismatched route dimensions rejected");
            foreach (float invalid in new[] { -1f, float.NaN, float.PositiveInfinity })
            {
                Check(!HobSchedule.PlanFlexible(new[] {4f,invalid}, new[] {0f,1f}, Routes(2,.1f), new[] {0f,0f}, out _, out _), "invalid duration rejected");
                Check(!HobSchedule.PlanFlexible(pair, new[] {0f,invalid}, Routes(2,.1f), new[] {0f,0f}, out _, out _), "invalid ignition leg rejected");
                Check(!HobSchedule.PlanFlexible(pair, new[] {0f,1f}, Routes(2,.1f), new[] {0f,invalid}, out _, out _), "invalid return rejected");
                var bad = Routes(2,.1f); bad[1,0] = invalid;
                Check(!HobSchedule.PlanFlexible(pair, new[] {0f,1f}, bad, new[] {0f,0f}, out _, out _), "invalid drain rejected");
            }
            Check(!HobSchedule.PlanFlexible(new[] {4f,0f}, new[] {0f,1f}, Routes(2,.1f), new[] {0f,0f}, out _, out _), "zero duration rejected");
        }
        static void Main()
        {
            FlexibleSchedules();
            var reversePolicy = new HobPolicy();
            const string reverseContext = "table:slow,fast:finish=1,0:offheat";
            Check(reversePolicy.ChooseParallel(reverseContext, true, true), "unseen safe reverse route explores overlap");
            reversePolicy.Observe(reverseContext, true, 20, true);
            Check(!reversePolicy.ChooseParallel(reverseContext, true, true), "reverse route also measures serial baseline");
            reversePolicy.Observe(reverseContext, false, 36, true);
            Check(reversePolicy.ChooseParallel(reverseContext, true, false), "actual reverse outcome beats observed serial baseline");
            Check(float.IsNaN(reversePolicy.Estimate("table:slow,fast", true)), "reverse observations do not contaminate first-finish route");
            Check(!reversePolicy.ChooseParallel(reverseContext, false, true), "learned reverse winner cannot bypass feasibility");
            Check(HobReplan.ReverseSafe(24, 8, 3, 4), "slow first leaves time to evacuate fast second and return");
            Check(!HobReplan.ReverseSafe(16, 8, 3, 4), "reverse route reserves deadline margin");
            Check(!HobReplan.ReverseSafe(24, 8, 3, float.PositiveInfinity), "unreachable landing rejects reverse");
            Check(!HobReplan.ReverseSafe(24, -1, 3, 4), "unknown cooking duration rejects reverse");
            Check(!HobReplan.CanPark(true, false, true), "raw rollback cannot ignite an untracked hob");
            Check(!HobReplan.CanPark(true, true), "raw rescue cannot park on service pass");
            Check(HobReplan.CanPark(true, false), "raw rollback can use interior counter");
            Check(HobReplan.CanPark(false, true), "cooked output can use service pass");
            Check(HobPlating.FetchSafe(3.5f, 1f, 2f), "fast hob accepts plate trip with handling reserve");
            Check(!HobPlating.FetchSafe(3.5f, 2.9f, 2f), "fast hob rejects late plate approach");
            Check(HobPlating.FetchSafe(3.5f, 2.8f, 2f), "exact handling budget is feasible");
            Check(!HobPlating.FetchSafe(3.5f, 1f, 0f), "inactive hob rejects plate fetch");
            Check(HobPlating.ReturnSafe(8f, 5f, 4f, 1f), "reverse fast plate can return to rescue slow cut");
            Check(!HobPlating.ReturnSafe(7f, 5f, 4f, 1f), "reverse direct route rejects missed rescue deadline");
            Check(!HobPlating.ReturnSafe(8f, 5f, 4f, float.PositiveInfinity), "occupied buffer cannot justify rescue return");
            Check(HobPlating.ReturnSafe(11f, 5f, 4f, float.PositiveInfinity), "next plate trip remains preferred when feasible");
            Check(!HobPlating.ReturnSafe(float.NaN, 5f, 4f, 1f), "invalid deadline rejects direct route");
            Check(HobPlating.FetchSafe(9.25f, 4f, .75f), "ordinary hob keeps feasible plate detour");
            Check(HobPlating.TimingMask(true, true) == 9, "tight other hob keeps learnable direct and loose choices");
            Check(HobPlating.TimingMask(false, true) == 8, "dominated loose route leaves forced direct mask");
            Check(HobPlating.TimingMask(true, false) == 8, "unsafe loose route never enters learned mask");
            Check(HobPlating.FetchSafe(3.44f, 3f, 2f, .5f), "late feasible live plate trip uses bounded requested stage window");
            Check(!HobPlating.FetchSafe(3.44f, 3.3f, 2f, .5f), "stage tolerance still rejects late merge");
            Check(HobPlating.RetryMerge(1, true, true, false, true), "failed merge retries locally while valid");
            Check(!HobPlating.RetryMerge(3, true, true, false, true), "merge retries bounded");
            Check(!HobPlating.RetryMerge(1, true, false, false, true), "stage change ends merge retries");
            Check(!HobPlating.RetryMerge(1, true, true, true, true), "fire ends merge retries");
            Check(!HobPlating.RetryMerge(1, false, true, false, true), "successful hand change ends merge retries");
            Check(!HobPlating.RetryMerge(1, true, true, false, false), "closed order ends merge retries");
            // F9 watch-53455: 0.75-speed hobs, 3.6s loose-buffer gap cannot cover two plate trips.
            float plateGap = HobPlating.Gap(1.1f, 3.8f);
            Check(plateGap > 3.6f, "reported loose-buffer gap excludes clean-plate trip");
            Check(!HobPlating.PairSafe(7f / .75f, 9f / .75f, 4.5f, 3.4f, plateGap),
                "reported medium/well pair chooses serial for first clean plate");
            Check(!HobPlating.PairSafe(5f / .75f, 9f / .75f, 4.5f, 3.4f, plateGap),
                "reported rare/well pair cannot fetch first plate safely");
            Check(HobPlating.PairSafe(18f,18f,3f,2f,plateGap), "long cook can stagger for both plates");
            Check(!HobPlating.PairSafe(18f,6f,3f,2f,plateGap), "short second window rejects plating stagger");
            Check(!HobPlating.PairSafe(18f,18f,3f,float.PositiveInfinity,plateGap), "unreachable plate cannot overlap");
            // Ordinary 0.75 hobs: prepare plates on the nearby counter and unused third hob.
            // The raw trip ends at hob 2; the next leg already includes return with a plate.
            // Appliances (3..6,-3) are blocked. Movement stays on standing row z=-2.
            Func<int, int, float> standLeg = (a,b) => HobPlating.LegSeconds(Math.Abs(a-b));
            float nearbyGap = HobPlating.Gap(standLeg(4,3), standLeg(3,6) + standLeg(6,5));
            float firstPlateApproach = standLeg(5,3) + standLeg(3,4);
            Check(Math.Abs(nearbyGap - 5.9f) < .001f && Math.Abs(firstPlateApproach - 1.8f) < .001f,
                "wall layout routes preserve standing row instead of re-entering blocked appliance tiles");
            // Broccoli orders drain loose steak rather than fetching plates. Keep the
            // standing row across the counter stop for that route as well.
            Check(!HobReplan.LaunchSafe(9.25f, 4f + 4f, false, float.PositiveInfinity),
                "mixed plain-first pair reserves actual clean-plate return");
            Check(HobReplan.LaunchSafe(12f, 4f + 4f, true, 9f),
                "long first covers both clean-plate return and direct abort");
            Check(!HobReplan.LaunchSafe(12f, 8f, true, 11f),
                "feasible ignition cannot hide unsafe occupied-hands abort");
            Check(!HobReplan.LaunchSafe(12f, 8f, true, float.PositiveInfinity),
                "direct pickup requires available raw rollback");
            Check(HobReplan.LaunchSafe(12f, 8f, false, float.PositiveInfinity),
                "staged pickup does not require direct abort route");
            float looseGap = standLeg(4,3) + standLeg(3,5) + 1f;
            float secondRawReturn = 7f;
            Check(HobReplan.PairSafe(12f, 6.58f, secondRawReturn, looseGap),
                "well first overlaps rare with nearby loose output route");
            Check(!HobReplan.PairSafe(6.58f, 12f, secondRawReturn, looseGap),
                "rare first cannot survive second raw trip");
            Check(!HobReplan.PairSafe(12f, 6.58f, secondRawReturn, 5.2f),
                "inflated appliance-origin output route falsely rejects long first");
            Check(!HobReplan.PairSafe(3.5f, 6.58f, secondRawReturn, looseGap),
                "fast hob deadline remains protected for loose steak");
            float blockedOriginGap = HobPlating.Gap(HobPlating.LegSeconds(2), HobPlating.LegSeconds(4) + HobPlating.LegSeconds(2));
            Check(!HobPlating.PairSafe(9.25f, 9.25f, 3.7f, 2.6f, blockedOriginGap),
                "blocked appliance origins reproduce medium serial rejection");
            Check(!HobPlating.PairSafe(9.25f, 9.25f, 4.5f, 3.4f, 9.9f), "live distant-pass medium pair remains unsafe");
            Check(HobPlating.PairSafe(9.25f, 9.25f, 3.7f, 1.8f, nearbyGap), "prepared medium pair overlaps at live layout timings");
            Check(HobPlating.PairSafe(9.25f, 12f, 3.7f, 1.8f, nearbyGap), "prepared medium well pair overlaps");
            Check(!HobPlating.PairSafe(6.58f, 6.58f, 3.7f, 1.8f, nearbyGap), "short rare pair retains serial fallback");
            Check(!HobPlating.PairSafe(3.5f, 9.25f, 3.7f, 1.8f, nearbyGap), "danger first hob cannot survive plate approach");
            Check(!HobPlating.PairSafe(9.25f, 3.5f, 3.7f, 1.8f, nearbyGap), "danger second hob cannot cover plate gap");
            float ignition = Math.Max(3.7f, 9.25f - 9.25f + nearbyGap);
            Check(ignition < 9.25f && 9.25f - ignition > 1.8f + 1.5f,
                "medium stagger leaves time to fetch first plate before requested stage");
            Check(HobPlating.Covers(ignition + 9.25f - 9.25f, nearbyGap), "medium deadlines cover nearby plated drop and second plate");
            Check(HobPlating.Covers(9.25f, (9.25f - nearbyGap) + .7f + 2.2f + 3f),
                "runtime plating budget accepts planned medium deadline at equality");
            Check(!HobPlating.Covers(9.23f, (9.25f - nearbyGap) + .7f + 2.2f + 3f),
                "runtime plating budget rejects a genuinely late return");
            Check(!HobPlating.Covers(float.PositiveInfinity, 1f) && !HobPlating.Covers(1f, float.NaN),
                "invalid runtime plate budgets rejected");
            Check(!HobPlating.PairSafe(float.PositiveInfinity, 12, 3, 1, 4), "invalid duration rejected");
            var handed = new HashSet<int>();
            var pairOrders = new[] { "table1:well", "table1:well" };
            Check(!HobService.DemandLive(pairOrders, new[] { "table1:well" }, handed, (a,b) => a == b), "one live portion cannot satisfy two orders");
            handed.Add(0);
            Check(HobService.DemandLive(pairOrders, new[] { "table1:well" }, handed, (a,b) => a == b), "first served portion does not cancel second");
            Check(!HobService.DemandLive(pairOrders, new[] { "table2:well" }, handed, (a,b) => a == b), "remaining demand must match exact table");
            Check(!HobService.DemandLive(pairOrders, new[] { "table1:rare" }, handed, (a,b) => a == b), "remaining demand must match exact recipe");
            Check(HobService.Waiting(2f, 4f), "wait within cooking deadline");
            Check(!HobService.Waiting(4f, 4f) && !HobService.Waiting(5f, 4f), "cook wait is bounded");
            Check(!HobService.Waiting(float.NaN, 4f) && !HobService.Waiting(1f, float.PositiveInfinity), "invalid wait is bounded");
            Check(HobReplan.Pick(new[]{8f,8f}, new[]{11f,11f}, 3f, 4f, out int first, out int second, out bool safe)
                && first != second && safe, "two well-done portions from active and staged meat");
            Check(HobReplan.Pick(new[]{-1f,8f}, new[]{7f,11f}, 3f, 4f, out first, out second, out safe)
                && first == 1 && second == 0 && safe, "cannot reverse cooking");
            Check(!HobReplan.Pick(new[]{8f}, new[]{8f}, 2f, 3f, out _, out _, out _), "one outstanding portion");
            Check(!HobReplan.Pick(new[]{-1f,0f}, new[]{4f,4f}, 2f, 3f, out _, out _, out _), "rescue first when no upgrade remains");
            Check(HobReplan.Pick(new[]{2f,2f,2f}, new[]{3f,3f,3f}, 2f, 3f, out _, out _, out safe) && !safe, "short rare window stays serial");
            Check(HobReplan.Pick(new[]{2f,9f,8f}, new[]{8f,9f,8f}, 2f, 3f, out first, out second, out safe)
                && safe && first == 1 && second == 0, "safe alternative within larger group");
            Check(!HobReplan.CanOverlap(2.4f, 1.6f, 1f), "defer second when first is near target");
            Check(HobReplan.CanOverlap(6f, 1.6f, 1f), "retain safe overlap");
            Check(HobReplan.FinishFirst(true,true,true,true), "finish active well-done after failed second pickup");
            Check(!HobReplan.FinishFirst(true,true,false,true) && !HobReplan.FinishFirst(false,true,true,true)
                && !HobReplan.FinishFirst(true,false,true,true), "no stale rescue");
            Check(!HobReplan.StageSecond(false,false,false,false), "serial does not prefetch");
            Check(HobReplan.StageSecond(true,false,false,false), "stage for safe overlap");
            Check(!HobReplan.StageSecond(true,false,false,false,true), "direct second pickup skips staging");
            var handling = new HobHandling();
            handling.Sample(.5f, 0, .1f);
            handling.Sample(.5f, 0, .1f);
            Check(handling.RawDistance == 1 && handling.PassSeconds == 0 && handling.Cost == .4f, "distance without pass");
            handling.Sample(0, 2, .25f);
            handling.Sample(0, 1, .25f);
            Check(handling.PassSeconds == .75f && handling.Cost == 1.9f, "only occupied pass-seconds");
            handling.Sample(5, 0, .1f);
            handling.Sample(1, 2, 0);
            Check(handling.RawDistance == 1 && handling.PassSeconds == .75f, "ignore teleport and paused sample");
            var routes = new HobPolicy();
            routes.Observe("direct", true, 11, true, 0, HobHandling.Penalty(2,0));
            routes.Observe("pass", true, 10, true, 0, HobHandling.Penalty(4,3));
            Check(routes.Estimate("direct",true) < routes.Estimate("pass",true), "pass blocking outweighs a quicker finish");
            Check(!routes.Observe("pass", true, 10, true, 0, float.NaN), "invalid penalty ignored");
            Check(routes.Observe("max", true, 600, false, 0, HobHandling.Penalty(100,50))
                && routes.Estimate("max",true) == 660, "cost stays within persisted limits");
            Check(!HobReplan.StageSecond(true,false,true,false), "never duplicate staged meat");
            Check(!HobReplan.StageSecond(true,true,false,false) && !HobReplan.StageSecond(true,false,false,true), "no extra fetch after start or cancel");
            Check(HobReplan.RawSource(new[]{1030,1034}, 42) == 1030, "loose meat before fridge");
            Check(HobReplan.RawSource(new int[0], 42) == 42, "fridge only when empty");
            Check(HobSchedule.Plan(new[]{12f,12f}, new[]{0f,1f}, new[]{0f,2f}, 1f, out var starts)
                && starts[1] == 3.5f, "two portion stagger");
            Check(HobSchedule.Plan(new[]{12f,12f,12f}, new[]{0f,1f,1f}, new[]{0f,2f,2f}, 1f, out starts)
                && starts[2] == 7f, "three portion stagger");
            Check(HobSchedule.Plan(new[]{18f,18f,18f,18f}, new[]{0f,1f,1f,1f}, new[]{0f,2f,2f,2f}, 1f, out starts)
                && starts[3] == 10.5f, "four portion stagger");
            Check(!HobSchedule.Plan(new[]{4f,4f,4f}, new[]{0f,1f,1f}, new[]{0f,2f,2f}, 1f, out starts), "fast danger hobs reject unsafe width");
            Check(!HobSchedule.Plan(new[]{12f,12f,12f}, new[]{0f,8f,8f}, new[]{0f,2f,2f}, 1f, out starts), "distant start route rejects width");
            Check(!HobSchedule.Plan(new[]{12f,12f,12f}, new[]{0f,1f,1f}, new[]{0f,8f,8f}, 1f, out starts), "distant buffer route rejects width");
            Check(!HobSchedule.Plan(new[]{12f,12f,12f}, new[]{0f,1f,1f}, new[]{0f,2f,2f}, float.PositiveInfinity, out starts), "unreachable return rejects width");
            Check(!HobSchedule.Plan(new[]{12f,float.NaN,12f}, new[]{0f,1f,1f}, new[]{0f,2f,2f}, 1f, out starts), "invalid duration rejects width");
            Check(HobRanking.Better(true, 80, true, false, 5), "safe layout beats unsafe faster layout");
            Check(!HobRanking.Better(false, 5, true, true, 80), "evidence cannot override safety");
            Check(HobRanking.Cost(9, 20) == 9 && HobRanking.Cost(float.NaN, 20) == 20, "only real evidence replaces prediction");
            Check(HobRanking.Better(true, HobRanking.Cost(9, 20), true, true, HobRanking.Cost(15, 10)), "observed fast hob beats shorter predicted route");
            Check(!HobRanking.Better(true, HobRanking.Cost(35, 8), true, true, 15), "observed slow layout loses despite short route");
            Check(!HobRanking.Better(true, float.PositiveInfinity, false, false, 0), "unreachable layout never ranked");
            var wait = new HobWait();
            var risk = new HobPolicy();
            wait.Sample(.44f, true); wait.Sample(.32f, true);
            Check(wait.Spent > .27f && wait.Spent < .28f && risk.Updates == 0, "no predicted outcome");
            wait.Sample(.95f, true); wait.Sample(0, true);
            Check(!wait.Expired && wait.Spent < .28f, "timer reset stops attribution");
            var stop = new HobWait();
            stop.Sample(.4f, true); stop.Sample(0, false);
            Check(!stop.Expired && stop.Spent == 0, "service change is not a timeout");
            var late = new HobWait();
            late.Sample(.2f, true); late.Sample(0, true);
            Check(late.Expired && late.Spent == 1, "observed timeout");
            risk.Observe("table", false, 10, true, wait.Spent);
            risk.Observe("table", true, 12, true, .05f);
            Check(risk.ChooseParallel("table", true, false), "observed pressure changes preference");
            Check(!risk.ChooseParallel("table", false, true), "safety still applies");
            Check(!risk.Observe("table", false, 2, true, float.NaN), "bad patience rejected");
            var p = new HobPolicy();
            Check(float.IsNaN(p.Estimate("pair", true)), "unknown estimate");
            Check(!p.ChooseParallel("pair", true, false), "cold serial without exploration");
            Check(p.ChooseParallel("pair", true, true), "first safe pair explores overlap");
            Check(!p.ChooseParallel("pair", false, true), "unsafe first pair remains serial");
            Check(p.Updates == 0, "no invented sample");
            p.Observe("pair", true, 5, true);
            Check(!p.ChooseParallel("pair", true, true), "compare against serial after actual overlap");
            Check(!p.ChooseParallel("pair", true, false), "needs comparative evidence");
            p.Observe("pair", false, 20, true);
            Check(p.ChooseParallel("pair", true, false), "actual faster parallel wins");
            Check(!p.ChooseParallel("pair", false, true) && !p.ChooseParallel("pair", false, false), "unsafe always serial");
            Check(!p.ChooseParallel("other", true, false), "context isolation");
            int before = p.Updates;
            for (int i = 0; i < 20; i++) p.ChooseParallel("pair", true, true);
            Check(p.Updates == before && p.Samples("pair", true) == 1, "selection adds no fake evidence");
            var parallel = new HobPolicy(); Train(parallel, true, 128);
            var serial = new HobPolicy(); Train(serial, false, 128);
            Check(parallel.ChooseParallel("pair", true, false), "parallel wins from measured completion");
            Check(!serial.ChooseParallel("pair", true, false), "serial wins reversed timings");
            Check(parallel.Samples("pair", false) > 2 && serial.Samples("pair", true) > 2, "both alternatives explored occasionally");
            Check(parallel.Samples("pair", true) + parallel.Samples("pair", false) == parallel.Updates, "only actual arm learns");
            Train(parallel, false, 512);
            Check(!parallel.ChooseParallel("pair", true, false), "adapts when timings reverse");
            p.Observe("pair", true, 1, false);
            Check(p.Estimate("pair", true) > 40 && !p.ChooseParallel("pair", true, false), "burn substantial penalty and blocks rush");
            p.Observe("pair", true, 1, false);
            for (int i = 0; i < 8; i++)
            {
                Check(!p.ChooseParallel("pair", true, true), "repeated failure cooldown");
                p.Observe("pair", false, 20, true);
            }
            bool retried = false;
            for (int i = 0; i < 32; i++)
            {
                bool choice = p.ChooseParallel("pair", true, true);
                retried |= choice;
                p.Observe("pair", choice, choice ? 5 : 20, true);
            }
            Check(retried, "avoidance temporary with safe exploration");
            foreach (float invalid in new[] { float.NaN, float.PositiveInfinity, -1f, 0f, 601f }) Check(!p.Observe("pair", true, invalid, true), "invalid duration");
            Check(!p.Observe(null, true, 1, true) && !p.Observe("", false, 1, false), "invalid context");
            Check(!p.ChooseParallel(null, true, true), "invalid selection safe");
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".bin");
            try
            {
                p.Observe("pair", true, 1, false); p.Observe("pair", true, 1, false);
                p.Save(path); p.Save(path);
                var loaded = new HobPolicy();
                Check(loaded.Load(path), "load");
                Check(loaded.Updates == p.Updates && loaded.Estimate("pair", true) == p.Estimate("pair", true) && loaded.Samples("pair", false) == p.Samples("pair", false), "exact persistence");
                Check(!loaded.ChooseParallel("pair", true, true), "cooldown persists");
                int updates = loaded.Updates;
                File.WriteAllBytes(path, new byte[] { 1, 2 });
                Check(!loaded.Load(path) && loaded.Updates == updates, "corrupt load preserves state");
                p.Save(path); using (var stream = new FileStream(path, FileMode.Append)) stream.WriteByte(0);
                Check(!loaded.Load(path), "trailing data rejected");
                using (var w = new BinaryWriter(File.Create(path))) { w.Write(1); w.Write(9000); w.Write(4097); }
                Check(!loaded.Load(path), "capacity enforced");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
            Console.WriteLine("HobPolicy: " + checks + " checks passed");
        }
    }
}
