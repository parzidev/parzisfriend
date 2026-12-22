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
            R = MyHeld() == Entity.Null;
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
                if (order.Group == Entity.Null) continue;
                reliefTrips.Add(cur.Index);
                try
                {
                    Log("relief start group=" + group.Key.Index + " pending=" + pending.Count);
                    foreach (var step in ServeOpenMeal(order)) yield return step;
                }
                finally
                {
                    reliefTrips.Remove(cur.Index);
                    if (MyHeld() == Entity.Null) heldMealGroups.Remove(cur.Index);
                }
                yield break;
            }
        }
    }
}
