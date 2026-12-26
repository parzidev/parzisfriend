using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        readonly HashSet<int> reliefTrips = new HashSet<int>();
        bool ReliefServing => IsLearningDishwasher && (reliefTrips.Contains(cur.Index)
            || (MyHeld() != Entity.Null && !dirtyIds.Contains(ItemId(MyHeld()))
                && heldMealGroups.ContainsKey(cur.Index)));
        string MealTargetClaim(Entity target) => "meal-target:" + target.Index + ":" + target.Version;

        bool ReadyStockForGroup(Entity item, Entity group) => !ClaimedByOther(MealStockClaim(item))
            || (claims.TryGetValue(MealStockClaim(item), out var claim)
                && heldMealGroups.TryGetValue(claim.agent, out var target) && target == group);

        // Count physical plates already committed by other carriers, including a pickup in progress.
        bool MealDemandAvailable(Order order)
        {
            if (!ReliefServing && reliefTrips.Count == 0 && !agents.Any(a => a != cur
                && a.Role == BotRole.Dishwasher && heldMealGroups.ContainsKey(a.Index))) return true;
            int needed = OpenMeals().Count(o => SameMealOrder(o, order));
            var committed = new HashSet<Entity>(agents.Where(a => a != cur && !a.RemoveMe && a.Me != Entity.Null)
                .Where(a => heldMealGroups.TryGetValue(a.Index, out var group) && group == order.Group)
                .Select(a => HeldBy(a.Me)).Where(e => e != Entity.Null && MealMatches(order, e)));
            foreach (var a in Appls.Where(a => a.HasHolder && !a.IsTable))
            {
                var item = HeldBy(a.E);
                if (item != Entity.Null && ClaimedByOther(MealStockClaim(item)) && MealMatches(order, item))
                    committed.Add(item);
            }
            return needed > committed.Count;
        }

        IEnumerable<int> DropServiceMeal(Order order, Appl table, Entity item)
        {
            R = false;
            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    body.Grab = false;
                    body.MoveWorld = UnityEngine.Vector2.zero;
                    yield return 0;
                    if (MyHeld() != item || !EntityManager.Exists(table.E) || HeldBy(table.E) != Entity.Null
                        || !TacoTableFor(table, order.Group) || !MealStillOpen(order)
                        || !MealMatches(order, item) || HoldTableMeal(order)) break;
                    if (attempt > 0 || !ServiceContact(table.E) || !FaceMatches(table.E))
                    {
                        foreach (var step in Go(table.E, timeout: 1.2f)) yield return step;
                        if (!R) break;
                    }
                    // The game picks the drop target after movement. A waiter still sliding between two
                    // tables can release the plate onto the neighbour, so stand still on the right aim first.
                    var stood = MyPos;
                    for (int frame = 0, steady = 0; frame < 20 && steady < 3 && MyHeld() == item; frame++)
                    {
                        body.Grab = false;
                        body.MoveWorld = FaceMatches(table.E) ? UnityEngine.Vector2.zero : ContactDirection(table.E) * .5f;
                        yield return 0;
                        steady = (MyPos - stood).sqrMagnitude < .0004f && FaceMatches(table.E) ? steady + 1 : 0;
                        stood = MyPos;
                    }
                    // Stop on the first hand/holder change: another press could retrieve the served plate.
                    for (int frame = 0; frame < 3; frame++)
                    {
                        if (MyHeld() != item || !EntityManager.Exists(table.E) || HeldBy(table.E) != Entity.Null
                            || !TacoTableFor(table, order.Group) || !MealStillOpen(order)
                            || !MealMatches(order, item) || !ServiceContact(table.E) || !FaceMatches(table.E)) break;
                        body.MoveWorld = ContactDirection(table.E);
                        body.Grab = true;
                        yield return 0;
                    }
                    body.Grab = false;
                    body.MoveWorld = UnityEngine.Vector2.zero;
                    for (int frame = 0; frame < 6 && MyHeld() == item; frame++) yield return 0;
                    if (MyHeld() != item) break;
                }
            }
            finally { body.Grab = false; body.MoveWorld = UnityEngine.Vector2.zero; }
            if (MyHeld() == Entity.Null && HeldBy(table.E) != item)
                foreach (var step in TakeBackMisplacedMeal(table, item)) yield return step;
            R = MyHeld() == Entity.Null;
        }

        // A plate that landed on a table nobody ordered it for is picked up again at once.
        IEnumerable<int> TakeBackMisplacedMeal(Appl intended, Entity item)
        {
            for (int frame = 0; frame < 3; frame++) yield return 0;
            Snapshot();
            var wrong = EntityManager.Exists(item)
                ? Appls.FirstOrDefault(a => a.IsTable && a.E != intended.E && HeldBy(a.E) == item) : null;
            if (wrong == null || OpenMeals().Any(o => TacoTableFor(wrong, o.Group) && MealMatches(o, item))) yield break;
            Log("serve misplaced item=" + item.Index + " intended=" + intended.E.Index + " landed=" + wrong.E.Index + " at=" + MyPos.ToString("F1"));
            foreach (var step in Go(wrong.E, timeout: 2f)) yield return step;
            if (R && MyHeld() == Entity.Null && HeldBy(wrong.E) == item)
                foreach (var step in Grab(wrong.E)) yield return step;
            Log("serve take back item=" + item.Index + " ok=" + (MyHeld() == item));
        }

        // A waiter with free hands that stands nearer takes the plate itself. It gets a few seconds for that;
        // after them the helper goes, so that a stuck waiter never leaves a table without its meal.
        readonly Dictionary<Entity, float> leftToWaiter = new Dictionary<Entity, float>();
        bool WaiterTakes(Order order)
        {
            var passes = MealSources(order, new HashSet<Entity>()).Where(ReachableMealPass).ToList();
            if (passes.Count == 0) return false;
            var goals = new HashSet<UnityEngine.Vector2Int>(passes.SelectMany(p => nav.StandingCells(p.Pos)));
            int Steps(UnityEngine.Vector3 from) => nav.ServicePath(from, goals, false, occupiedSeats)?.Count ?? -1;
            int waiter = agents.Where(a => !a.RemoveMe && a.Role == BotRole.Server && HasInteractionPosition(a.Me) && HeldBy(a.Me) == Entity.Null)
                .Select(a => Steps(PosOf(a.Me))).Where(n => n >= 0).DefaultIfEmpty(-1).Min();
            if (!leftToWaiter.TryGetValue(order.Group, out float since)) since = Now;
            if (!WayRules.WaiterFirst(waiter, Steps(MyPos), Now - since)) return false;
            leftToWaiter[order.Group] = since; return true;
        }

        // Only after the normal dish cycle finds no work. Never prompt a new order or change roles.
        IEnumerable<int> ReliefService()
        {
            R = false;
            if (!IsLearningDishwasher || MyHeld() != Entity.Null || CurrentTool() != Entity.Null
                || HasDeferredDishCollection || !ServerOnDuty()) yield break;
            Snapshot();
            var meals = OpenMeals();
            foreach (var group in meals.GroupBy(o => o.Group))
            {
                if (!EntityManager.HasComponent<CWaitingForItem>(group.Key)
                    || System.Math.Max(EntityManager.GetBuffer<CWaitingForItem>(group.Key).Length,
                        mealTimingTurns.TryGetValue(group.Key, out var turn) ? turn.InitialSeats : 0) < 2) continue;
                var pending = group.ToList();
                if (!MealInProgress(group.Key) && ReadyTableMeals(pending) < pending.Count) continue;
                if (!agents.Any(a => !a.RemoveMe && a.Role == BotRole.Server && a.Me != Entity.Null
                    && heldMealGroups.TryGetValue(a.Index, out var target) && target == group.Key)
                    && !MealInProgress(group.Key)) continue;
                var order = pending.FirstOrDefault(o => MealDemandAvailable(o)
                    && MealSources(o, new HashSet<Entity>()).Any(ReachableMealPass));
                if (order.Group == Entity.Null || WaiterTakes(order)) continue;
                reliefTrips.Add(cur.Index);
                try
                {
                    Log("relief start group=" + group.Key.Index + " pending=" + pending.Count);
                    float look = Now + .5f;
                    foreach (var step in ServeOpenMeal(order))
                    {
                        if (Now >= look && MyHeld() == Entity.Null)
                        {
                            look = Now + .5f;
                            if (WaiterTakes(order)) { Log("relief left to the waiter group=" + group.Key.Index); R = false; break; }
                        }
                        yield return step;
                    }
                }
                finally
                {
                    reliefTrips.Remove(cur.Index); body.MoveWorld = UnityEngine.Vector2.zero; body.Grab = false;
                    if (MyHeld() == Entity.Null) heldMealGroups.Remove(cur.Index);
                }
                yield break;
            }
        }
    }
}
