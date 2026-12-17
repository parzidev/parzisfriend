using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        // Use Cook rank, not player/bot index: a Server between cooks has no slot.
        bool OwnsAutomaticMeal(int menuItem)
        {
            if (cur == null || cur.Role != BotRole.Cook || cur.Spec.Make.Count > 0
                || cfg.Make.Count > 0 || menuItem == TacoPrep.Individual) return true;
            var cooks = agents.Where(a => !a.RemoveMe && a.Role == BotRole.Cook
                && a.Spec.Make.Count == 0 && a.Me != Entity.Null && EntityManager.Exists(a.Me))
                .OrderBy(a => a.Index).ToList();
            if (cooks.Count <= 1) return true;
            var menu = MenuItems().Where(id => id != TacoPrep.Individual).Distinct().OrderBy(id => id).ToList();
            // Coffee derivatives share a station when another course is present.
            // With a coffee-only menu, retain distribution across individual drinks.
            if (!menu.Contains(menuItem)) return true;
            var coffeeMenu = menu.Where(IsCoffeeMenuItem).ToList();
            int slot;
            if (coffeeMenu.Count > 0 && coffeeMenu.Count < menu.Count)
                slot = coffeeMenu.Contains(menuItem) ? 0 : 1 + menu.Where(id => !coffeeMenu.Contains(id)).ToList().IndexOf(menuItem);
            else slot = menu.IndexOf(menuItem);
            return slot < 0 || cooks[slot % cooks.Count] == cur;
        }

        static bool IsCoffeeMenuItem(int item) => item == -1293050650
            || item == -1388933833 || item == 184647209;

        string AutomaticMealClaim(int menuItem) => "automatic-meal:" + menuItem;

        bool MealMatches(Order order, Entity item)
        {
            if (item == Entity.Null || !EntityManager.Exists(item) || !EntityManager.HasComponent<CItem>(item)) return false;
            var value = EntityManager.GetComponentData<CItem>(item);
            if (value.ID != order.ItemId) return false;
            if (FrozenRecipe.IsFrozen(order.ItemId))
                return (order.Sides == null || order.Sides.Count == 0)
                    && FrozenRecipe.TryParts(order.ItemId, order.Comps, order.ExtraId, out var parts)
                    && FrozenRecipe.Same(FrozenComponents(item), parts);
            return MealMatch.Same(TacoComponents(item).Where(x => x != order.ItemId),
                MealMatch.Required(order.Comps, order.ExtraId, order.Sides));
        }

        Entity MealGroup(Order order)
        {
            if (EntityManager.Exists(order.Group) && EntityManager.HasComponent<CWaitingForItem>(order.Group)) return order.Group;
            using (var q = EntityManager.CreateEntityQuery(typeof(CWaitingForItem), typeof(CHasItemCollectionIndicator)))
            using (var groups = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach (var group in groups)
                    if (EntityManager.GetComponentData<CHasItemCollectionIndicator>(group).Indicator == order.Group) return group;
            return Entity.Null;
        }

        List<Order> OpenMeals()
        {
            var result = new List<Order>();
            // Indicators may show one representative drink for several waiting customers.
            // Count the live waiting buffer once per group, never the display entities.
            var displays = PendingOrders().Where(o => o.ItemId != TacoPrep.Individual)
                .Select(o => new { Order = o, Group = MealGroup(o) })
                .Where(x => x.Group != Entity.Null).GroupBy(x => x.Group);
            foreach (var displayGroup in displays)
            {
                var group = displayGroup.Key;
                if (EntityManager.HasComponent<CGroupReadyToOrder>(group)
                    || EntityManager.HasComponent<CGroupChoosingOrder>(group) || EntityManager.HasComponent<CGroupGoingToTable>(group)) continue;
                var templates = displayGroup.Select(x => x.Order).ToList();
                var used = new HashSet<int>();
                var waiting = EntityManager.GetBuffer<CWaitingForItem>(group);
                for (int i = 0; i < waiting.Length; i++)
                {
                    var w = waiting[i];
                    if (w.Satisfied || w.ItemID == TacoPrep.Individual) continue;
                    var components = TacoComponents(w.Item).Where(x => x != w.ItemID).ToList();
                    var matches = Enumerable.Range(0, templates.Count).Where(n =>
                        templates[n].ItemId == w.ItemID && templates[n].ExtraId == w.Extra
                        && MealMatch.Same(components, templates[n].Comps)).ToList();
                    if (matches.Count == 0) continue;
                    int selected = matches.FindIndex(n => !used.Contains(n));
                    if (selected >= 0) selected = matches[selected];
                    else
                    {
                        // Reuse a representative only if its side requirements are unambiguous.
                        // Distinct seat sides cannot be inferred from an aggregated indicator.
                        selected = matches[0];
                        if ((templates[selected].Sides != null && templates[selected].Sides.Count > 0)
                            || matches.Any(n => !MealMatch.Same(templates[n].Sides, templates[selected].Sides))) continue;
                    }
                    used.Add(selected);
                    var order = templates[selected];
                    order.Group = group;
                    result.Add(order);
                }
            }
            return result;
        }

        bool SameMealOrder(Order a, Order b) => a.Group == b.Group && a.ItemId == b.ItemId
            && a.ExtraId == b.ExtraId && (a.TablePos - b.TablePos).sqrMagnitude < 0.01f
            && MealMatch.Same(a.Comps, b.Comps) && MealMatch.Same(a.Sides, b.Sides);

        bool MealStillOpen(Order order) => OpenMeals().Any(o => SameMealOrder(order, o));
        string MealVariant(Order order) => order.ItemId + ":" + order.ExtraId
            + ":c=" + string.Join(",", (order.Comps ?? new List<int>()).Where(x => x != 0).OrderBy(x => x))
            + ":s=" + string.Join(",", (order.Sides ?? new List<int>()).Where(x => x != 0).OrderBy(x => x));
        string MealClaim(Order order) => "meal-production:" + MealVariant(order);
        string MealStockClaim(Entity entity) => "meal-stock:" + entity.Index + ":" + entity.Version;

        IEnumerable<int> PrepareOpenMeal()
        {
            R = false;
            if (cur == null || cur.Role != BotRole.Cook) yield break;
            Snapshot();
            var orders = ServerOrderPriority(OpenMeals());
            if (MyHeld() != Entity.Null)
            {
                if (!orders.Any(o => MealMatches(o, MyHeld()))) yield break;
                var destination = Appls.FirstOrDefault(a => IsServiceCounter(a) && !IsReturnCounter(a)
                    && Reachable(a) && (!ServerOnDuty() || WaiterCanReach(a)) && HeldBy(a.E) == Entity.Null
                    && !ClaimedByOther(MealStockClaim(a.E)));
                if (destination != null) foreach (var step in PutOn(destination.E)) yield return step;
                R = true;
                yield break;
            }
            // Allocate each physical meal once; table meals already belong to their customers.
            var stock = new HashSet<Entity>(Appls.Where(a => a.HasHolder && !a.IsTable && !ServerBuffet(a))
                .Select(a => HeldBy(a.E)).Where(e => e != Entity.Null));
            foreach (var agent in agents.Where(a => !a.RemoveMe && a.Me != Entity.Null))
            {
                var held = HeldBy(agent.Me);
                if (held != Entity.Null) stock.Add(held);
            }
            var plan = new PortionPlan<string>();
            foreach (var order in orders) plan.Demand(MealVariant(order));
            // Allocate in service priority order; a physical item covers one demand only.
            var allocated = new Dictionary<int, Entity>();
            for (int i = 0; i < orders.Count; i++)
            {
                var ready = stock.FirstOrDefault(e => MealMatches(orders[i], e));
                if (ready == Entity.Null) continue;
                stock.Remove(ready);
                allocated[i] = ready;
                plan.Supply(MealVariant(orders[i]));
            }
            for (int orderIndex = 0; orderIndex < orders.Count; orderIndex++)
            {
                var order = orders[orderIndex];
                if (!OwnsAutomaticMeal(order.ItemId)) continue;
                Entity ready;
                allocated.TryGetValue(orderIndex, out ready);
                if (ready == Entity.Null && plan.Missing(MealVariant(order)) == 0) continue;
                Appl readySource = null;
                if (ready != Entity.Null)
                {
                    readySource = Appls.FirstOrDefault(a => HeldBy(a.E) == ready);
                    if (readySource == null || (!ServerOnDuty() && IsStash(readySource))
                        || (IsServiceCounter(readySource) && (!ServerOnDuty() || WaiterCanReach(readySource)))
                        || !Reachable(readySource) || Reserved.Contains(readySource.E)) continue;
                }
                var key = MealClaim(order);
                string automaticKey = AutomaticMealClaim(order.ItemId);
                if (ClaimedByOther(key) || ClaimedByOther(automaticKey)) continue;
                var pass = Appls.Where(a => IsServiceCounter(a) && !IsReturnCounter(a) && Reachable(a)
                    && (!ServerOnDuty() || WaiterCanReach(a)) && HeldBy(a.E) == Entity.Null && !Reserved.Contains(a.E)
                    && !ClaimedByOther(MealStockClaim(a.E))).OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
                if (pass == null && !ServerOnDuty())
                    pass = Appls.FirstOrDefault(a => IsStash(a) && !ServerBuffet(a) && !a.IsTable
                        && Reachable(a) && HeldBy(a.E) == Entity.Null && !Reserved.Contains(a.E)
                        && !ClaimedByOther(MealStockClaim(a.E)));
                if (pass == null) { R = true; yield break; }
                // A cup counted for one customer must stay available to the waiter.
                // Hide allocated meals only while the solver selects ingredients.
                Node root = null;
                if (readySource == null)
                {
                    var assigned = new HashSet<Entity>(allocated.Values);
                    var excluded = new List<Entity>();
                    try
                    {
                        foreach (var a in Appls)
                            if (a.HasHolder && assigned.Contains(HeldBy(a.E)) && Reserved.Add(a.E))
                                excluded.Add(a.E);
                        root = PlanOrder(order);
                    }
                    finally
                    {
                        foreach (var holder in excluded) Reserved.Remove(holder);
                    }
                }
                if (root == null && readySource == null) continue;
                Claim(key); Claim(automaticKey); Claim(MealStockClaim(pass.E));
                Reserved.Add(pass.E);
                try
                {
                    if (!MealStillOpen(order)) continue;
                    // ExecHand can reuse prepared products on appliances through PlanOrder's pickups.
                    var pickups = new HashSet<Entity>(); if (root != null) CollectPickups(root, pickups);
                    foreach (var e in pickups) Reserved.Add(e);
                    if (readySource != null)
                    {
                        if (ClaimedByOther(MealStockClaim(ready))) continue;
                        Claim(MealStockClaim(ready));
                        try
                        {
                            foreach (var step in Go(readySource.E)) yield return step;
                            if (!R || HeldBy(readySource.E) != ready || !MealStillOpen(order)) continue;
                            foreach (var step in Grab(readySource.E)) yield return step;
                        }
                        finally { Release(MealStockClaim(ready)); }
                    }
                    else foreach (var step in ExecHand(root, 0)) yield return step;
                    if (!R || !MealMatches(order, MyHeld())) { R = true; yield break; }
                    if (readySource == null && root.Kind != NK.Pickup) RecordServiceWork("made", MyHeld(), pass.E);
                    foreach (var step in Go(pass.E)) yield return step;
                    if (R && HeldBy(pass.E) == Entity.Null && MealStillOpen(order) && MealMatches(order, MyHeld()))
                        foreach (var step in Grab(pass.E)) yield return step;
                    R = true;
                    yield break;
                }
                finally
                {
                    Reserved.Clear(); Release(key); Release(automaticKey); Release(MealStockClaim(pass.E));
                }
            }
            R = false;
        }

        IEnumerable<int> ServeOpenMeal(Order shown)
        {
            R = false;
            if (cur == null || cur.Role != BotRole.Server || shown.ItemId == TacoPrep.Individual) yield break;
            var order = shown;
            order.Group = MealGroup(shown);
            R = true;
            if (order.Group == Entity.Null || !MealStillOpen(order)) { failUntil[order.Key] = Now + 1f; yield break; }
            Snapshot();
            var source = Appls.Where(a => !a.IsTable && !ServerBuffet(a) && a.HasHolder
                && HasInteractionPosition(a.E) && ServerPath(a, false) != null
                && MealMatches(order, HeldBy(a.E)) && !ClaimedByOther(MealStockClaim(HeldBy(a.E))))
                .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
            var held = MyHeld();
            if (!MealMatches(order, held) && source == null)
            {
                R = CookOnDuty();
                if (R) failUntil[order.Key] = Now + 1f;
                yield break;
            }
            var item = MealMatches(order, held) ? held : HeldBy(source.E);
            var key = MealStockClaim(item);
            if (ClaimedByOther(key)) { failUntil[order.Key] = Now + 1f; yield break; }
            Claim(key);
            try
            {
                if (held != item)
                {
                    if (held != Entity.Null) yield break;
                    foreach (var step in Go(source.E)) yield return step;
                    if (!R || HeldBy(source.E) != item || !MealStillOpen(order)) yield break;
                    foreach (var step in Grab(source.E)) yield return step;
                }
                if (MyHeld() != item || !MealMatches(order, item) || !MealStillOpen(order)) yield break;
                foreach (var step in DeliverHeldMeal(order)) yield return step;
            }
            finally { Release(key); failUntil[order.Key] = Now + 0.75f; R = true; }
        }
        // All and Server share the same final live validation. Grab does not walk.
        IEnumerable<int> DeliverHeldMeal(Order shown)
        {
            R = false;
            var order = shown;
            order.Group = MealGroup(shown);
            if (order.Group == Entity.Null || !MealStillOpen(order) || !MealMatches(order, MyHeld())) yield break;
            Snapshot();
            var table = Appls.Where(a => a.HasHolder && TacoTableFor(a, order.Group)
                && HeldBy(a.E) == Entity.Null && HasInteractionPosition(a.E))
                .OrderBy(a => (a.Pos - order.TablePos).sqrMagnitude).FirstOrDefault();
            if (table == null) yield break;
            foreach (var step in Go(table.E)) yield return step;
            if (!R || !EntityManager.Exists(table.E) || HeldBy(table.E) != Entity.Null || !TacoTableFor(table, order.Group)
                || !MealStillOpen(order) || !MealMatches(order, MyHeld())) { R = false; yield break; }
            var item = MyHeld();
            foreach (var step in Grab(table.E)) yield return step;
            R = MyHeld() == Entity.Null && item != Entity.Null;
            if (R) RecordServiceWork("served", item, table.E);
        }
    }
}
