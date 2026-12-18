using System.Collections.Generic;
using System.Linq;
using Kitchen;
using KitchenData;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        List<int> TacoComponents(Entity item)
        {
            var result = new List<int>();
            if (item == Entity.Null || !EntityManager.Exists(item) || !EntityManager.HasComponent<CItem>(item)) return result;
            var components = EntityManager.GetComponentData<CItem>(item).Items;
            for (int i = 0; i < components.Count; i++) result.Add(components[i]);
            return result;
        }

        List<Order> TacoServiceOrders()
        {
            var em = EntityManager;
            var visible = PendingOrders().Where(o => o.ItemId == TacoPrep.Individual).ToList();
            var result = new List<Order>();
            using (var q = em.CreateEntityQuery(typeof(CWaitingForItem), typeof(CAssignedTable), typeof(CHasItemCollectionIndicator)))
            using (var groups = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach (var group in groups)
                {
                    var indicator = em.GetComponentData<CHasItemCollectionIndicator>(group).Indicator;
                    // Indicators can display a single representative or every seat. Count the
                    // authoritative waiting buffer once per visible group in either case.
                    var shown = visible.FirstOrDefault(o => o.Group == indicator || o.Group == group);
                    if (shown.ItemId != TacoPrep.Individual) continue;
                    var waiting = em.GetBuffer<CWaitingForItem>(group);
                    for (int i = 0; i < waiting.Length; i++)
                    {
                        var w = waiting[i];
                        if (w.Satisfied || w.IsSide || w.ItemID != TacoPrep.Individual) continue;
                        var mapped = shown;
                        mapped.Group = group;
                        mapped.Comps = TacoComponents(w.Item);
                        mapped.ExtraId = w.Extra;
                        result.Add(mapped);
                    }
                }
            return result.OrderBy(o => em.HasComponent<CPatience>(o.Group) ? em.GetComponentData<CPatience>(o.Group).StartTime : float.MaxValue)
                .ThenBy(o => o.Group.Index).ToList();
        }

        bool HasWaitingTaco(Entity group, bool cheese)
        {
            var buf = EntityManager.GetBuffer<CWaitingForItem>(group);
            for (int i = 0; i < buf.Length; i++)
                if (!buf[i].Satisfied && !buf[i].IsSide && buf[i].ItemID == TacoPrep.Individual
                    && TacoPrep.WantsCheese(TacoComponents(buf[i].Item), buf[i].Extra) == cheese) return true;
            return false;
        }

        bool TacoTableFor(Appl table, Entity group)
        {
            if (!table.IsTable || !EntityManager.HasComponent<CAssignedTable>(group)) return false;
            var assigned = EntityManager.GetComponentData<CAssignedTable>(group).Table;
            if (table.E == assigned) return true;
            if (EntityManager.HasComponent<CPartOfTableSet>(assigned))
                assigned = EntityManager.GetComponentData<CPartOfTableSet>(assigned).TableSet;
            return EntityManager.HasComponent<CPartOfTableSet>(table.E)
                && EntityManager.GetComponentData<CPartOfTableSet>(table.E).TableSet == assigned;
        }

        bool TacoTableNeeded(Appl table, bool cheese)
        {
            // Protect food even when the order indicator is temporarily hidden.
            using (var q = EntityManager.CreateEntityQuery(typeof(CAssignedTable), typeof(CWaitingForItem)))
            using (var groups = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach (var group in groups)
                    if (TacoTableFor(table, group) && HasWaitingTaco(group, cheese)) return true;
            return false;
        }

        Entity TacoDestination(string name, bool cheese, out bool configured)
        {
            var marked = BestOutput(name, new[] { MyPos }, out configured);
            if (cur != null && cur.Role == BotRole.Cook)
            {
                if (ServerOnDuty() && SmallTacoFirst(MyHeld(), cheese)) return Entity.Null;
                if (marked != Entity.Null && Appls.Any(a => a.E == marked && (a.IsTable || IsReturnCounter(a)))) marked = Entity.Null;
                if (HasOpenTacoDemand(cheese) && ServerOnDuty())
                {
                    var buffetTarget = EmptyTacoBuffet();
                    if (buffetTarget != Entity.Null && FinishesTacoOrder(MyHeld(), cheese, buffet: buffetTarget)) return buffetTarget;
                    // Keep the pass for direct service when the order needs several trays.
                    var onPass = Appls.Where(a => IsServiceCounter(a) && !IsReturnCounter(a)
                        && ServerReadyTray(HeldBy(a.E), cheese) && WaiterCanReach(a)).ToList();
                    // Singles must not strand a full tray in the kitchen while
                    // the waiter waits for that larger tray to reach the pass.
                    bool largerReady = ServerReadyTray(MyHeld(), cheese) && TacoPortions(MyHeld()) > 1
                        || Appls.Any(a => IsStash(a) && !IsServiceCounter(a) && !ServerBuffet(a)
                            && !a.IsTable && !Reserved.Contains(a.E) && Reachable(a)
                            && ServerReadyTray(HeldBy(a.E), cheese) && TacoPortions(HeldBy(a.E)) > 1
                            && GoPath(new HashSet<UnityEngine.Vector2Int>(nav.StandingCells(a.Pos))) != null);
                    if ((onPass.Count > 0 && (onPass.Any(a => TacoPortions(HeldBy(a.E)) > 1) || !largerReady))
                        || WaiterCoversTacos(cheese)) return Entity.Null;
                    var service = Appls.Where(a => IsServiceCounter(a) && !IsReturnCounter(a) && HeldBy(a.E) == Entity.Null
                        && !Reserved.Contains(a.E) && Reachable(a) && WaiterCanReach(a))
                        .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
                    if (service != null && !NeedsEmptyReturn(service.E)) return service.E;
                }
                var target = marked != Entity.Null ? marked : EmptyTacoBuffet();
                if (target != Entity.Null && IsTacoBuffetTarget(target)
                    && (!HasOpenTacoDemand(cheese) || !CanOpenTacoBuffet(MyHeld()))) target = Entity.Null;
                return target;
            }
            if (marked != Entity.Null && IsTacoBuffetTarget(marked) && (!HasOpenTacoDemand(cheese) || !CanOpenTacoBuffet(MyHeld()))) marked = Entity.Null;
            if (marked != Entity.Null || (configured && (cur == null || cur.Role != BotRole.Cook))) return marked;
            var orders = TacoServiceOrders().Where(o => TacoPrep.WantsCheese(o.Comps, o.ExtraId) == cheese).ToList();
            var buffet = HasOpenTacoDemand(cheese) && CanOpenTacoBuffet(MyHeld()) ? EmptyTacoBuffet() : Entity.Null;
            int groups = orders.Select(o => o.Group).Distinct().Count();
            if (TacoPrep.PreferBuffet(groups, buffet != Entity.Null)) return buffet;
            foreach (var order in orders)
            {
                // Resolve the table set, rather than comparing its centre to a seat on a large table.
                if (Appls.Any(a => TacoTableFor(a, order.Group) && TacoPrep.MatchesVariant(a.HeldId, TacoComponents(a.Held), cheese))) continue;
                var table = Appls.Where(a => TacoTableFor(a, order.Group) && a.HasHolder && a.Held == Entity.Null
                    && !Reserved.Contains(a.E) && Reachable(a)).OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
                if (table != null) return table.E;
            }
            return groups == 0 ? buffet : Entity.Null;
        }

        bool IsTacoBuffetTarget(Entity target) => Appls.Any(a => a.E == target && ServerBuffet(a));

        // An empty on the active table is already a return trip. Do not
        // send food out and back while the waiter clears the only pass.
        bool NeedsEmptyReturn(Entity target)
        {
            if (cur == null || cur.Role != BotRole.Cook || !ServerOnDuty()
                || !Appls.Any(a => a.E == target && IsServiceCounter(a))) return false;
            if (Appls.Any(a => a.E != target && IsServiceCounter(a) && !Reserved.Contains(a.E)
                && HeldBy(a.E) == Entity.Null && WaiterCanReach(a))) return false;
            if (WaiterReturningEmpty()) return true;
            var demand = OpenTacoDemand();
            return demand.Count == 1 && demand.First().Value.All(n => n > 0)
                && Appls.Any(a => a.IsTable && IsEmptyTacoTray(HeldBy(a.E))
                    && TacoTableFor(a, demand.First().Key) && WaiterCanReach(a));
        }

        // Include the walk after pickup. A counter across the mixer can be
        // geometrically close but several extra tiles from service.
        int TacoTrip(Appl pickup, Appl drop, bool backToBuffet = false)
        {
            if (cur == null || cur.Role != BotRole.Cook || !nav.IsKitchen(MyPos)) return 0;
            var path = GoPath(new HashSet<UnityEngine.Vector2Int>(nav.StandingCells(pickup.Pos)));
            if (path == null) return int.MaxValue;
            var from = path.Count == 0 ? MyPos : path.Last();
            var goals = new HashSet<UnityEngine.Vector2Int>(nav.StandingCells(drop.Pos));
            goals.RemoveWhere(c => !nav.IsKitchen(Nav.Center(c)));
            if (goals.Count == 0) return int.MaxValue;
            var blocked = new HashSet<UnityEngine.Vector2Int>(nav.RoomCells().Where(c => !nav.IsKitchen(Nav.Center(c))));
            var onward = nav.Path(from, goals, blocked);
            if (onward == null) return int.MaxValue;
            int steps = path.Count + onward.Count;
            if (!backToBuffet) return steps;
            var returns = new HashSet<UnityEngine.Vector2Int>(Appls.Where(ServerBuffet)
                .SelectMany(a => nav.StandingCells(a.Pos)).Where(c => nav.IsKitchen(Nav.Center(c))));
            if (returns.Count == 0) return steps;
            var back = nav.Path(onward.Count == 0 ? from : onward.Last(), returns, blocked);
            return back == null ? int.MaxValue : steps + back.Count;
        }

        // Recheck after walking. Another player may have taken some stock on the way.
        IEnumerable<int> PutPreparedTaco(Entity target, Entity mixedGroup = default, Entity refill = default)
        {
            var tray = MyHeld();
            bool cheese = ServerReadyTray(tray, true);
            for (int attempt = 0; attempt < 2; attempt++)
            {
                foreach (var step in Go(target, attempt == 0 ? 6f : 1.5f)) yield return step;
                if (MyHeld() != tray || tray == Entity.Null) { R = false; yield break; }
                Snapshot();
                bool buffet = IsTacoBuffetTarget(target);
                bool cook = cur != null && cur.Role == BotRole.Cook;
                var destination = Appls.FirstOrDefault(a => a.E == target);
                bool allowed = destination != null && HeldBy(target) == Entity.Null && !(cook && IsReturnCounter(destination));
                if (buffet) allowed = allowed && HasOpenTacoDemand(cheese)
                    && (CanOpenTacoBuffet(tray, target) || (refill != Entity.Null
                        && MixedTacoRefill(mixedGroup, tray, refill) == refill));
                if (!allowed) break;
                if (R && AttemptTarget() == target)
                {
                    foreach (var step in Grab(target)) yield return step;
                    if (MyHeld() == Entity.Null)
                    {
                        R = true;
                        if (buffet) { RecordBuffetDrop(tray, target); if (cook) RecordServiceWork("served", tray, target); }
                        else Log("TACO placed " + (cheese ? "cheese" : "plain") + " on " + target.Index);
                        yield break;
                    }
                }
                if (!buffet || MyHeld() != tray || HeldBy(target) != Entity.Null) { R = false; yield break; }
                if (attempt == 0) Log("TACO retry buffet drop on " + target.Index);
            }
            var counter = FreeTacoCounter();
            if (counter != Entity.Null)
                foreach (var step in PutOn(counter)) yield return step;
            R = false;
        }

        int ServedTacoPortions(List<Order> orders, bool cheese)
        {
            int total = 0;
            foreach (var group in orders.Where(o => TacoPrep.WantsCheese(o.Comps, o.ExtraId) == cheese).GroupBy(o => o.Group))
            {
                int served = Appls.Where(a => TacoTableFor(a, group.Key) && ServerReadyTray(a.Held, cheese))
                    .Select(a => a.Held).Distinct().Sum(TacoPortions);
                total += System.Math.Min(group.Count(), served);
            }
            return total;
        }

        Entity EmptyTacoBuffet()
        {
            var buffet = Appls.Where(a => a.Id == TacoPrep.Buffet && a.HasHolder && a.Held == Entity.Null && !Reserved.Contains(a.E) && Reachable(a))
                .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
            return buffet != null ? buffet.E : Entity.Null;
        }

        float TacoCounterDistance(Appl counter)
        {
            var buffets = Appls.Where(a => a.Id == TacoPrep.Buffet && Reachable(a)).ToList();
            return buffets.Count > 0 ? buffets.Min(a => (a.Pos - counter.Pos).sqrMagnitude)
                : (counter.Pos - MyPos).sqrMagnitude;
        }

        int TacoStock(bool cheese)
        {
            var trays = new HashSet<Entity>(Appls.Where(a => a.HasHolder && !a.IsTable
                && (Reachable(a) || (IsServiceCounter(a) && WaiterCanReach(a)))
                && ServerReadyTray(HeldBy(a.E), cheese)).Select(a => HeldBy(a.E)));
            // Count leftovers the waiter can transfer, just as the first-service
            // check does. Portions still needed by their own table stay there.
            if (ServerOnDuty() && HasOpenTacoDemand(cheese))
                foreach (var table in Appls.Where(a => a.IsTable && a.HasHolder))
                {
                    var tray = HeldBy(table.E);
                    if (ServerReadyTray(tray, cheese) && !ServerTableNeedsTray(table, tray) && WaiterCanReach(table))
                        trays.Add(tray);
                }
            foreach (var agent in agents.Where(a => !a.RemoveMe && a.Me != Entity.Null && a.Role != BotRole.Dishwasher))
            {
                var tray = HeldBy(agent.Me);
                if (ServerReadyTray(tray, cheese)) trays.Add(tray);
            }
            return trays.Sum(TacoPortions);
        }

        readonly Dictionary<Entity, int> tacoPrepWalkCosts = new Dictionary<Entity, int>();
        UnityEngine.Vector2Int tacoPrepWalkOrigin;
        float tacoPrepWalkUntil;

        int TacoPrepWalkCost(Appl counter)
        {
            var origin = Nav.Cell(MyPos);
            if (Now >= tacoPrepWalkUntil || origin != tacoPrepWalkOrigin)
            {
                tacoPrepWalkCosts.Clear();
                tacoPrepWalkOrigin = origin;
                tacoPrepWalkUntil = Now + 0.5f;
            }
            if (tacoPrepWalkCosts.TryGetValue(counter.E, out var cached)) return cached;
            int result = CalculateTacoPrepWalkCost(counter);
            tacoPrepWalkCosts[counter.E] = result;
            return result;
        }

        int CalculateTacoPrepWalkCost(Appl counter)
        {
            var first = GoPath(new HashSet<UnityEngine.Vector2Int>(nav.StandingCells(counter.Pos)));
            if (first == null) return int.MaxValue;
            var from = first.Count == 0 ? MyPos : first.Last();
            var blocked = new HashSet<UnityEngine.Vector2Int>(nav.RoomCells().Where(c => !nav.IsKitchen(Nav.Center(c))));
            int cost = first.Count;
            foreach (int ingredient in new[] { TacoPrep.EmptyTray, TacoPrep.Tortilla, TacoPrep.Meat })
            {
                var sources = Appls.Where(a => !a.IsTable && (HeldIdOf(a.E) == ingredient
                    || (a.IsProvider && a.Prov.ProvidedItem == ingredient)
                    || (ingredient == TacoPrep.Meat && a.Def != null && a.Def.Processes != null
                        && GameData.Main.ProcessesView.GetRelevantProcess(-2047874552, a.Id, out var process) && !process.IsBad)))
                    .Where(Reachable).ToList();
                int best = int.MaxValue;
                foreach (var source in sources)
                {
                    var goals = new HashSet<UnityEngine.Vector2Int>(nav.StandingCells(source.Pos));
                    goals.RemoveWhere(c => !nav.IsKitchen(Nav.Center(c)));
                    var trip = nav.Path(from, goals, blocked);
                    if (trip == null) continue;
                    var end = trip.Count == 0 ? from : trip.Last();
                    var backGoals = new HashSet<UnityEngine.Vector2Int>(nav.StandingCells(counter.Pos));
                    backGoals.RemoveWhere(c => !nav.IsKitchen(Nav.Center(c)));
                    var back = nav.Path(end, backGoals, blocked);
                    if (back != null) best = System.Math.Min(best, trip.Count + back.Count);
                }
                if (best != int.MaxValue) cost += best;
            }
            return cost;
        }

        int SpareTacoPortions()
        {
            int baseline = TacoPrep.PortionsPerTray;
            if (!BusyDoor() || PendingTacoPreparationGroup() == Entity.Null || WaiterReturningEmpty()
                || ServerCounterRequested()) return baseline;
            int racks = Appls.Where(a => LiveTacoTraySource(a) && EntityManager.HasComponent<CItemProvider>(a.E))
                .Sum(a => EntityManager.GetComponentData<CItemProvider>(a.E).Available);
            int free = Appls.Count(a => IsStash(a) && !ServerBuffet(a) && !a.IsTable
                && HeldBy(a.E) == Entity.Null && !Reserved.Contains(a.E) && !IsReturnCounter(a) && Reachable(a));
            return racks >= 2 && free >= 2 ? baseline * 2 : baseline;
        }

        Entity FreeTacoCounter()
        {
            var counter = Appls.Where(a => IsStash(a) && !ServerBuffet(a)
                && a.Held == Entity.Null && !IsReturnCounter(a) && !Reserved.Contains(a.E) && !cfg.AllOutputCells.Contains(Nav.Cell(a.Pos)) && Reachable(a))
                .Where(a => !IsServiceCounter(a) || !NeedsEmptyReturn(a.E))
                .OrderBy(a => ServerOnDuty() && IsServiceCounter(a) && WaiterCanReach(a) ? 0 : 1)
                .ThenBy(a => ServerOnDuty() ? 0f : TacoCounterDistance(a))
                .ThenBy(a => ServerOnDuty() ? TacoPrepWalkCost(a) : 0).ThenBy(TacoCounterDistance).ThenBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
            return counter != null ? counter.E : Entity.Null;
        }

        // The dining side can be full while the kitchen still has free counters.
        // Only the cook moves stock back, and only on a live request from the server.
        IEnumerable<int> MakeRoomForServer()
        {
            R = false;
            if (!ServerCounterRequested()) yield break;
            if (MyHeld() != Entity.Null)
            {
                var parking = Appls.Where(a => IsStash(a) && !ServerBuffet(a) && !IsServiceCounter(a)
                    && a.Held == Entity.Null && !Reserved.Contains(a.E) && Reachable(a))
                    .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
                if (parking == null) yield break;
                foreach (var step in PutOn(parking.E)) yield return step;
                if (MyHeld() != Entity.Null) yield break;
                Snapshot();
            }
            var source = Appls.FirstOrDefault(a => a.E == serverNeedsCounter && IsStash(a)
                && !ServerBuffet(a) && !Reserved.Contains(a.E) && Reachable(a));
            if (source == null) yield break;
            if (IsEmptyTacoTray(source.Held))
            {
                foreach (var step in ReturnEmptyTacoTray(source)) yield return step;
                if (R) { serverNeedsCounter = Entity.Null; yield break; }
                if (MyHeld() != Entity.Null) yield break;
                Snapshot();
            }
            var tray = HeldBy(source.E);
            if (!IsEmptyTacoTray(tray) && !ServerReadyTray(tray, false) && !ServerReadyTray(tray, true)) yield break;
            // The return slot must be cleared, but a useful tray can go straight
            // to the buffet or the other side of the pass instead of back storage.
            bool cheese = ServerReadyTray(tray, true);
            bool needed = !IsEmptyTacoTray(tray) && HasOpenTacoDemand(cheese);
            // Keep the next tray alongside a busy or just-depleted buffet.
            // ReclaimTacoBuffet clears the empty, then the same pass supplies the refill.
            if (needed && Appls.Any(a => ServerBuffet(a) && (IsEmptyTacoTray(HeldBy(a.E))
                || (ServerReadyTray(HeldBy(a.E), cheese) && WaitingForBuffetCustomers(a))))) yield break;
            var intendedBuffet = needed ? EmptyTacoBuffet() : Entity.Null;
            Entity mixedGroup = Entity.Null, refill = Entity.Null;
            if (intendedBuffet != Entity.Null && !FinishesTacoOrder(tray, cheese, buffet: intendedBuffet))
            {
                if (WaiterReturningEmpty() && IsServiceCounter(source))
                {
                    mixedGroup = OpenTacoDemand().Keys.FirstOrDefault();
                    refill = MixedTacoRefill(mixedGroup, tray);
                }
                if (refill == Entity.Null) intendedBuffet = Entity.Null;
            }
            var destination = intendedBuffet == Entity.Null ? null : Appls.FirstOrDefault(a => a.E == intendedBuffet);
            if (destination == null)
                destination = Appls.Where(a => a.E != source.E && IsStash(a) && !ServerBuffet(a) && !IsReturnCounter(a)
                    && HeldBy(a.E) == Entity.Null && !Reserved.Contains(a.E) && Reachable(a)
                    && (!IsServiceCounter(a) || WaiterCanReach(a)))
                    .OrderBy(a => IsServiceCounter(a) ? 0 : 1).ThenBy(a => TacoTrip(source, a, backToBuffet: true))
                    .ThenBy(TacoCounterDistance).FirstOrDefault();
            if (destination == null) yield break;
            Log("TACO clear pass " + source.E.Index + " to " + destination.E.Index);
            Reserved.Add(source.E);
            Reserved.Add(destination.E);
            if (refill != Entity.Null) Reserved.Add(refill);
            try
            {
                foreach (var step in Go(source.E)) yield return step;
                if (!R || !ServerCounterRequested() || source.E != serverNeedsCounter ||
                    HeldBy(source.E) != tray || HeldBy(destination.E) != Entity.Null) { R = false; yield break; }
                foreach (var step in Grab(source.E)) yield return step;
                if (MyHeld() != tray) { R = false; yield break; }
                // Let the waiter use the pass during our walk, not after it.
                Reserved.Remove(source.E);
                ClearServerCounterRequest();
                if (ServerBuffet(destination))
                {
                    foreach (var step in PutPreparedTaco(destination.E, mixedGroup, refill)) yield return step;
                    yield break;
                }
                foreach (var step in Go(destination.E)) yield return step;
                if (!R || HeldBy(destination.E) != Entity.Null || MyHeld() != tray) { R = false; yield break; }
                foreach (var step in Grab(destination.E)) yield return step;
                R = MyHeld() == Entity.Null;
            }
            finally
            {
                Reserved.Remove(source.E);
                Reserved.Remove(destination.E);
                if (refill != Entity.Null) Reserved.Remove(refill);
            }
        }

        Appl ReusableTacoCounter(Node recipe)
        {
            var wanted = new HashSet<int>(recipe.Parts.Select(p => p.Item));
            return Appls.Where(a => (a.HeldId == TacoPrep.EmptyTray || a.HeldId == TacoPrep.Tray)
                && IsStash(a) && !IsReturnCounter(a) && !EntityManager.HasComponent<CProvidesBuffet>(a.E) && !Reserved.Contains(a.E) && Reachable(a)
                && !TacoPrep.IsComplete(a.HeldId, TacoComponents(a.Held))
                && TacoComponents(a.Held).All(x => x == 0 || wanted.Contains(x)))
                .OrderBy(TacoCounterDistance).FirstOrDefault();
        }

        readonly HashSet<Entity> failedTacoUpgrades = new HashSet<Entity>();
        readonly HashSet<Entity> failedBuffetUpgrades = new HashSet<Entity>();

        bool DirectTacoUpgrade(Appl a) => EntityManager.HasComponent<CProvidesBuffet>(a.E)
            && a.HasHolder && !a.IsTable && !Reserved.Contains(a.E) && Reachable(a)
            && !cfg.AllOutputCells.Contains(Nav.Cell(a.Pos))
            && !failedBuffetUpgrades.Contains(a.Held) && CanUpgradeTaco(a.Held);

        bool CanUpgradeTaco(Entity tray)
        {
            if (!TacoPrep.MatchesVariant(ItemId(tray), TacoComponents(tray), false)
                || failedTacoUpgrades.Contains(tray) || !EntityManager.HasComponent<CSplittableItem>(tray)) return false;
            int remaining = TacoPortions(tray);
            if (remaining <= 0) return false;
            var orders = TacoServiceOrders();
            int plainDemand = 0;
            using (var q = EntityManager.CreateEntityQuery(typeof(CAssignedTable), typeof(CWaitingForItem)))
            using (var groups = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach (var group in groups)
                {
                    var waiting = EntityManager.GetBuffer<CWaitingForItem>(group);
                    for (int i = 0; i < waiting.Length; i++)
                    {
                        var w = waiting[i];
                        if (!w.Satisfied && !w.IsSide && w.ItemID == TacoPrep.Individual
                            && !TacoPrep.WantsCheese(TacoComponents(w.Item), w.Extra)) plainDemand++;
                    }
                }
            return orders.Count(o => TacoPrep.WantsCheese(o.Comps, o.ExtraId)) > TacoStock(true) + ServedTacoPortions(orders, true)
                && TacoStock(false) - remaining >= plainDemand;
        }

        Appl UpgradeableTacoCounter(Node recipe)
        {
            if (!recipe.Parts.Any(p => p.Item == TacoPrep.Cheese)) return null;
            var orders = TacoServiceOrders();
            int needed = orders.Count(o => TacoPrep.WantsCheese(o.Comps, o.ExtraId)) - TacoStock(true) - ServedTacoPortions(orders, true);
            return Appls.Where(a => DirectTacoUpgrade(a) || (IsStash(a) && !IsReturnCounter(a) && !a.IsTable && !EntityManager.HasComponent<CProvidesBuffet>(a.E)
                && !cfg.AllOutputCells.Contains(Nav.Cell(a.Pos)) && !Reserved.Contains(a.E) && Reachable(a)
                && a.HeldId == TacoPrep.Tray && CanUpgradeTaco(a.Held)))
                .OrderBy(a => TacoPortions(a.Held) >= needed ? 0 : 1)
                .ThenBy(a => System.Math.Abs(TacoPortions(a.Held) - needed))
                .ThenBy(a => EntityManager.HasComponent<CProvidesBuffet>(a.E) ? 0 : 1)
                .ThenBy(TacoCounterDistance).FirstOrDefault();
        }

        IEnumerable<int> ReclaimTacoBuffet(bool? wantedCheese, string itemName)
        {
            R = false;
            if (Now < tacoMoveRetry) yield break;
            var empty = Appls.FirstOrDefault(a => (EntityManager.HasComponent<CProvidesBuffet>(a.E) || (a.IsTable && (cur == null || cur.Role != BotRole.Cook)))
                && a.HeldId == TacoPrep.EmptyTray && !Reserved.Contains(a.E) && Reachable(a));
            bool relocating = false;
            if (empty == null)
            {
                // Read actual assigned orders, including when their indicator is hidden.
                // A useful plain tray stays in place for its cheese upgrade.
                empty = Appls.FirstOrDefault(a => ServerBuffet(a) && StaleBuffetTray(a)
                    && !DirectTacoUpgrade(a) && !Reserved.Contains(a.E) && Reachable(a));
                relocating = empty != null;
            }
            if (empty == null) yield break;
            if (!relocating)
            {
                foreach (var step in ReturnEmptyTacoTray(empty)) yield return step;
                if (R || MyHeld() != Entity.Null) yield break;
                Snapshot();
                if (HeldIdOf(empty.E) != TacoPrep.EmptyTray) yield break;
            }
            var counter = Appls.Where(a => IsStash(a) && !ServerBuffet(a) && !IsReturnCounter(a)
                && a.Held == Entity.Null && !Reserved.Contains(a.E) && Reachable(a))
                .OrderBy(a => IsServiceCounter(a) ? 1 : 0)
                .ThenBy(a => cfg.AllOutputCells.Contains(Nav.Cell(a.Pos)) ? 1 : 0)
                .ThenBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
            if (counter == null)
            {
                tacoSwapBlocked = true;
                yield break;
            }
            var tray = HeldBy(empty.E);
            Reserved.Add(empty.E);
            Reserved.Add(counter.E);
            try
            {
                foreach (var step in Go(empty.E)) yield return step;
                Snapshot();
                var live = Appls.FirstOrDefault(a => a.E == empty.E);
                if (!R || live == null || HeldBy(empty.E) != tray || HeldBy(counter.E) != Entity.Null
                    || IsReturnCounter(counter) || (relocating && (!StaleBuffetTray(live) || (CanUpgradeTaco(live.Held) && HasOpenTacoDemand(true)))))
                { R = false; yield break; }
                foreach (var step in Grab(empty.E)) yield return step;
                if (MyHeld() != tray) { R = false; yield break; }
                foreach (var step in Go(counter.E)) yield return step;
                if (!R || HeldBy(counter.E) != Entity.Null || IsReturnCounter(counter)) { R = false; yield break; }
                foreach (var step in Grab(counter.E)) yield return step;
                R = MyHeld() == Entity.Null;
                if (!R) tacoMoveRetry = Now + 2f;
            }
            finally
            {
                Reserved.Remove(empty.E);
                Reserved.Remove(counter.E);
            }
        }

        IEnumerable<int> StageTacoBuffetReserve(bool cheese)
        {
            R = false;
            if (cur == null || cur.Role != BotRole.Cook || !ServerOnDuty() || ManualTacoService()
                || MyHeld() != Entity.Null) yield break;
            var demand = OpenTacoDemand();
            if (demand.Count != 1) yield break;
            var order = demand.First();
            int need = order.Value[cheese ? 1 : 0], other = order.Value[cheese ? 0 : 1];
            if (need <= 0 || need > TacoPrep.PortionsPerTray || other <= 0 || other > TacoPrep.PortionsPerTray) yield break;
            var items = EntityManager.GetBuffer<CWaitingForItem>(order.Key);
            bool started = false;
            for (int i = 0; i < items.Length; i++)
                if (items[i].Satisfied && !items[i].IsSide && items[i].ItemID == TacoPrep.Individual) started = true;
            if (!started || !Appls.Any(a => !a.IsTable && ServerReadyTray(HeldBy(a.E), !cheese)
                && TacoPortions(HeldBy(a.E)) >= other && Reachable(a))) yield break;
            var buffet = Appls.FirstOrDefault(a => ServerBuffet(a) && HeldBy(a.E) == Entity.Null && Reachable(a));
            if (buffet == null) yield break;
            // A direct approved delivery always beats rearranging its reserve.
            // Consider both flavours: the other one may already have coverage
            // in the waiter's hands or on the assigned table.
            if (Appls.Any(a => IsStash(a) && !ServerBuffet(a) && !Reserved.Contains(a.E) && Reachable(a)
                && (FinishesTacoOrder(HeldBy(a.E), cheese, demand, buffet.E)
                    || FinishesTacoOrder(HeldBy(a.E), !cheese, demand, buffet.E)))) yield break;
            if (Appls.Any(a => IsStash(a) && !ServerBuffet(a)
                && (a.Pos - buffet.Pos).sqrMagnitude <= 1.01f && ServerReadyTray(HeldBy(a.E), cheese)
                && TacoPortions(HeldBy(a.E)) >= need && Reachable(a))) yield break;
            var target = Appls.FirstOrDefault(a => IsStash(a) && !ServerBuffet(a) && !IsServiceCounter(a)
                && !Reserved.Contains(a.E) && HeldBy(a.E) == Entity.Null && Reachable(a)
                && (a.Pos - buffet.Pos).sqrMagnitude <= 1.01f);
            var source = Appls.Where(a => IsStash(a) && !ServerBuffet(a) && !IsServiceCounter(a)
                && !Reserved.Contains(a.E) && Reachable(a) && ServerReadyTray(HeldBy(a.E), cheese)
                && TacoPortions(HeldBy(a.E)) >= need).OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
            if (target == null || source == null) yield break;
            var tray = HeldBy(source.E);
            Reserved.Add(source.E); Reserved.Add(target.E);
            try
            {
                foreach (var step in Go(source.E)) yield return step;
                var live = OpenTacoDemand();
                if (!R || live.Count != 1 || !live.ContainsKey(order.Key) || HeldBy(source.E) != tray
                    || HeldBy(target.E) != Entity.Null || !HasWaitingTaco(order.Key, cheese)) { R = false; yield break; }
                foreach (var step in Grab(source.E)) yield return step;
                if (MyHeld() != tray) { R = false; yield break; }
                foreach (var step in PutOn(target.E)) yield return step;
                R = MyHeld() == Entity.Null && HeldBy(target.E) == tray;
            }
            finally { Reserved.Remove(source.E); Reserved.Remove(target.E); }
        }

        float tacoMoveRetry;
        bool tacoSwapBlocked;

        IEnumerable<int> PresentTacoTray(string name, bool cheese, bool buffetOnly = false)
        {
            R = false;
            if (Now < tacoMoveRetry || (cur != null && cur.Role == BotRole.Cook && !HasOpenTacoDemand(cheese))) yield break;
            foreach (var step in StageTacoBuffetReserve(cheese)) yield return step;
            if (R || MyHeld() != Entity.Null) yield break;
            // Evaluate stocked trays before defaulting to the handoff counter.
            // The cook has empty hands at this point, so evaluate the actual source.
            Appl source = null;
            Entity target = Entity.Null;
            bool configured = false;
            if (cur != null && cur.Role == BotRole.Cook && ServerOnDuty())
            {
                // Do not fill the only pass with the same variety when the
                // buffet already covers it and the other variety is waiting.
                var demand = OpenTacoDemand();
                if (demand.Count == 1 && Appls.Any(a => ServerBuffet(a)
                    && ServerReadyTray(HeldBy(a.E), cheese)
                    && TacoPortions(HeldBy(a.E)) >= demand.First().Value[cheese ? 1 : 0])) yield break;
                var buffet = EmptyTacoBuffet();
                if (buffet != Entity.Null)
                {
                    var ready = Appls.Where(a => IsStash(a) && !ServerBuffet(a) && !Reserved.Contains(a.E)
                        && Reachable(a) && ServerReadyTray(HeldBy(a.E), cheese) && !SmallTacoFirst(HeldBy(a.E), cheese))
                        .ToList();
                    if (ready.Count > 1)
                    {
                        var drop = Appls.First(a => a.E == buffet);
                        ready = ready.OrderBy(a => TacoPortions(HeldBy(a.E)) == 1 ? 1 : 0).ThenBy(a => TacoTrip(a, drop)).ThenBy(a => (a.Pos - MyPos).sqrMagnitude).ToList();
                    }
                    source = ready.FirstOrDefault(a => FinishesTacoOrder(HeldBy(a.E), cheese, demand, buffet));
                    if (source == null && !buffetOnly)
                        source = ready.FirstOrDefault(a => CanApproachSecondTray(HeldBy(a.E), cheese, demand));
                    if (source != null) target = buffet;
                }
            }
            if (target == Entity.Null && buffetOnly) yield break;
            if (target == Entity.Null) target = TacoDestination(name, cheese, out configured);
            if (target == Entity.Null && cur != null && cur.Role == BotRole.Cook && ServerOnDuty())
            {
                foreach (var step in ClearTacoHandoff(cheese)) yield return step;
                if (R || MyHeld() != Entity.Null) yield break;
            }
            if (target == Entity.Null) yield break;
            var marked = new HashSet<UnityEngine.Vector2Int>(cfg.AllOutputCells);
            if (source == null)
            {
                bool cook = cur != null && cur.Role == BotRole.Cook;
                var candidates = Appls.Where(a => a.HeldId == TacoPrep.Tray && !ServerBuffet(a) && a.E != target
                    && (IsStash(a) || (a.IsTable && !cook && !TacoTableNeeded(a, cheese)))
                    && (cook || !marked.Contains(Nav.Cell(a.Pos)))
                    && !(cook && IsServiceCounter(a) && WaiterCanReach(a))
                    && !Reserved.Contains(a.E) && Reachable(a) && ServerReadyTray(HeldBy(a.E), cheese)
                    && (!cook || !ServerOnDuty() || !SmallTacoFirst(HeldBy(a.E), cheese))).ToList();
                if (candidates.Count > 1 && cook && ServerOnDuty())
                {
                    var drop = Appls.First(a => a.E == target);
                    int need = OpenTacoDemand().Values.Select(counts => counts[cheese ? 1 : 0]).DefaultIfEmpty(0).Max();
                    // Prefer a nearby partial when it saves just as many trips
                    // as a full tray. An eight-taco order still needs two fours.
                    int Trips(Appl first)
                    {
                        int left = need - TacoPortions(HeldBy(first.E)), trips = 1;
                        if (left <= 0) return trips;
                        foreach (int n in candidates.Where(a => a.E != first.E)
                            .Select(a => TacoPortions(HeldBy(a.E))).OrderByDescending(n => n))
                        {
                            left -= n;
                            if (left <= 0) return trips + 1;
                            trips++;
                        }
                        return trips + 1;
                    }
                    source = candidates.OrderBy(Trips)
                        .ThenBy(a => need > TacoPrep.PortionsPerTray && TacoPortions(HeldBy(a.E)) <= 2 ? 1 : 0)
                        .ThenBy(a => TacoTrip(a, drop))
                        .ThenBy(a => (a.Pos - drop.Pos).sqrMagnitude).ThenByDescending(a => TacoPortions(HeldBy(a.E))).First();
                }
                else source = candidates.OrderBy(a => (a.Pos - Appls.First(t => t.E == target).Pos).sqrMagnitude)
                    .ThenBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
            }
            if (source == null) yield break;
            bool presented = false;
            Reserved.Add(target);
            Reserved.Add(source.E);
            try
            {
                Log("TACO present " + (cheese ? "cheese" : "plain") + " from " + source.E.Index + " to " + target.Index);
                if (source.IsTable && TacoTableNeeded(source, cheese)) yield break;
                var expected = HeldBy(source.E);
                bool paired = IsTacoBuffetTarget(target) && cur != null && cur.Role == BotRole.Cook && ServerOnDuty();
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    foreach (var step in Go(source.E, attempt == 0 ? 6f : 1.5f)) yield return step;
                    if (!R && !HasInteractionPosition(source.E)) yield break;
                    if (R && paired && !FinishesTacoOrder(expected, cheese, buffet: target))
                    {
                        float until = Now + 0.8f;
                        while (Now < until && HasInteractionPosition(source.E) && HasInteractionPosition(target)
                            && HeldBy(source.E) == expected && HeldBy(target) == Entity.Null
                            && CanApproachSecondTray(expected, cheese, OpenTacoDemand()))
                        {
                            yield return 0;
                            if (FinishesTacoOrder(expected, cheese, buffet: target)) break;
                        }
                    }
                    if (!HasInteractionPosition(source.E) || !HasInteractionPosition(target)
                        || MyHeld() != Entity.Null || HeldBy(source.E) != expected || HeldBy(target) != Entity.Null
                        || !ServerReadyTray(expected, cheese) || (source.IsTable && TacoTableNeeded(source, cheese))
                        || (!paired && NeedsEmptyReturn(target))
                        || (paired && !FinishesTacoOrder(expected, cheese, buffet: target)))
                    { R = false; yield break; }
                    if (R && AttemptTarget() == source.E)
                    {
                        foreach (var step in Grab(source.E)) yield return step;
                        if (MyHeld() == expected && ServerReadyTray(expected, cheese)) { R = true; break; }
                    }
                    R = false;
                    if (MyHeld() != Entity.Null || HeldBy(source.E) != expected) yield break;
                    Log("TACO " + (attempt == 0 ? "retry" : "failed") + " pickup source=" + source.E.Index + " destination=" + target.Index);
                }
                if (!R) yield break;
                // A customer/player may fill the destination while the bot walks.
                if ((!configured && Appls.Any(a => a.E == target && a.IsTable) && !TacoServiceOrders().Any(o => TacoPrep.WantsCheese(o.Comps, o.ExtraId) == cheese && TacoTableFor(Appls.First(a => a.E == target), o.Group))) || HeldBy(target) != Entity.Null) { Log("TACO failed: presentation target occupied"); R = false; yield break; }
                foreach (var step in PutPreparedTaco(target)) yield return step;
                presented = R;
                if (!R) Log("TACO failed: present tray");
            }
            finally
            {
                if (!presented) tacoMoveRetry = Now + 0.25f;
                Reserved.Remove(target);
                Reserved.Remove(source.E);
            }
        }

        IEnumerable<int> PrepareTacoIngredient(int raw, int result)
        {
            // Never take input from a running machine or its feeder belt.
            var source = Appls.FirstOrDefault(a => a.IsProvider && a.Prov.ProvidedItem == raw && a.Prov.HasAvailableItems() && Reachable(a));
            Appl station = null;
            bool automatic = false;
            foreach (var a in Appls.Where(a => a.HasHolder && !IsReturnCounter(a) && !ServerBuffet(a) && !a.IsProvider && !a.IsTable && !a.IsBin && !a.IsConveyor && a.Def != null
                && a.Held == Entity.Null && !Reserved.Contains(a.E) && Reachable(a)).OrderBy(a => (a.Pos - MyPos).sqrMagnitude))
            {
                if (!GameData.Main.ProcessesView.GetRelevantProcess(raw, a.Id, out var process) || process.IsBad || a.NeedsActivation) continue;
                station = a;
                automatic = process.IsAutomatic;
                break;
            }
            if (source == null || station == null) { Log("TACO failed: manual source/workstation for " + Dump.Name(result)); R = false; yield break; }
            Log("TACO manual " + Dump.Name(result) + ": " + source.Name + " -> " + station.Name);
            Reserved.Add(station.E);
            try
            {
                foreach (var step in TakeFrom(source.E, raw)) yield return step;
                if (!R) yield break;
                foreach (var step in PutOn(station.E)) yield return step;
                if (!R) yield break;
                if (automatic)
                    foreach (var step in WaitFor(() => HeldIdOf(station.E) == result, 60f)) yield return step;
                else
                    foreach (var step in Work(station.E, () => HeldIdOf(station.E) != raw, 60f)) yield return step;
                if (!R || HeldIdOf(station.E) != result) { Log("TACO failed: manual process " + Dump.Name(result)); R = false; yield break; }
                foreach (var step in TakeFrom(station.E, result)) yield return step;
            }
            finally { Reserved.Remove(station.E); }
        }

        // A rack snapshot may briefly advertise only its default item after a return/pickup.
        // Do not let the generic planner turn that transient state into "no source".
        bool LiveTacoTraySource(Appl a)
        {
            if (a == null || !HasInteractionPosition(a.E) || Reserved.Contains(a.E) || !Reachable(a)) return false;
            if (!a.IsTable && !a.IsBin && IsEmptyTacoTray(HeldBy(a.E))) return true;
            if (!EntityManager.HasComponent<CItemProvider>(a.E) || HeldBy(a.E) != Entity.Null) return false;
            var p = EntityManager.GetComponentData<CItemProvider>(a.E);
            return p.Available > 0 && (p.ProvidedItem == TacoPrep.EmptyTray
                || (p.ProvidedItem == 0 && p.DefaultProvidedItem == TacoPrep.EmptyTray));
        }

        IEnumerable<int> ObtainEmptyTacoTray()
        {
            R = false;
            var tried = new HashSet<Entity>();
            for (int attempt = 0; attempt < 4 && MyHeld() == Entity.Null; attempt++)
            {
                Snapshot();
                var source = Appls.Where(LiveTacoTraySource)
                    .OrderBy(a => tried.Contains(a.E)).ThenBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
                if (source != null)
                {
                    tried.Add(source.E);
                    Reserved.Add(source.E);
                    try
                    {
                        foreach (var step in Go(source.E, 4f)) yield return step;
                        // Re-read the provider after walking, while retaining our reservation.
                        Reserved.Remove(source.E);
                        bool available = R && LiveTacoTraySource(source);
                        Reserved.Add(source.E);
                        if (available)
                            foreach (var step in Grab(source.E)) yield return step;
                    }
                    finally { Reserved.Remove(source.E); }
                    R = IsEmptyTacoTray(MyHeld());
                    if (R || MyHeld() != Entity.Null) yield break;
                }
                foreach (var step in Pause(0.3f)) yield return step;
            }
            R = false;
        }

        // A tray may be missing from the generic recipe graph while its rack
        // reports the default item only. Check real parts before starting work.
        Node PlainTacoRecipe()
        {
            if (!Appls.Any(LiveTacoTraySource)) return null;
            var parts = new List<Node> { new Node { Item = TacoPrep.EmptyTray } };
            foreach (int id in new[] { TacoPrep.Tortilla, TacoPrep.Meat })
            {
                var ready = Appls.FirstOrDefault(a => !a.IsTable && !a.IsBin && !a.IsProvider
                    && HeldIdOf(a.E) == id && !Reserved.Contains(a.E) && Reachable(a));
                var part = ready == null ? Plan(id, new HashSet<int>(), 0)
                    : new Node { Kind = NK.Pickup, Item = id, Holder = ready.E };
                if (part == null) return null;
                parts.Add(part);
            }
            return new Node { Kind = NK.Compose, Item = TacoPrep.Tray, Parts = parts };
        }

        // Assemble spare trays where the waiter can collect them directly,
        // leaving a second accessible slot for returns.
        Entity SharedTacoPrepCounter()
        {
            var free = Appls.Where(a => IsServiceCounter(a) && !a.IsTable
                && !Reserved.Contains(a.E) && HeldBy(a.E) == Entity.Null
                && WaiterCanReach(a)).ToList();
            if (free.Count < 2) return Entity.Null;
            return free.Where(a => !IsReturnCounter(a) && !cfg.AllOutputCells.Contains(Nav.Cell(a.Pos)) && Reachable(a))
                .Select(a => new { Counter = a, Path = GoPath(new HashSet<UnityEngine.Vector2Int>(nav.StandingCells(a.Pos))) })
                .Where(p => p.Path != null).OrderBy(p => TacoPrepWalkCost(p.Counter))
                .ThenBy(p => (p.Counter.Pos - MyPos).sqrMagnitude)
                .Select(p => p.Counter.E).FirstOrDefault();
        }

        // Start one convertible tray for the next table only after the current
        // meal has left the kitchen. Keep a rack tray and a return slot free.
        Entity PlainReserveCounter()
        {
            if (!ServerOnDuty() || ManualTacoService() || ServerCounterRequested()
                || WaiterReturningEmpty() || PendingTacoPreparationGroup() == Entity.Null) return Entity.Null;
            var demand = OpenTacoDemand();
            if (demand.Count != 1) return Entity.Null;
            var order = demand.First();
            for (int variant = 0; variant < 2; variant++)
            {
                if (order.Value[variant] == 0) continue;
                bool cheese = variant == 1;
                int served = CommittedTacoPortions(order.Key, cheese, Entity.Null);
                served += Appls.Where(a => ServerBuffet(a) && ServerReadyTray(HeldBy(a.E), cheese))
                    .Select(a => HeldBy(a.E)).Distinct().Sum(TacoPortions);
                if (served < order.Value[variant]) return Entity.Null;
            }
            if (Appls.Any(a => !a.IsTable && !ServerBuffet(a) && ServerReadyTray(HeldBy(a.E), false))
                || !Appls.Any(a => EntityManager.HasComponent<CItemProvider>(a.E) && LiveTacoTraySource(a)
                    && EntityManager.GetComponentData<CItemProvider>(a.E).Available >= 2)) return Entity.Null;
            var shared = SharedTacoPrepCounter();
            if (shared != Entity.Null) return shared;
            return Appls.Where(a => IsStash(a) && !ServerBuffet(a) && !IsServiceCounter(a)
                    && !Reserved.Contains(a.E) && HeldBy(a.E) == Entity.Null && Reachable(a)
                    && !cfg.AllOutputCells.Contains(Nav.Cell(a.Pos)))
                .OrderBy(TacoCounterDistance).ThenBy(a => (a.Pos - MyPos).sqrMagnitude)
                .FirstOrDefault(a => GoPath(new HashSet<UnityEngine.Vector2Int>(nav.StandingCells(a.Pos))) != null)?.E ?? Entity.Null;
        }

        IEnumerable<int> MakeTacoTray(Node recipe, int depth, Entity reserve = default)
        {
            // Stage the tortilla first: cooking meat on a normal hob must be followed immediately by pickup/merge.
            var parts = recipe.Parts.OrderBy(p => p.Item == TacoPrep.EmptyTray ? 0 : p.Item == TacoPrep.Tortilla ? 1 : p.Item == TacoPrep.Meat ? 2 : 3).ToList();
            Snapshot();
            var upgrade = UpgradeableTacoCounter(recipe);
            if (parts.Count == 1 && parts[0].Item == TacoPrep.Cheese && upgrade == null)
            { Log("TACO failed: no plain upgrade target"); R = false; yield break; }
            var partial = upgrade ?? ReusableTacoCounter(recipe);
            Entity upgradeItem = upgrade != null ? upgrade.Held : Entity.Null;
            int upgradePortions = upgrade != null ? TacoPortions(upgradeItem) : 0;
            bool directBuffet = upgrade != null && EntityManager.HasComponent<CProvidesBuffet>(upgrade.E);
            if (reserve != Entity.Null && (partial != null || HeldBy(reserve) != Entity.Null || Reserved.Contains(reserve)))
            { R = false; yield break; }
            Entity counter = reserve != Entity.Null ? reserve : partial != null ? partial.E : FreeTacoCounter();
            if (counter == Entity.Null) { Log("TACO failed: no assembly counter"); R = false; yield break; }
            Reserved.Add(counter);
            try
            {
                bool staged = partial != null;
                foreach (var part in parts)
                {
                    if (staged && (HeldIdOf(counter) == part.Item || TacoComponents(HeldBy(counter)).Contains(part.Item))) continue;
                    // Replan after each merge to use current automation outputs, not stale provider/holder references.
                    Snapshot();
                    R = false;
                    float outputWait = Now;
                    if (part.Item == TacoPrep.EmptyTray)
                    {
                        foreach (var step in ObtainEmptyTacoTray()) yield return step;
                    }
                    for (int attempt = 0; part.Item != TacoPrep.EmptyTray && attempt < 3; attempt++)
                    {
                        Snapshot();
                        var ready = Appls.Where(a => a.HeldId == part.Item && !a.IsProvider && !a.IsTable && !a.IsBin && !Reserved.Contains(a.E) && Reachable(a))
                            .OrderByDescending(a => a.IsConveyor).ThenBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
                        var next = ready != null ? new Node { Kind = NK.Pickup, Item = part.Item, Holder = ready.E } : Plan(part.Item, new HashSet<int>(), 0);
                        if (next == null) { Log("TACO failed: no source for " + Dump.Name(part.Item)); R = false; yield break; }
                        if (ready == null && next.Kind == NK.Process && (part.Item == TacoPrep.Meat || part.Item == TacoPrep.Cheese))
                        {
                            int raw = part.Item == TacoPrep.Meat ? -2047874552 : -755280170;
                            bool automated = Appls.Any(a => a.HeldId == raw && (a.IsConveyor || (a.Def != null && a.Def.Processes != null && a.Def.Processes.Any(p => p.IsAutomatic))));
                            if (automated && Now - outputWait < 25f)
                            {
                                foreach (var step in Pause(0.4f)) yield return step;
                                attempt--;
                                continue;
                            }
                            foreach (var step in PrepareTacoIngredient(raw, part.Item)) yield return step;
                            break;
                        }
                        Log("TACO source " + Dump.Name(part.Item) + ": " + (ready != null ? ready.Name : next.Kind.ToString()));
                        foreach (var step in ExecHand(next, depth + 1)) yield return step;
                        if (R || MyHeld() != Entity.Null) break;
                    }
                    if (!R) { Log("TACO failed: obtain " + Dump.Name(part.Item)); yield break; }
                    if (upgradeItem != Entity.Null)
                    {
                        foreach (var step in Go(counter)) yield return step;
                        if (!R) yield break;
                        Snapshot();
                        if (HeldBy(counter) != upgradeItem || !CanUpgradeTaco(upgradeItem))
                        { Log("TACO failed: plain upgrade target changed"); R = false; yield break; }
                        upgradePortions = TacoPortions(upgradeItem);
                        foreach (var step in Grab(counter)) yield return step;
                        R = MyHeld() == Entity.Null;
                    }
                    else
                        foreach (var step in PutOn(counter)) yield return step;
                    if (upgradeItem != Entity.Null && (!R || !TacoPrep.MatchesVariant(HeldIdOf(counter), TacoComponents(HeldBy(counter)), true)
                        || TacoPortions(HeldBy(counter)) != upgradePortions))
                    {
                        if (directBuffet) failedBuffetUpgrades.Add(upgradeItem);
                        else failedTacoUpgrades.Add(upgradeItem);
                        Log("TACO failed: cheese upgrade"); R = false; yield break;
                    }
                    if (!R) { Log("TACO failed: merge " + Dump.Name(part.Item)); yield break; }
                    staged = true;
                    if (HeldIdOf(counter) != part.Item && !TacoComponents(HeldBy(counter)).Contains(part.Item)) { Log("TACO failed: missing merged " + Dump.Name(part.Item)); R = false; yield break; }
                }
                if (!TacoPrep.IsComplete(HeldIdOf(counter), TacoComponents(HeldBy(counter)))) { Log("TACO failed: incomplete tray"); R = false; yield break; }
                if (upgrade == null) RecordServiceWork("made", HeldBy(counter), counter);
                if (reserve != Entity.Null)
                {
                    R = ServerReadyTray(HeldBy(counter), false);
                    if (R) Log("TACO stocked plain on " + counter.Index);
                    yield break;
                }
                if (directBuffet)
                {
                    R = true;
                    Log("TACO upgraded buffet tray in place");
                    yield break;
                }
                foreach (var step in TakeFrom(counter, TacoPrep.Tray)) yield return step;
            }
            finally { Reserved.Remove(counter); }
        }
    }
}
