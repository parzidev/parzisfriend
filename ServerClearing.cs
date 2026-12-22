using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        Entity DishTableSet(Appl a) => EntityManager.HasComponent<CPartOfTableSet>(a.E)
            ? EntityManager.GetComponentData<CPartOfTableSet>(a.E).TableSet : a.E;

        int TableDishCount(Appl table)
        {
            var set = DishTableSet(table);
            return Appls.Where(a => a.IsTable && DishTableSet(a) == set).Sum(DishesOnTable);
        }

        bool HasServingSpace(Entity group) => Appls.Any(a => a.HasHolder && TacoTableFor(a, group)
            && HeldBy(a.E) == Entity.Null && HasInteractionPosition(a.E) && ServerPath(a, false) != null);

        bool DirtyBlocksMeal(Entity group) => !HasServingSpace(group)
            && Appls.Any(a => TacoTableFor(a, group) && dirtyIds.Contains(HeldIdOf(a.E)));

        // Prefer opening a slot for a pending delivery, then finishing one table
        // before starting another. Never take a plate without a usable destination.
        Appl ClearTarget(out bool blockedMeal)
        {
            blockedMeal = false;
            if (MyHeld() != Entity.Null) return null;
            var added = serverWashTrips.Add(cur.Index);
            try
            {
                var tables = WaiterRank(Appls.Where(a => a.IsTable && LiveDishSource(a.E)
                    && DishAvailable(a) && DishDestination(a))
                    ).OrderBy(TableDishCount).ToList();
                if (tables.Count == 0) return null;
                foreach (var order in ServerOrderPriority(OpenMeals()))
                {
                    if (ServerCritical(order.Group) && HasServingSpace(order.Group)
                        && Appls.Any(a => a.HasHolder && !a.IsTable && !ServerBuffet(a)
                            && MealMatches(order, HeldBy(a.E)) && ServerPath(a, false) != null))
                        return tables[0]; // the urgent service mask takes priority
                    if (!DirtyBlocksMeal(order.Group)) continue;
                    var table = tables.FirstOrDefault(a => TacoTableFor(a, order.Group));
                    if (table == null) continue;
                    blockedMeal = true;
                    return table;
                }
                return tables[0];
            }
            finally { if (added) serverWashTrips.Remove(cur.Index); }
        }

        IEnumerable<int> ClearForService(DutyTurn turn)
        {
            R = false;
            var table = AppOf(turn.Table);
            if (table == null || !ServerOwnsWashing || !DishAvailable(table)
                || !LiveDishSource(table.E) || !DishDestination(table)) yield break;
            string key = "wash:" + table.E.Index;
            Claim(key);
            try
            {
                DishDecision("collect", new[] { "table" });
                Status = "Clearing table";
                foreach (var step in WaiterGo(table)) yield return step;
                Snapshot();
                table = AppOf(turn.Table);
                if (!R || table == null || !ServerOwnsWashing || MyHeld() != Entity.Null
                    || !LiveDishSource(table.E) || !DishDestination(table)) { R = false; yield break; }
                int before = TableDishCount(table);
                foreach (var step in Grab(table.E)) yield return step;
                R = dirtyIds.Contains(ItemId(MyHeld()));
                if (!R) yield break;
                if (EntityManager.Exists(table.E))
                {
                    int left = TableDishCount(table);
                    turn.Succeeded = left < before;
                    turn.Freed = turn.Succeeded && left == 0 && Appls.Where(a => a.IsTable
                        && DishTableSet(a) == DishTableSet(table)).All(a => HeldBy(a.E) == Entity.Null);
                    Log("CLEAR table=" + table.E.Index + " before=" + before + " left=" + left
                        + " blockedMeal=" + turn.BlockedMeal + " queue=" + turn.Queue);
                }
                DishCollected(table, before);
                RecordServiceWork("collected", MyHeld(), table.E);
            }
            finally { Release(key); }
            Status = "Washing plates";
            foreach (var step in DoWash(Entity.Null, true)) yield return step;
        }

        // A new dirty plate may appear while the waiter is carrying the next meal.
        // Reserve a genuine pass for it so service can resume after clearing.
        IEnumerable<int> ParkBlockedMeal(Order order)
        {
            R = false;
            var pass = WaiterRank(Appls.Where(a => a.HasHolder && IsServiceCounter(a)
                && HeldBy(a.E) == Entity.Null && !Reserved.Contains(a.E)
                && !ClaimedByOther(MealStockClaim(a.E)) && ServerPath(a, false) != null)
                ).OrderBy(a => IsReturnCounter(a)).FirstOrDefault();
            if (pass == null) yield break;
            var item = MyHeld();
            string key = MealStockClaim(pass.E);
            Claim(key);
            try
            {
                foreach (var step in WaiterGo(pass)) yield return step;
                if (!R || MyHeld() != item || !EntityManager.Exists(pass.E) || HeldBy(pass.E) != Entity.Null
                    || !MealStillOpen(order) || !DirtyBlocksMeal(order.Group)) { R = false; yield break; }
                foreach (var step in Grab(pass.E)) yield return step;
                R = MyHeld() == Entity.Null && HeldBy(pass.E) == item;
                if (R) heldMealGroups.Remove(cur.Index);
            }
            finally { Release(key); }
        }
    }
}
