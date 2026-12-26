using System;
using System.Collections.Generic;
using System.Linq;
namespace ChefBot
{
    internal static class MealTimingPolicy
    {
        internal static string PlateContext(float patience, int lacks) => "plate:" + (patience < .35f ? "urgent" : patience < .7f ? "waiting" : "fresh") + ":" + (lacks > 1 ? "several" : "one");
        // First guess only, in guest seconds.
        internal static double[] PlatePrior(float patience) => new double[] { 6, 25 * (1 - patience) };

        public static int DeliveryRank(bool started, bool critical, bool assigned)
            => started ? 0 : critical ? 1 : assigned ? 2 : 3;

        // Input is already ordered by patience. Keep every outstanding portion at the
        // selected table, including repeated dishes, until its live demand disappears.
        public static List<T> FinishFirst<T, TGroup>(List<T> orders, Func<T, TGroup> group, Func<TGroup, bool> started)
        {
            foreach (var order in orders)
            {
                var key = group(order);
                if (started(key))
                    return orders.Where(o => EqualityComparer<TGroup>.Default.Equals(group(o), key)).ToList();
            }
            return orders;
        }
        // The kitchen cooks for a table that is half served first, but it keeps seeing the others: a free hob need not wait.
        public static List<T> StartedFirst<T, TGroup>(List<T> orders, Func<T, TGroup> group, Func<TGroup, bool> started)
        {
            var first = orders.Where(o => started(group(o))).ToList(); if (first.Count == 0 || first.Count == orders.Count) return orders;
            return first.Concat(orders.Where(o => !started(group(o)))).ToList();
        }
        // The waiter stays with a half served table while there is something to bring. With food in hand only the table it is meant for counts.
        public static bool StaysWith(bool started, bool holding, bool meantForIt, int ready, bool space) => started && (holding ? meantForIt : ready > 0 && space);
        public static bool CanStage(bool emptyHand, bool groupCarried, bool competingWork)
            => emptyHand && !groupCarried && !competingWork;

        public const int Hold = 0, Serve = 1;
        public static int Ready<TOrder, TItem>(IEnumerable<TOrder> orders, IEnumerable<TItem> physicalItems,
            Func<TOrder, TItem, bool> matches)
        {
            var stock = physicalItems.Distinct().ToList();
            int count = 0;
            foreach (var order in orders)
            {
                int index = stock.FindIndex(item => matches(order, item));
                if (index < 0) continue;
                stock.RemoveAt(index); count++;
            }
            return count;
        }
        public static bool CapacityBlocked<TOrder, TItem>(IEnumerable<TOrder> orders, IEnumerable<TItem> carried,
            IEnumerable<TItem> passItems, int ready, int freePasses, Func<TOrder, TItem, bool> matches,
            Func<TItem, bool> plated = null, bool cannotStage = false)
        {
            var pending = orders.ToList();
            if (freePasses > 0 || ready >= pending.Count) return false;
            var held = carried.Distinct().ToList();
            foreach (var item in held)
            {
                int index = pending.FindIndex(order => matches(order, item));
                if (index >= 0) pending.RemoveAt(index);
            }
            var stock = passItems.Where(item => !held.Contains(item)).Distinct().ToList();
            int usable = Ready(pending, stock, matches);
            if (usable == 0) return false;
            if (usable == stock.Count) return true;
            // Stage one valid meal first. If the pass fills again with finished
            // plates, a surplus variant must not block the remaining handoffs.
            return plated != null && stock.All(plated)
                && (cannotStage || held.Any(item => orders.Any(order => matches(order, item))));
        }
        public static float[] State(int needed, int ready, float patienceFraction, int slots, bool cook)
            => new[] { Math.Min(1, needed / 8f), needed == 0 ? 1 : Math.Min(1, ready / (float)needed),
                Math.Min(1, Math.Max(0, patienceFraction)),
                needed <= 0 ? 1 : Math.Min(1, slots / (float)needed), cook ? 1f : 0f };
        // Ratios retain meaning for any table size; context distinguishes competing work.
        public static float[] DecisionState(int needed, int ready, float patience, int capacity, bool cook, int workload)
        {
            var basic = State(needed, ready, patience, capacity, cook);
            return new[] { needed / (needed + 1f), basic[1], basic[2], basic[3], basic[4],
                workload / (workload + (float)Math.Max(1, needed)) };
        }
        public static bool NeedsStagingApproach(bool hold, bool atTable) => !hold || !atTable;
        public static bool CanCommitRelease(bool authorized, bool forced, int action)
            => authorized && !forced && action == Serve;
        public static bool AdaptiveWindow(int needed, int ready, float patience)
            => needed >= 2 && ready == needed - 1 && patience <= .5f && patience > .25f;
        public static int ChooseDecision(TrainingNet net, float[] state, double explore, double choice)
            => state[1] < .5f || state[2] > .5f || state[2] <= .25f ? Hold
                : explore < .1 ? (choice < .5 ? Hold : Serve)
                : net.Updates < 8 ? Hold : net.Choose(state, 3, .999999, choice);
        public static float Outcome(bool completed, bool startedIncomplete, float patienceUsed, float seconds)
            => !completed ? -1 : Math.Max(-.9f, 1 - .65f * Math.Max(0, Math.Min(1, patienceUsed))
                - .25f * Math.Max(0, seconds) / (Math.Max(0, seconds) + 30f)
                - (startedIncomplete ? .1f : 0));
        public static bool MustServe(bool started, int needed, int ready, bool cook, float seconds, float waited)
            => ReleaseReason(started, needed, ready, cook, seconds, false) != null;
        public static string ReleaseReason(bool started, int needed, int ready, bool cook, float seconds, bool capacityBlocked)
            => started ? "already-started" : ready >= needed ? "all-ready" : !cook ? "no-cook"
                : seconds <= 8 ? "critical-patience" : capacityBlocked ? "pass-capacity-deadlock" : null;
        public static int Choose(TrainingNet net, float[] state)
            // Incomplete batches with a cook always hold, regardless of learned weights.
            => state[1] < 1 && state[4] > 0 ? Hold
                : net.Updates < 8 ? Hold : net.Choose(state, 3, .999, 0);
        public static float Outcome(bool completed, bool startedIncomplete)
            => completed ? 1 : startedIncomplete ? -1 : -.6f;
    }
}
