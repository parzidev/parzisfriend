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
            if (slot < 0 || cooks[slot % cooks.Count] == cur) return true;
            // Its own cook is busy with another dish while guests wait for this one: whoever is free may take it.
            return historyDay && !ClaimedByOther(AutomaticMealClaim(menuItem)) && OpenMeals().Any(o => o.ItemId == menuItem)
                && menu.Any(d => d != menuItem && ClaimedByOther(AutomaticMealClaim(d)));
        }

        static bool IsCoffeeMenuItem(int item) => item == -1293050650
            || item == -1388933833 || item == 184647209;

        string AutomaticMealClaim(int menuItem) => "automatic-meal:" + menuItem;

        bool MealMatches(Order order, Entity item)
        {
            if (item == Entity.Null || !EntityManager.Exists(item) || !EntityManager.HasComponent<CItem>(item)) return false;
            var value = EntityManager.GetComponentData<CItem>(item);
            if (value.ID != order.ItemId)
                return (order.Sides == null || order.Sides.Count == 0) && Data.TryGet<KitchenData.Item>(order.ItemId, out var flavour)
                    && flavour.SatisfiedBy != null && flavour.SatisfiedBy.Any(i => i.ID == value.ID)
                    && (flavour.NeedsIngredients ?? new List<KitchenData.Item>()).All(i => FrozenComponents(item).Contains(i.ID));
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
                var waiting = EntityManager.GetBuffer<CWaitingForItem>(group);
                for (int i = 0; i < waiting.Length; i++)
                {
                    var w = waiting[i];
                    if (w.Satisfied || w.IsSide || w.ItemID == TacoPrep.Individual) continue;
                    var components = TacoComponents(w.Item).Where(x => x != w.ItemID).ToList();
                    var matches = Enumerable.Range(0, templates.Count).Where(n =>
                        templates[n].ItemId == w.ItemID && templates[n].ExtraId == w.Extra
                        && MealMatch.Same(components, templates[n].Comps)).ToList();
                    if (matches.Count == 0) continue;
                    var order = templates[matches[0]];
                    // The indicator can aggregate identical mains and omit seat-side links.
                    // The live buffer identifies exactly which member requested each side.
                    order.Sides = MealMatch.SeatSides(Enumerable.Range(0, waiting.Length).Select(n => waiting[n]),
                        w.MemberIndex, entry => entry.MemberIndex, entry => entry.IsSide,
                        entry => entry.Satisfied, entry => entry.ItemID);
                    order.Group = group;
                    result.Add(order);
                }
            }
            return result;
        }

        // Display representatives can move after another seat is served. Position is
        // a delivery hint, not demand identity; live group and recipe remain exact.
        bool SameMealOrder(Order a, Order b) => MealMatch.SameOrder(
            a.Group, a.ItemId, a.ExtraId, a.Comps, a.Sides,
            b.Group, b.ItemId, b.ExtraId, b.Comps, b.Sides);

        bool MealStillOpen(Order order) => OpenMeals().Any(o => SameMealOrder(order, o));
        string MealVariant(Order order) => order.ItemId + ":" + order.ExtraId
            + ":c=" + string.Join(",", (order.Comps ?? new List<int>()).Where(x => x != 0).OrderBy(x => x))
            + ":s=" + string.Join(",", (order.Sides ?? new List<int>()).Where(x => x != 0).OrderBy(x => x));
        string MealClaim(Order order) => "meal-production:" + MealVariant(order);
        string MealStockClaim(Entity entity) => "meal-stock:" + entity.Index + ":" + entity.Version;

        // Allocate each physical meal once, in service order; table meals already belong to their customers.
        Dictionary<int, Entity> ReadyMeals(List<Order> orders)
        {
            var stock = new HashSet<Entity>(Appls.Where(a => a.HasHolder && !a.IsTable && !ServerBuffet(a))
                .Select(a => HeldBy(a.E)).Where(e => e != Entity.Null));
            foreach (var agent in agents.Where(a => !a.RemoveMe && a.Me != Entity.Null))
            {
                var held = HeldBy(agent.Me);
                if (held != Entity.Null) stock.Add(held);
            }
            var allocated = new Dictionary<int, Entity>();
            for (int i = 0; i < orders.Count; i++)
            {
                var ready = stock.FirstOrDefault(e => MealMatches(orders[i], e));
                if (ready == Entity.Null) continue;
                stock.Remove(ready); allocated[i] = ready;
            }
            // What is left in a pot on the pass is served from there.
            var left = new Dictionary<Entity, int>();
            for (int i = 0; i < orders.Count; i++)
            {
                if (allocated.ContainsKey(i) || !NoPlating(orders[i])) continue;
                foreach (var pot in PotsOnPass(orders[i].ItemId).Select(a => HeldBy(a.E)))
                {
                    if (!left.TryGetValue(pot, out int n)) n = PortionsLeft(pot);
                    if (n <= 0) continue;
                    left[pot] = n - 1; allocated[i] = pot; break;
                }
            }
            return allocated;
        }

        IEnumerable<int> PrepareOpenMeal()
        {
            R = false;
            if (cur == null || cur.Role != BotRole.Cook) yield break;
            Snapshot();
            foreach (var step in TryParallelHobs(false)) yield return step;
            if (R) yield break;
            var orders = ServiceMeals();
            if (MyHeld() != Entity.Null)
            {
                prepTrials.Remove(cur.Index);
                if (!orders.Any(o => MealMatches(o, MyHeld()))) yield break;
                var destination = Appls.FirstOrDefault(a => IsServiceCounter(a) && !IsReturnCounter(a)
                    && Reachable(a) && (!ServerOnDuty() || WaiterCanReach(a)) && HeldBy(a.E) == Entity.Null
                    && !ClaimedByOther(MealStockClaim(a.E)));
                if (destination != null) foreach (var step in PutOn(destination.E)) yield return step;
                R = true;
                yield break;
            }
            var allocated = ReadyMeals(orders); var plan = new PortionPlan<string>();
            foreach (var order in orders) plan.Demand(MealVariant(order));
            foreach (int i in allocated.Keys) plan.Supply(MealVariant(orders[i]));
            foreach (var step in CookAhead(orders, allocated)) yield return step;
            if (R) yield break;
            var sequence = PrepSequenceOrder(orders, allocated);
            // Keep the service order between tables. Within a table, send an
            // existing plate or finish its cooked steak before fetching more raw.
            var cooked = new HashSet<int>();
            var waitingForPass = new HashSet<Entity>();
            foreach (var a in Appls)
            {
                if (!a.HasHolder || a.IsTable || a.IsProvider || Reserved.Contains(a.E)
                    || ServerBuffet(a) || IsReturnCounter(a)) continue;
                var item = HeldBy(a.E);
                if (item == Entity.Null || !Reachable(a) || ClaimedByOther(MealStockClaim(item))) continue;
                int id = ItemId(item);
                if (MeatDecision.Steak(id)) cooked.Add(id);
                else if (allocated.ContainsValue(item) && (!IsServiceCounter(a) || (ServerOnDuty() && !WaiterCanReach(a))))
                    waitingForPass.Add(item);
            }
            if (cooked.Count > 0 || waitingForPass.Count > 0
                || orders.Any(o => Appls.Any(a => PartialSteakSource(a, o))))
                sequence = sequence.GroupBy(i => orders[i].Group).SelectMany(group => group.OrderBy(i =>
                    allocated.TryGetValue(i, out var meal) ? (waitingForPass.Contains(meal) ? 0 : 2)
                    : Appls.Any(a => PartialSteakSource(a, orders[i]))
                        || (orders[i].Comps != null && orders[i].Comps.Any(cooked.Contains)) ? 1 : 2)).ToList();
            if (jobFirst >= 0) sequence = new[] { jobFirst }.Concat(sequence.Where(i => i != jobFirst)).ToList();
            foreach (int orderIndex in sequence)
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
                if (cookRetryAfter.TryGetValue(key, out float retryAfter) && Now < retryAfter) continue;
                string automaticKey = AutomaticMealClaim(order.ItemId);
                if (ClaimedByOther(key) || ClaimedByOther(automaticKey)) continue;
                var passCandidates = Appls.Where(a => IsServiceCounter(a) && !IsReturnCounter(a) && Reachable(a)
                    && (!ServerOnDuty() || WaiterCanReach(a)) && HeldBy(a.E) == Entity.Null && !Reserved.Contains(a.E)
                    && !ClaimedByOther(MealStockClaim(a.E))).ToList();
                var pass = passCandidates.OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
                if (pass == null && !ServerOnDuty())
                    pass = Appls.FirstOrDefault(a => IsStash(a) && !ServerBuffet(a) && !a.IsTable
                        && Reachable(a) && HeldBy(a.E) == Entity.Null && !Reserved.Contains(a.E)
                        && !ClaimedByOther(MealStockClaim(a.E)));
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
                // A planned pickup frees its occupied pass slot. This allows
                // plating a loose cooked steak even when every pass is full.
                if (pass == null && root != null)
                {
                    var plannedPickups = new HashSet<Entity>();
                    CollectPickups(root, plannedPickups);
                    pass = Appls.FirstOrDefault(a => plannedPickups.Contains(a.E)
                        && IsServiceCounter(a) && !IsReturnCounter(a) && Reachable(a)
                        && (!ServerOnDuty() || WaiterCanReach(a)) && !Reserved.Contains(a.E)
                        && !ClaimedByOther(MealStockClaim(a.E)));
                }
                if (pass == null) { cookRetryAfter[key] = Now + 2f; R = true; yield break; }
                // Nothing to plate: the whole pot goes to the pass, the waiter takes the portions.
                bool whole = readySource == null && root.Kind == NK.Split && root.Child != null && NoPlating(order)
                    && PortionsOf(root.Child.Item, order.ItemId) && PortionPass(root.Child.Item) != null;
                if (whole) root = root.Child;
                if (passCandidates.Count == 0) passCandidates.Add(pass);
                CookTurn cookTurn;
                pass = ChooseCookPass(passCandidates, order, orders.Count, out cookTurn);
                if (pass == null) { R = true; yield break; }
                bool handedOff = false;
                BeginPrepSequence(orders, allocated, orderIndex);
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
                            foreach (var step in CookGo(readySource.E)) yield return step;
                            if (!R || HeldBy(readySource.E) != ready || !MealStillOpen(order)) continue;
                            foreach (var step in Grab(readySource.E)) yield return step;
                        }
                        finally { Release(MealStockClaim(ready)); }
                    }
                    else
                    {
                        if (!whole) platingJobs[cur.Index] = new PlatingJob { Root = root, Order = order, Pass = pass.E };
                        foreach (var step in ExecHand(root, 0)) yield return step;
                    }
                    if (whole)
                    {
                        if (R && ItemId(MyHeld()) == root.Item && HeldBy(pass.E) == Entity.Null) foreach (var step in PutOn(pass.E)) yield return step;
                        handedOff = MyHeld() == Entity.Null && HeldIdOf(pass.E) == root.Item;
                        Log("PASS whole " + Dump.Name(root.Item) + " ok=" + handedOff + " portions=" + PortionsLeft(HeldBy(pass.E)));
                        R = true; yield break;
                    }
                    if (R && MyHeld() == Entity.Null && MealMatches(order, HeldBy(pass.E)))
                    {
                        handedOff = true;
                        RecordServiceWork("made", HeldBy(pass.E), pass.E);
                        yield break;
                    }
                    if (!R || !MealMatches(order, MyHeld())) { R = true; yield break; }
                    if (readySource == null && root.Kind != NK.Pickup) RecordServiceWork("made", MyHeld(), pass.E);
                    foreach (var step in CookGo(pass.E, CookOnwardSteps(pass, order.TablePos),
                        () => passCandidates.Where(a => HeldBy(a.E) == Entity.Null && !Reserved.Contains(a.E)
                            && !ClaimedByOther(MealStockClaim(a.E)) && Reachable(a)
                            && (!ServerOnDuty() || WaiterCanReach(a))),
                        a => CookOnwardSteps(a, order.TablePos))) yield return step;
                    if (R && HeldBy(pass.E) == Entity.Null && MealStillOpen(order) && MealMatches(order, MyHeld()))
                        foreach (var step in Grab(pass.E)) yield return step;
                    handedOff = MyHeld() == Entity.Null && MealMatches(order, HeldBy(pass.E));
                    R = true;
                    yield break;
                }
                finally
                {
                    if (handedOff) JobReward(cur.Index, .25f);
                    FinishPlating(handedOff);
                    FinishCookPass(cookTurn, handedOff);
                    if (whole) prepTrials.Remove(cur.Index); else FinishPrepSequence(order, handedOff ? HeldBy(pass.E) : Entity.Null);
                    if (!handedOff) cookRetryAfter[key] = Now + 2f;
                    Reserved.Clear(); Release(key); Release(automaticKey); Release(MealStockClaim(pass.E));
                }
            }
            prepTrials.Remove(cur.Index);
            R = false;
        }

        void FailedMealDelivery(Order order, string stage, Entity target)
        {
            R = false;
            Log("serve failed stage=" + stage + " group=" + order.Group.Index
                + " target=" + target.Index + " held=" + MyHeld().Index);
        }

        // A changed pickup is usable only against uncommitted, exact live demand.
        Order RecoverHeldMeal(Entity group)
        {
            var item = MyHeld();
            if (item == Entity.Null || ClaimedByOther(MealStockClaim(item))) return default(Order);
            var live = ServiceMeals();
            foreach (var order in live)
            {
                if (order.Group != group || !MealMatches(order, item)) continue;
                var committed = new HashSet<Entity>(agents.Where(a => a != cur && !a.RemoveMe && a.Me != Entity.Null)
                    .Where(a => heldMealGroups.TryGetValue(a.Index, out var target) && target == group)
                    .Select(a => HeldBy(a.Me)).Where(e => e != Entity.Null && MealMatches(order, e)));
                foreach (var source in Appls.Where(a => a.HasHolder && !a.IsTable))
                {
                    var plate = HeldBy(source.E);
                    if (plate != Entity.Null && ClaimedByOther(MealStockClaim(plate)) && MealMatches(order, plate))
                        committed.Add(plate);
                }
                if (MealMatch.CanRecover(true, true, HasServingSpace(group),
                    live.Count(o => SameMealOrder(o, order)), committed.Count)) return order;
            }
            return default(Order);
        }

        readonly PickupRetry<Entity> mealRetry = new PickupRetry<Entity>();

        IEnumerable<Appl> MealSources(Order order, HashSet<Entity> tried) =>
            !MealDemandAvailable(order) ? Enumerable.Empty<Appl>() : Appls.Where(a => !tried.Contains(a.E) && !a.IsTable && !ServerBuffet(a) && a.HasHolder
                && !PlatingBusy(a.E) && HasInteractionPosition(a.E) && ServerPath(a, false) != null
                && (!ReliefServing || ReachableMealPass(a))
                && MealMatches(order, HeldBy(a.E)) && !ClaimedByOther(MealStockClaim(HeldBy(a.E))));

        // Give the game a release frame between attempts. A late pickup must never
        // turn the next press into a drop back onto the counter.
        IEnumerable<int> PickServicePlate(Appl source, Entity item, Order order)
        {
            R = false;
            try
            {
                for (int attempt = 0; attempt < 2; ++attempt)
                {
                    body.Grab = false;
                    body.MoveWorld = UnityEngine.Vector2.zero;
                    // Two still frames: the game picks the target anew on the press, so nobody may still be sliding.
                    yield return 0;
                    yield return 0;
                    NoteNeighbours();
                    if (MyHeld() != Entity.Null || HeldBy(source.E) != item || !MealStillOpen(order)
                        || !HasServingSpace(order.Group) || PlatingBusy(source.E) || ClaimedByOther(MealStockClaim(item))) break;
                    if (attempt > 0 || !FaceMatches(source.E))
                    {
                        foreach (var step in WaiterGo(source)) yield return step;
                        if (!R || !MealStillOpen(order) || !HasServingSpace(order.Group)
                            || PlatingBusy(source.E) || ClaimedByOther(MealStockClaim(item))) break;
                    }
                    for (int frame = 0; frame < 3; ++frame)
                    {
                        if (!HasInteractionPosition(source.E) || !PickupRetry<Entity>.CanPress(
                            MyHeld() == Entity.Null, HeldBy(source.E) == item, AttemptTarget() == source.E,
                            ServiceContact(source.E))) break;
                        body.MoveWorld = UnityEngine.Vector2.zero;
                        body.Grab = true;
                        yield return 0;
                    }
                    body.Grab = false;
                    for (int frame = 0; frame < 5 && MyHeld() == Entity.Null && HeldBy(source.E) == item; ++frame)
                        yield return 0;
                    if (MyHeld() != Entity.Null || HeldBy(source.E) != item) break;
                    Log("serve missed counter=" + source.E.Index + " aim=" + AttemptTarget().Index + " attempt=" + (attempt+1));
                }
            }
            finally { body.Grab = false; body.MoveWorld = UnityEngine.Vector2.zero; }
            foreach (var step in PutBackMistake(source.E, item)) yield return step;
            R = MyHeld() == item;
        }

        IEnumerable<int> ServeOpenMeal(Order shown)
        {
            R = false;
            if (cur == null || (cur.Role != BotRole.Server && !ReliefServing) || shown.ItemId == TacoPrep.Individual) yield break;
            var order = shown;
            order.Group = MealGroup(shown);
            R = true;
            if (order.Group != Entity.Null && !MealStillOpen(order))
            {
                var live = OpenMeals().Where(o => o.Group == order.Group && o.ItemId == order.ItemId
                    && o.ExtraId == order.ExtraId && MealMatch.Same(o.Comps, order.Comps)).ToList();
                if (live.Count > 0) order = live[0];
            }
            if (order.Group == Entity.Null || !MealStillOpen(order)) { failUntil[order.Key] = Now + 1f; yield break; }
            Snapshot();
            var focus = StartedMealGroup();
            if (focus != Entity.Null && focus != order.Group) yield break;
            if (MyHeld() == Entity.Null && !HasServingSpace(order.Group))
            {
                if (DirtyBlocksMeal(order.Group)) SignalMeal(order.Group, MealSignal.Phase.Clear);
                Status = "Waiting for table space";
                failUntil[order.Key] = Now + .45f;
                R = true;
                yield break;
            }
            bool staging = HoldTableMeal(order);
            if (staging && !CanStageTableMeal(order))
            {
                Status = "Waiting for table meals";
                if (MyHeld() == Entity.Null)
                {
                    // Let the next selection reach other tables without treating this hold as a pickup miss.
                    foreach (var pending in PendingOrders().Where(o => MealGroup(o) == order.Group))
                        failUntil[pending.Key] = Now + .45f;
                    failUntil[shown.Key] = Now + .45f;
                }
                R = true;
                yield break;
            }
            var tried = new HashSet<Entity>();
            while (true)
            {
                var held = MyHeld();
                var item = held;
                Appl source = null;
                List<Appl> servingTables = null;
                bool recoveredPickup = false;
                if (held == Entity.Null)
                {
                    servingTables = Appls.Where(a => a.HasHolder && TacoTableFor(a, order.Group)
                        && HeldBy(a.E) == Entity.Null && HasInteractionPosition(a.E)).ToList();
                    var ranked = MealSources(order, tried).Where(a => !staging || ReachableMealPass(a))
                        .Select(a => new { Target = a, Path = WaiterPath(a, MyPos), Next = WaiterOnward(a, servingTables) })
                        .Where(a => a.Path != null && a.Next >= 0)
                        .OrderBy(a => a.Path.Count + a.Next).ThenBy(a => RouteCost(a.Target, a.Path.Count, a.Next)).Select(a => a.Target.E);
                    var next = mealRetry.Rank(cur.Index, ranked, tried, Now).FirstOrDefault();
                    if (next == Entity.Null)
                    {
                        R = tried.Count > 0 || CookOnDuty(); // Do not rebuild a plated order after a missed pickup.
                        if (R) failUntil[order.Key] = Now + 1f;
                        yield break;
                    }
                    source = AppOf(next);
                    if (source == null) { R = false; yield break; }
                    item = HeldBy(next);
                    if (tried.Count > 0) Log("serve retry group=" + order.Group.Index + " target=" + next.Index);
                }
                if (!MealMatches(order, item)) { R = false; yield break; }
                var key = MealStockClaim(item);
                if (ClaimedByOther(key)) { failUntil[order.Key] = Now + 1f; yield break; }
                heldMealGroups[cur.Index] = order.Group;
                Claim(key);
                try
                {
                    if (source != null)
                    {
                        int onward = WaiterOnward(source, servingTables);
                        if (onward < 0) { R = false; yield break; }
                        foreach (var step in WaiterGo(source, onward, () => MealSources(order, tried), servingTables))
                            yield return step;
                        bool arrived = R;
                        if (!MealStillOpen(order) || !HasServingSpace(order.Group))
                        { R = true; yield break; }
                        if (staging && !CanStageTableMeal(order)) { R = true; yield break; }
                        bool available = arrived && MealDemandAvailable(order) && !PlatingBusy(source.E) && HeldBy(source.E) == item
                            && !ClaimedByOther(key) && MealMatches(order, item);
                        if (available && MyHeld() == Entity.Null)
                            foreach (var step in PickServicePlate(source, item, order)) yield return step;
                        if (MyHeld() != item)
                        {
                            FailedMealDelivery(order, !arrived ? "source-approach" : available ? "pickup" : "changed", source.E);
                            if (MyHeld() != Entity.Null)
                            {
                                Snapshot();
                                var recovered = RecoverHeldMeal(order.Group);
                                if (recovered.Group == Entity.Null) yield break;
                                Release(key);
                                order = recovered;
                                recoveredPickup = true;
                                item = MyHeld();
                                key = MealStockClaim(item);
                                Claim(key);
                                heldMealGroups[cur.Index] = order.Group;
                                Log("serve recovered group=" + order.Group.Index + " held=" + item.Index);
                            }
                            else
                            {
                                if (!arrived || available) mealRetry.Miss(cur.Index, source.E, Now);
                                tried.Add(source.E);
                            }
                        }
                    }
                    if (MyHeld() == item)
                    {
                        if (!MealMatches(order, item) || !MealStillOpen(order)) { R = true; yield break; }
                        heldMealGroups[cur.Index] = order.Group;
                        foreach (var step in DeliverHeldMeal(order, recoveredPickup)) yield return step;
                        yield break;
                    }
                }
                finally { Release(key); if (MyHeld() == Entity.Null) heldMealGroups.Remove(cur.Index); failUntil[order.Key] = Now + 0.75f; }
                // Re-read after releasing the old plate. Another waiter may have taken it.
                Snapshot();
                if (!MealStillOpen(order) || !HasServingSpace(order.Group)) { R = true; yield break; }
            }
        }
        // All and Server share the same final live validation. Grab does not walk.
        IEnumerable<int> DeliverHeldMeal(Order shown, bool sameGroupOnly = false)
        {
            R = false;
            var order = shown;
            order.Group = MealGroup(shown);
            if (order.Group == Entity.Null || !MealStillOpen(order) || !MealMatches(order, MyHeld())) yield break;
            Snapshot();
            if (IsServer)
            {
                var best = sameGroupOnly
                    ? ServiceMeals().FirstOrDefault(o => o.Group == order.Group && MealMatches(o, MyHeld()))
                    : HeldDestination(order.Group);
                if (best.Group != Entity.Null) order = best;
                else if (!ServiceMeals().Any(o => SameMealOrder(o, order))) yield break;
                heldMealGroups[cur.Index] = order.Group;
            }
            var table = WaiterRank(Appls.Where(a => a.HasHolder && TacoTableFor(a, order.Group)
                && HeldBy(a.E) == Entity.Null && !ClaimedByOther(MealTargetClaim(a.E)) && HasInteractionPosition(a.E)
                && (cur == null || cur.Role != BotRole.Server || ServerPath(a, false) != null))
                .OrderBy(a => (a.Pos - order.TablePos).sqrMagnitude)).FirstOrDefault();
            if (table == null)
            {
                if (IsServer && DirtyBlocksMeal(order.Group))
                {
                    SignalMeal(order.Group, MealSignal.Phase.Clear);
                    foreach (var step in ParkBlockedMeal(order)) yield return step;
                }
                yield break;
            }
            // Re-evaluate before walking: a staged carrier already at its table waits
            // in place. Release remains live so readiness/patience can end the hold.
            bool holdBeforeApproach = HoldTableMeal(order);
            if (!MealTimingPolicy.NeedsStagingApproach(holdBeforeApproach, ServiceContact(table.E)))
            { Status = "Waiting for table meals"; R = true; yield break; }
            string targetClaim = MealTargetClaim(table.E);
            Claim(targetClaim);
            var deliveryOriginalMeal = MyHeld();
            float deliveryStarted = Now;
            int deliveryDay = routeDay, deliveryPause = routePause;
            bool deliveryMeasured = false, deliverySucceeded = false;
            try
            {
                if (!holdBeforeApproach) CommitMealRelease(order.Group);
                var attemptedTables = new HashSet<Entity>();
                for (int attempt = 0; attempt < 2; ++attempt)
                {
                    attemptedTables.Add(table.E);
                    foreach (var step in (IsServer || ReliefServing ? ApproachMealTable(table, order) : WaiterGo(table))) yield return step;
                    if (R) break;
                    FailedMealDelivery(order, "table-approach", table.E);
                    Release(targetClaim);
                    Snapshot();
                    if (!MealMatch.CanRetrySection(attemptedTables.Count, MyHeld() == deliveryOriginalMeal,
                        MealStillOpen(order) && MealMatches(order, MyHeld()))) yield break;
                    table = WaiterRank(Appls.Where(a => !attemptedTables.Contains(a.E) && a.HasHolder
                        && TacoTableFor(a, order.Group) && HeldBy(a.E) == Entity.Null
                        && !ClaimedByOther(MealTargetClaim(a.E)) && HasInteractionPosition(a.E)
                        && ServerPath(a, false) != null)).FirstOrDefault();
                    if (table == null) yield break;
                    targetClaim = MealTargetClaim(table.E);
                    Claim(targetClaim);
                    deliveryStarted = Now;
                    deliveryDay = routeDay; deliveryPause = routePause;
                    Log("serve table retry group=" + order.Group.Index + " target=" + table.E.Index);
                }
                if (!EntityManager.Exists(table.E) || HeldBy(table.E) != Entity.Null || !TacoTableFor(table, order.Group)
                    || !MealStillOpen(order) || !MealMatches(order, MyHeld())) { R = IsServer; yield break; }
                if (IsServer)
                {
                    var best = sameGroupOnly
                    ? ServiceMeals().FirstOrDefault(o => o.Group == order.Group && MealMatches(o, MyHeld()))
                    : HeldDestination(order.Group);
                    if (best.Group == Entity.Null && !ServiceMeals().Any(o => SameMealOrder(o, order))) yield break;
                    if (best.Group != Entity.Null && best.Group != order.Group)
                    { heldMealGroups[cur.Index] = best.Group; R = true; yield break; }
                }
                if (sameGroupOnly && !SameMealOrder(RecoverHeldMeal(order.Group), order)) yield break;
                if (HoldTableMeal(order)) { Status = "Waiting for table meals"; R = true; yield break; }
                bool trackTiming = cur != null && (cur.Role == BotRole.Server || ReliefServing);
                bool incomplete = false;
                if (trackTiming)
                {
                    var pending = OpenMeals().Where(o => o.Group == order.Group).ToList();
                    int ready = ReadyTableMeals(pending);
                    incomplete = ready < pending.Count;
                    SignalMeal(order.Group, MealSignal.Phase.Send, ready);
                }
                var item = MyHeld();
                int demandBeforeDrop = OpenMeals().Count(o => SameMealOrder(o, order));
                deliveryMeasured = true;
                if (IsServer || ReliefServing)
                    foreach (var step in DropServiceMeal(order, table, item)) yield return step;
                else
                    foreach (var step in Grab(table.E)) yield return step;
                R = MyHeld() == Entity.Null && item != Entity.Null
                    && (HeldBy(table.E) == item || OpenMeals().Count(o => SameMealOrder(o, order)) < demandBeforeDrop);
                deliverySucceeded = R;
                if (!R) FailedMealDelivery(order, "table-drop", table.E);
                if (R)
                {
                    bool reliefDelivered = ReliefServing;
                    if (trackTiming) { heldMealGroups.Remove(cur.Index); StartedTableMeal(order, incomplete); }
                    if (reliefDelivered) Log("relief served group=" + order.Group.Index + " item=" + item.Index + " target=" + table.E.Index);
                    RecordServiceWork("served", item, table.E);
                }
            }
            finally
            {
                if (cur != null && deliveryEdges.TryGetValue(cur.Index, out var edge))
                {
                    deliveryEdges.Remove(cur.Index);
                    deliveryTargets.Remove(cur.Index);
                    if (deliveryMeasured && deliveryDay == routeDay && deliveryPause == routePause
                        && DeliveryPolicy.ValidTrial(DeliveryDayActive, MyHeld() == deliveryOriginalMeal,
                            deliverySucceeded, Now - deliveryStarted))
                        ObserveDelivery(table, edge, Now - deliveryStarted, deliverySucceeded);
                }
                Release(targetClaim);
            }
        }
    }
}
