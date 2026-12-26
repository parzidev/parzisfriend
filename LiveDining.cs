using System;
using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        static float DiningUnit(float value, float scale) => Math.Max(0, Math.Min(1, value / scale));
        readonly Dictionary<Entity, float> liveMealReadyAt = new Dictionary<Entity, float>();
        sealed class DiningOffer
        {
            internal Order Order;
            internal Entity Item;
            internal float Ready;
        }
        int DiningRemaining(Entity group)
        {
            if (!EntityManager.HasComponent<CWaitingForItem>(group)) return 0;
            var seats = EntityManager.GetBuffer<CWaitingForItem>(group);
            int count = 0;
            for (int i = 0; i < seats.Length; i++) if (!seats[i].Satisfied) count++;
            return count;
        }
        IEnumerable<int> LiveDiningDispatch()
        {
            R = false;
            if (MenuItems().Contains(TacoPrep.Individual)) yield break;
            Snapshot(); ObserveServerGroups();
            var offers = new List<DiningOffer>();
            var started = StartedMealGroup();
            foreach (var o in ServiceMeals())
            {
                if (o.ItemId == TacoPrep.Individual || ClaimedByOther(OrderKeyOf(o))
                    || !MealStillOpen(o) || !HasServingSpace(o.Group)
                    || (started != Entity.Null && o.Group != started)
                    || (failUntil.TryGetValue(o.Key, out var until) && until > Now)) continue;
                var tables = Appls.Where(a => a.HasHolder && TacoTableFor(a, o.Group)
                    && HeldBy(a.E) == Entity.Null && HasInteractionPosition(a.E)
                    && ServerPath(a, false) != null).ToList();
                if (tables.Count == 0) continue;
                foreach (var source in Appls)
                {
                    if (source.IsTable || !source.HasHolder || ServerBuffet(source) || PlatingBusy(source.E)) continue;
                    var item = HeldBy(source.E);
                    if (!MealMatches(o, item) || ClaimedByOther(MealStockClaim(item))
                        || !HasInteractionPosition(source.E) || ServerPath(source, false) == null
                        || WaiterOnward(source, tables) < 0) continue;
                    if (!liveMealReadyAt.ContainsKey(item)) liveMealReadyAt[item] = Now;
                    offers.Add(new DiningOffer { Order = o, Item = item, Ready = liveMealReadyAt[item] });
                }
            }
            foreach (var old in liveMealReadyAt.Keys.Where(e => !EntityManager.Exists(e)).ToList()) liveMealReadyAt.Remove(old);
            // Critical guests and already-started tables retain their hard priority.
            if (offers.Any(o => ServerCritical(o.Order.Group)))
            {
                var critical = offers.Where(o => ServerCritical(o.Order.Group)).OrderBy(o => ServerSeconds(o.Order.Group)).First().Order.Group;
                offers.RemoveAll(o => o.Order.Group != critical);
            }
            var choices = new DiningOffer[4];
            choices[1] = offers.OrderBy(o => o.Ready).FirstOrDefault();
            choices[2] = offers.OrderBy(o => serverArrival.TryGetValue(o.Order.Group, out var arrival) ? arrival : Now).FirstOrDefault();
            choices[3] = offers.OrderBy(o => DiningRemaining(o.Order.Group)).ThenByDescending(o => MealInProgress(o.Order.Group)).FirstOrDefault();
            ServerPromptChoice admission = null;
            if (started == Entity.Null && !offers.Any(o => ServerCritical(o.Order.Group)) && Now >= serverPromptAfter
                && !ClaimedByOther("server:prompt") && !Appls.Any(StaleBuffetTray) && ServerTacoStockCoversOpenOrders())
                admission = SelectServerPrompt(false, true);
            bool prompt = admission != null;
            int mask = prompt ? 1 : 0;
            for (int a = 1; a < 4; a++)
                if (choices[a] != null && !choices.Take(a).Any(o => o != null && SameMealOrder(o.Order, choices[a].Order))) mask |= 1 << a;
            if (mask == 0) yield break;
            var state = new[] { DiningUnit(waitingAtDoor, 4), DiningUnit(ServerOpenGroups().Sum(DiningRemaining), 8),
                DiningUnit(DiningMessCount(), 6), DiningUnit(choices[2] == null ? 0 : Now - (serverArrival.TryGetValue(choices[2].Order.Group, out var arrivalAt) ? arrivalAt : Now), 180),
                DiningUnit(choices[3] == null ? 0 : DiningRemaining(choices[3].Order.Group), 4), DiningUnit(offers.Select(o => o.Item).Distinct().Count(), 3) };
            int action = LiveChoose(5, state, mask);
            if (action == 0)
            {
                foreach (var step in PromptServerOrder(false, () => LiveCredit(5, state, action), admission)) yield return step;
                yield break;
            }
            var selected = choices[action].Order;
            string key = OrderKeyOf(selected);
            Claim(key);
            try
            {
                bool credited = false;
                foreach (var step in ServeOpenMeal(selected))
                {
                    // A readiness-only return never starts a trip and earns no sample.
                    if (!credited && (MyHeld() != Entity.Null || body.Grab || body.MoveWorld.sqrMagnitude > .0001f))
                    {
                        LiveCredit(5, state, action);
                        credited = true;
                    }
                    yield return step;
                }
            }
            finally { Release(key); }
        }

        int DiningMessCount() { LookAtFloor(); return dirtCells.Values.Count(water => !water); }
        readonly Dictionary<int, CleaningOutcome> cleaningOutcomes = new Dictionary<int, CleaningOutcome>();
        readonly CleaningChoiceMemory cleaningChoices = new CleaningChoiceMemory();
        IEnumerable<int> LiveDiningClean(bool[] chosen)
        {
            R = false;
            var tables = WaiterRank(Appls.Where(a => a.IsTable && DishAvailable(a)
                && LiveDishSource(a.E) && DishDestination(a))).ToList();
            Entity mess;
            dishwasherFloorTrips.Add(cur.Index);
            try { mess = FindMess(true); }
            finally { dishwasherFloorTrips.Remove(cur.Index); }
            int mask = (tables.Count > 0 ? 1 : 0) | (mess != Entity.Null && !PlatesUrgent() ? 2 : 0) | (DishWorkReady() ? 4 : 0);
            // A mess that just could not be reached is left alone for a while, not circled around the cook.
            if (mask == 2 && cleaningChoices.Failed(cur.Index, 1, liveServiceClock)) yield break;
            if (mask == 0) yield break;
            var ids = CleanIds();
            int ready = Appls.Sum(a => (a.IsProvider && !BulkWasher(a) && ids.Contains(a.Prov.ProvidedItem) ? Math.Max(0, a.Prov.Available) : 0)
                + (!a.IsTable && ids.Contains(a.HeldId) ? 1 : 0));
            int total = ready + DirtyPlateCount();
            var state = new[] { DiningUnit(waitingAtDoor, 4), DiningUnit(DiningMessCount() + 2 * MessWorth(mess), 6),
                DiningUnit(DirtyPlateCount(), 12), DiningUnit(ready, Math.Max(1, total)), tables.Count > 0 ? 1f : 0f,
                DiningUnit(ServerOpenGroups().Sum(DiningRemaining), 8) };
            int choiceMask = cleaningChoices.Available(cur.Index, mask, liveServiceClock);
            int action = LiveChoose(4, state, choiceMask);
            chosen[0] = true;
            var outcome = new CleaningOutcome { Worth = MessWorth(mess) };
            int owner = cur.Index;
            cleaningOutcomes[owner] = outcome;
            float observed = liveServiceClock;
            bool floorContact = false;
            IEnumerable<int> work;
            if (action == 0) work = WashFromTable(tables);
            else if (action == 2) work = DishCycle(2);
            else work = LiveCleanMess(mess);
            try
            {
                foreach (var step in work)
                {
                    outcome.Executed |= body.Grab || body.Act || body.MoveWorld.sqrMagnitude > .0001f;
                    if (action == 1 && !MessGone(mess))
                        floorContact |= (HoldsMop() && Nav.Cell(MyPos) == Nav.Cell(PosOf(mess)))
                            || (body.Act && AttemptTarget() == mess);
                    outcome.Tick(liveServiceClock - observed, waitingAtDoor,
                        Appls.Count(a => a.IsTable && LiveDishSource(a.E)));
                    observed = liveServiceClock;
                    yield return step;
                }
                outcome.Tick(liveServiceClock - observed, waitingAtDoor, Appls.Count(a => a.IsTable && LiveDishSource(a.E)));
                outcome.Cleaned = action == 1 && floorContact && MessGone(mess);
                cleaningChoices.Observe(owner, action, outcome, liveServiceClock);
                if (outcome.Executed) LiveLocalCredit(4, state, action, outcome.Reward);
                else liveMasks.Remove(state);
                if (action == 1 && outcome.Executed)
                { cycleFloorUpdates++; if (outcome.Cleaned) cycleFloorCleaned++; cycleFloorDisplayAction = "floor"; cycleFloorDisplayReward = outcome.Reward; }
                Log("CLEAN outcome action=" + action + " mask=" + mask + " choiceMask=" + choiceMask + " tables=" + tables.Count + " queue=" + state[0] * 4 + " collected=" + outcome.Collected + " freed=" + outcome.Freed + " washed=" + outcome.Washed
                    + " started=" + outcome.Started + " floor=" + outcome.Cleaned + " reward=" + outcome.Reward);
            }
            finally { cleaningOutcomes.Remove(owner); }
        }
        IEnumerable<int> LiveCleanMess(Entity mess)
        {
            string key = "mess:" + mess.Index;
            Claim(key); dishwasherFloorTrips.Add(cur.Index);
            try
            {
                foreach (var step in DoMop(mess)) yield return step;
                bool first = R; int failed = first ? 0 : 1; float began = Now;
                // With the mop in hand the next spot is cheap; dishes still come first.
                for (int more = 0; more < 9 && failed < 3 && HoldsMop() && !PlatesUrgent(); more++)
                {
                    Snapshot(); if (DishWorkReady() && Now - began > 12f) break;
                    var next = FindMess(true); if (next == Entity.Null) break;
                    string other = "mess:" + next.Index; Claim(other);
                    try { foreach (var step in DoMop(next)) yield return step; } finally { Release(other); }
                    if (R) first = true; else failed++;
                }
                if (HoldsMop()) Log("FLOOR round over");
                R = first;
            }
            finally { Release(key); dishwasherFloorTrips.Remove(cur.Index); }
        }
    }
}
