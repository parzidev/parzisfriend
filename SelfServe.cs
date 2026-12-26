using System.Collections.Generic;
using System.Linq;
using Kitchen;
using KitchenData;
using Unity.Entities;

namespace ChefBot
{
    // A dish that is itself a portion of a pot or tray needs no plating. The cook puts the whole pot on the pass and
    // goes on cooking; the waiter takes the portions out of it. Which dishes these are comes from the game's own data.
    public partial class ChefBotSystem
    {
        static bool NoPlating(Order o) => HelpRules.NoPlating(o.ItemId, o.ExtraId, o.Comps, o.Sides);
        bool PortionsOf(int bulk, int portion) => Data.TryGet<Item>(bulk, out var item) && item.SplitCount > 1 && item.SplitSubItem != null && item.SplitSubItem.ID == portion;
        bool ServesItself(int bulk) => Data.TryGet<Item>(bulk, out var item) && item.SplitCount > 1 && item.SplitSubItem != null && MenuItems().Contains(item.SplitSubItem.ID);
        bool WaiterPass(Appl a) => IsServiceCounter(a) && !IsReturnCounter(a) && WaiterCanReach(a);
        int PortionsLeft(Entity pot) => pot != Entity.Null && EntityManager.Exists(pot) && EntityManager.HasComponent<CSplittableItem>(pot)
            ? EntityManager.GetComponentData<CSplittableItem>(pot).RemainingCount : 0;
        List<Appl> PotsOnPass(int portion) => !ServerOnDuty() ? new List<Appl>() : Appls.Where(a => a.HasHolder && !a.IsTable && PortionsOf(a.HeldId, portion)
            && PortionsLeft(HeldBy(a.E)) > 0 && AheadAt(a.E) == null && !OnFire(a.E) && WaiterPass(a)).ToList();
        // One pass stays free for plates, unless guests are waiting for just this: then the pot sets passes free.
        Appl PortionPass(int bulk)
        {
            if (!ServerOnDuty()) return null;
            var free = Appls.Where(a => HeldBy(a.E) == Entity.Null && !Reserved.Contains(a.E) && !ClaimedByOther(MealStockClaim(a.E)) && Reachable(a) && WaiterPass(a)).ToList();
            bool asked = Data.TryGet<Item>(bulk, out var food) && food.SplitSubItem != null && OrdersWant(food.SplitSubItem.ID);
            return !HelpRules.PotMayTake(free.Count, asked) ? null : free.OrderBy(a => (a.Pos - MyPos).sqrMagnitude).First();
        }
        // Portions in a pot on the pass count like finished plates.
        int PortionsReady(List<Order> orders, int plated, System.Func<List<Order>, int> plates)
        {
            int ready = plated;
            foreach (var dish in orders.Where(NoPlating).GroupBy(o => o.ItemId))
            {
                int left = PotsOnPass(dish.Key).Sum(a => PortionsLeft(HeldBy(a.E))); if (left == 0) continue;
                ready += HelpRules.FromPot(dish.Count(), plates(dish.ToList()), left);
            }
            return ready;
        }

        /// <summary>The waiter takes a portion itself and brings it to the table. R = the time went into that.</summary>
        IEnumerable<int> SelfServe()
        {
            R = false;
            if (!IsServer || MyHeld() != Entity.Null || CurrentTool() != Entity.Null) yield break;
            Snapshot(); var started = StartedMealGroup();
            foreach (var order in ServiceMeals())
            {
                if ((started != Entity.Null && order.Group != started) || ClaimedByOther(OrderKeyOf(order))
                    || (failUntil.TryGetValue(order.Key, out float until) && Now < until) || !HasServingSpace(order.Group)) continue;
                if (MealSources(order, new HashSet<Entity>()).Any()) yield break;   // a finished plate goes first, the usual way
                if (!NoPlating(order)) continue;
                var pot = PotsOnPass(order.ItemId).Where(a => ServerPath(a, false) != null).OrderBy(a => ServerPath(a, false).Count).FirstOrDefault();
                if (pot == null || HoldTableMeal(order)) continue;
                string key = OrderKeyOf(order); Claim(key); heldMealGroups[cur.Index] = order.Group;
                try
                {
                    float began = Now; int bulk = pot.HeldId;
                    Status = "Taking " + Dump.Name(order.ItemId);
                    foreach (var step in TakePortion(pot.E, bulk, order.ItemId)) yield return step;
                    Log("SELF " + Dump.Name(order.ItemId) + " table=" + order.Group.Index + " taken=" + R + " seconds=" + (Now - began).ToString("F1") + " left=" + PortionsLeft(HeldBy(pot.E)));
                    if (!R) { failUntil[order.Key] = Now + 1.5f; R = true; yield break; }
                    if (MealStillOpen(order)) foreach (var step in DeliverHeldMeal(order)) yield return step;
                    R = true; yield break;
                }
                finally { Release(key); if (MyHeld() == Entity.Null) heldMealGroups.Remove(cur.Index); }
            }
            R = false;
        }
    }
}
