using System;
using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        readonly Dictionary<Entity, float> serverArrival = new Dictionary<Entity, float>();
        float serverPromptAfter;

        Entity ServerGroup(Entity shown)
        {
            var em = EntityManager;
            if (shown == Entity.Null || !em.Exists(shown)) return shown;
            if (em.HasComponent<CAssignedTable>(shown)) return shown;
            using (var q = em.CreateEntityQuery(typeof(CHasItemCollectionIndicator), typeof(CAssignedTable)))
            using (var groups = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach (var group in groups)
                    if (em.GetComponentData<CHasItemCollectionIndicator>(group).Indicator == shown) return group;
            return shown;
        }

        // StartTime is the initial patience budget, not a timestamp. LastUpdateRate
        // is the game's current depletion rate, including its patience modifiers.
        float ServerSeconds(Entity group)
        {
            var em = EntityManager;
            if (!em.Exists(group) || !em.HasComponent<CPatience>(group)) return float.PositiveInfinity;
            var p = em.GetComponentData<CPatience>(group);
            if (!p.Active) return float.PositiveInfinity;
            if (p.RemainingTime <= 0) return 0;
            return p.LastUpdateRate > 0 ? p.RemainingTime / p.LastUpdateRate : float.PositiveInfinity;
        }

        void ObserveServerGroups()
        {
            var em = EntityManager;
            foreach (var old in serverArrival.Keys.Where(e => !em.Exists(e) || !em.HasComponent<CAssignedTable>(e)).ToList())
                serverArrival.Remove(old);
            using (var q = em.CreateEntityQuery(typeof(CAssignedTable)))
            using (var groups = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach (var g in groups)
                    if (!serverArrival.ContainsKey(g)) serverArrival[g] = Now;
        }

        List<Order> ServerOrderPriority(List<Order> orders)
        {
            ObserveServerGroups();
            return orders.OrderBy(o => ServerSeconds(ServerGroup(o.Group)))
                .ThenBy(o => serverArrival.TryGetValue(ServerGroup(o.Group), out var arrival) ? arrival : Now)
                .ThenByDescending(o => ServerConsumed(ServerGroup(o.Group)))
                .ThenBy(o => ServerGroup(o.Group).Index).ToList();
        }

        float ServerConsumed(Entity group)
        {
            if (!EntityManager.HasComponent<CPatience>(group)) return 0;
            var p = EntityManager.GetComponentData<CPatience>(group);
            return p.StartTime - p.RemainingTime;
        }

        bool ServerCritical(Entity group)
        {
            if (!EntityManager.Exists(group) || !EntityManager.HasComponent<CPatience>(group)) return false;
            var patience = EntityManager.GetComponentData<CPatience>(group);
            if (!patience.Active || patience.LastUpdateRate <= 0) return false;
            // Unit budgets are fractions, so the seconds shortcut does not apply.
            if (patience.StartTime > 0 && patience.StartTime <= 1f)
                return patience.RemainingTime <= patience.StartTime * 0.25f;
            float seconds = ServerSeconds(group);
            if (seconds <= 8f) return true;
            if (seconds > 20f || !EntityManager.HasComponent<CPatience>(group)) return false;
            var p = EntityManager.GetComponentData<CPatience>(group);
            return p.StartTime > 0 && p.RemainingTime <= p.StartTime * 0.25f;
        }

        List<Entity> ServerOpenGroups()
        {
            var em = EntityManager;
            var result = new List<Entity>();
            using (var q = em.CreateEntityQuery(typeof(CAssignedTable)))
            using (var groups = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach (var g in groups)
                {
                    if (em.HasComponent<CGroupReadyToOrder>(g)) continue;
                    if (em.HasComponent<CGroupAwaitingOrder>(g)) { result.Add(g); continue; }
                    if (!em.HasComponent<CWaitingForItem>(g)) continue;
                    var items = em.GetBuffer<CWaitingForItem>(g);
                    for (int i = 0; i < items.Length; i++)
                        if (!items[i].Satisfied) { result.Add(g); break; }
                }
            return result;
        }

        bool ServerTacoStockCoversOpenOrders(Entity carrying = default, int reservePlain = 0, int reserveCheese = 0)
        {
            var em = EntityManager;
            var demand = new Dictionary<Entity, int[]>();
            using (var q = em.CreateEntityQuery(typeof(CAssignedTable), typeof(CWaitingForItem)))
            using (var groups = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach (var group in groups)
                {
                    if (em.HasComponent<CGroupReadyToOrder>(group) || em.HasComponent<CGroupChoosingOrder>(group)
                        || em.HasComponent<CGroupGoingToTable>(group)) continue;
                    var waiting = em.GetBuffer<CWaitingForItem>(group);
                    var counts = new int[2];
                    for (int i = 0; i < waiting.Length; i++)
                    {
                        var w = waiting[i];
                        if (w.Satisfied || w.IsSide || w.ItemID != TacoPrep.Individual) continue;
                        counts[TacoPrep.WantsCheese(TacoComponents(w.Item), w.Extra) ? 1 : 0]++;
                    }
                    if (counts[0] + counts[1] > 0) demand[group] = counts;
                }
            bool direct = reservePlain > 0 || reserveCheese > 0;
            if (demand.Count == 0) return !direct;
            Snapshot();
            var shared = new int[2];
            var seen = new HashSet<Entity>();
            // Count live holders; only the explicitly supplied held tray is eligible below.
            foreach (var a in Appls)
            {
                if (!em.Exists(a.E) || !a.HasHolder || !(a.IsTable || IsStash(a) || ServerBuffet(a))) continue;
                if (direct && (ServerBuffet(a) || Reserved.Contains(a.E) || (!a.IsTable && IsReturnCounter(a)))) continue;
                var tray = HeldBy(a.E);
                int variant = ServerReadyTray(tray, true) ? 1 : ServerReadyTray(tray, false) ? 0 : -1;
                if (variant < 0 || seen.Contains(tray)) continue;
                // Delivered stock remains valid even if its table temporarily has
                // no free approach; shared stock must be reachable from the salon.
                if ((!a.IsTable || !ServerTableNeedsTray(a, tray))
                    && (!HasInteractionPosition(a.E) || (ServerPath(a, cur == null || cur.Role != BotRole.Server) == null
                        && !(direct && CanRelayTacoStock(a))))) continue;
                seen.Add(tray);
                int portions = TacoPortions(tray);
                var owners = a.IsTable ? demand.Keys.Where(g => TacoTableFor(a, g)).ToList() : new List<Entity>();
                if (owners.Count > 0)
                {
                    // A needed table tray stays at that table; its surplus is not
                    // available to promise to a second group.
                    foreach (var group in owners)
                    {
                        int used = Math.Min(portions, demand[group][variant]);
                        demand[group][variant] -= used;
                        portions -= used;
                    }
                }
                else if (!a.IsTable || (!direct && !ServerTableNeedsTray(a, tray))) shared[variant] += portions;
            }
            // Food in another waiter's hands is committed only to the table
            // that waiter reserved. Surplus cannot promise another table.
            foreach (var waiter in agents.Where(a => a != cur && !a.RemoveMe && a.Role == BotRole.Server
                && a.Me != Entity.Null && em.Exists(a.Me)))
            {
                var tray = HeldBy(waiter.Me);
                if (seen.Contains(tray)) continue;
                int variant = ServerReadyTray(tray, true) ? 1 : ServerReadyTray(tray, false) ? 0 : -1;
                if (variant < 0) continue;
                var owner = demand.Keys.FirstOrDefault(g => waiter.Reserved.Any(e =>
                    Appls.Any(a => a.E == e && TacoTableFor(a, g))));
                if (owner == Entity.Null) continue;
                demand[owner][variant] = Math.Max(0, demand[owner][variant] - TacoPortions(tray));
                seen.Add(tray);
            }
            if (carrying != Entity.Null && MyHeld() == carrying && !seen.Contains(carrying))
            {
                int variant = ServerReadyTray(carrying, true) ? 1 : ServerReadyTray(carrying, false) ? 0 : -1;
                if (variant >= 0) shared[variant] += TacoPortions(carrying);
            }
            return shared[0] >= reservePlain + demand.Values.Sum(d => d[0])
                && shared[1] >= reserveCheese + demand.Values.Sum(d => d[1]);
        }

        // Reserve reachable portions for earlier tables even while another waiter
        // owns their delivery. Only that waiter's assigned food covers its owner.
        bool ServerCanAllocateTaco(Entity group, bool cheese, Entity selected)
        {
            var demand = OpenTacoDemand();
            if (!demand.ContainsKey(group)) return false;
            var priority = ServerOrderPriority(demand.Keys.Select(g => new Order { Group = g }).ToList());
            int reserve = 0;
            foreach (var order in priority)
            {
                if (order.Group == group) break;
                var committed = new HashSet<Entity>();
                foreach (var table in Appls.Where(a => TacoTableFor(a, order.Group)))
                    if (ServerReadyTray(HeldBy(table.E), cheese)) committed.Add(HeldBy(table.E));
                foreach (var waiter in agents.Where(a => !a.RemoveMe && a.Role == BotRole.Server
                    && a.Me != Entity.Null && EntityManager.Exists(a.Me)))
                    if (waiter.Reserved.Any(e => Appls.Any(a => a.E == e && TacoTableFor(a, order.Group)))
                        && ServerReadyTray(HeldBy(waiter.Me), cheese)) committed.Add(HeldBy(waiter.Me));
                reserve += Math.Max(0, demand[order.Group][cheese ? 1 : 0]
                    - committed.Where(t => t != selected).Sum(TacoPortions));
            }
            if (reserve == 0) return true;
            int remaining = Appls.Where(a => !Reserved.Contains(a.E) && ServerAvailableSource(a, cheese)
                    && HeldBy(a.E) != selected && ServerPath(a, false) != null)
                .Select(a => HeldBy(a.E)).Distinct().Sum(TacoPortions);
            return remaining >= reserve;
        }

        string serverGateReason;
        float serverGateLogAfter;

        bool ServerPromptBlocked(string reason)
        {
            if (reason != serverGateReason || Now >= serverGateLogAfter)
            {
                Log("SERVER order blocked: " + reason);
                serverGateReason = reason;
                serverGateLogAfter = Now + 15f;
            }
            return false;
        }

        // Unit budgets are fractions, not seconds. Never turn 34% into a
        // 0.34 second timeout. Compare like-for-like budgets using the live rate.
        bool PatienceBelow(Entity group, float fraction)
        {
            if (!EntityManager.Exists(group) || !EntityManager.HasComponent<CPatience>(group)) return false;
            var p = EntityManager.GetComponentData<CPatience>(group);
            return p.Active && p.LastUpdateRate > 0 && p.StartTime > 0 && p.RemainingTime <= p.StartTime * fraction;
        }

        int waitingAtDoor;
        Entity doorMarker, deferredDoorGroup;
        bool BusyDoor() => waitingAtDoor >= 8 || (waitingAtDoor > 0 && doorMarker != Entity.Null
            && PatienceBelow(doorMarker, 0.40f));

        int TablePartySize(Entity group) => EntityManager.HasComponent<CGroupMember>(group)
            ? EntityManager.GetBuffer<CGroupMember>(group).Length : 0;

        Entity NextTacoGroup(bool reachableOnly = false, Entity current = default)
            => NextTacoGroup(reachableOnly, current, out _);

        Entity NextTacoGroup(bool reachableOnly, Entity current, out Entity deferred)
        {
            deferred = Entity.Null;
            ObserveServerGroups();
            using (var q = EntityManager.CreateEntityQuery(typeof(CGroupReadyToOrder), typeof(CAssignedTable)))
            using (var groups = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
            {
                var ready = groups.Where(g => !EntityManager.HasComponent<CGroupPromptedForOrder>(g)
                        && (g == current || !ClaimedByOther("server:group:" + g.Index)))
                    .OrderBy(ServerSeconds).ThenBy(g => serverArrival[g]).ThenBy(g => g.Index)
                    .Where(g => !reachableOnly || OrderTarget(g) != null);
                var first = ready.FirstOrDefault();
                // Group size only estimates work until the order is known. Never
                // delay the same group twice or change the emergency-pair rule.
                if (first == Entity.Null || !BusyDoor() || first == deferredDoorGroup
                    || ServerCritical(first) || PatienceBelow(first, 0.40f)
                    || ServerOpenGroups().Count != 0 || TablePartySize(first) < 2) return first;
                float time = ServerSeconds(first);
                if (float.IsInfinity(time)) return first;
                var p = EntityManager.GetComponentData<CPatience>(first);
                float margin = Math.Min(time * 0.20f, p.StartTime <= 1f ? 0.10f / p.LastUpdateRate : 8f);
                int size = TablePartySize(first);
                var small = ready.TakeWhile(g => ServerSeconds(g) <= time + margin)
                    .Select(g => new { Group = g, Size = TablePartySize(g) })
                    .Where(t => t.Size > 0 && t.Size <= 2 && t.Size < size)
                    .OrderBy(t => t.Size).FirstOrDefault();
                if (small == null) return first;
                deferred = first;
                return small.Group;
            }
        }

        Entity PendingTacoPreparationGroup() => NextTacoGroup();

        // The pair remains on manual service until both groups have finished.
        readonly HashSet<Entity> manualTacoGroups = new HashSet<Entity>();
        bool ManualTacoService()
        {
            if (manualTacoGroups.Count == 0) return false;
            var open = ServerOpenGroups();
            if (open.Any(g => manualTacoGroups.Contains(g))) return true;
            manualTacoGroups.Clear();
            return false;
        }

        bool EmergencyTacoGroup(Entity group) => PatienceBelow(group, 0.20f)
            || (ServerSeconds(group) <= 8f && EntityManager.GetComponentData<CPatience>(group).StartTime > 1f);

        int TacoPreparationTarget(bool cheese, Entity candidate = default)
        {
            int baseline = TacoPrep.PortionsPerTray;
            if (candidate == Entity.Null) candidate = PendingTacoPreparationGroup();
            if (candidate == Entity.Null
                || !EntityManager.HasComponent<CGroupMember>(candidate)
                || EntityManager.GetBuffer<CGroupMember>(candidate).Length < 3) return baseline;
            bool cheeseMenu = AvailMatches2(AvailableIngredientsFor(TacoPrep.Individual), TacoPrep.Cheese)
                || Appls.Any(a => HeldIdOf(a.E) == TacoPrep.Cheese);
            bool flexible = cheeseMenu && BusyDoor() && Appls.Any(ServerBuffet)
                && Appls.Count(a => IsServiceCounter(a) && !ServerBuffet(a)) == 1;
            if (cheeseMenu && !cheese && !flexible) return baseline;
            if (ClaimedByOther(cheese ? "taco:batch:cheese" : "taco:batch:plain")) return baseline * 2;
            // Leave one usable counter free for preparation and tray exchange.
            // Evaluate from the cook's position for both roles, never the waiter's room.
            var cooks = agents.Where(a => !a.RemoveMe && (a.Role == BotRole.Cook || a.Role == BotRole.All)
                && a.Me != Entity.Null && EntityManager.Exists(a.Me) && HasInteractionPosition(a.Me)).ToList();
            var storage = Appls.Where(a => a.HasHolder && !a.IsTable && IsStash(a) && !ServerBuffet(a)
                && !IsReturnCounter(a) && HasInteractionPosition(a.E)
                && (HeldBy(a.E) == Entity.Null || ServerTray(HeldBy(a.E)))
                && cooks.Any(c => nav.Path(PosOf(c.Me), new HashSet<UnityEngine.Vector2Int>(nav.StandingCells(a.Pos))) != null)).ToList();
            // Partial trays consume a whole slot. Include the additional trays
            // needed for the target, then reserve one physical tray and counter
            // for exchange instead of filling every slot with small leftovers.
            var stored = storage.Select(a => HeldBy(a.E)).Where(ServerTray).Distinct().ToList();
            int plain = stored.Where(t => ServerReadyTray(t, false)).Sum(TacoPortions);
            int withCheese = stored.Where(t => ServerReadyTray(t, true)).Sum(TacoPortions);
            // Under single-pass pressure keep the extra tray convertible until
            // the order is known. One counter and tray remain for exchange.
            if (flexible && cheese) return baseline;
            int missingPlain = Math.Max(0, (cheeseMenu && !flexible ? baseline : baseline * 2) - plain);
            int missingCheese = cheeseMenu ? Math.Max(0, (flexible ? baseline : baseline * 2) - withCheese) : 0;
            int additional = (missingPlain + baseline - 1) / baseline
                + (missingCheese + baseline - 1) / baseline;
            int occupied = stored.Count(t => !IsEmptyTacoTray(t));
            if (occupied + additional + 1 > storage.Count) return baseline;

            var loose = Appls.Where(a => a.HasHolder).Select(a => HeldBy(a.E))
                .Concat(agents.Where(a => !a.RemoveMe && a.Me != Entity.Null).Select(a => HeldBy(a.Me)))
                .Where(ServerTray).Distinct().ToList();
            int available = 0;
            foreach (var rack in Appls.Where(a => EntityManager.HasComponent<CItemProvider>(a.E)))
            {
                var provider = EntityManager.GetComponentData<CItemProvider>(rack.E);
                int item = provider.Available <= 0 || provider.ProvidedItem == 0
                    ? provider.DefaultProvidedItem : provider.ProvidedItem;
                if (item == TacoPrep.EmptyTray) available += Math.Max(0, provider.Available);
            }
            int committed = loose.Count(t => !IsEmptyTacoTray(t));
            return committed + additional + 1 <= loose.Count + available ? baseline * 2 : baseline;
        }

        bool CanRelayTacoStock(Appl source)
        {
            if (!IsStash(source) || source.IsTable || ServerBuffet(source)) return false;
            foreach (var cook in agents.Where(c => !c.RemoveMe && (c.Role == BotRole.Cook || c.Role == BotRole.All)
                && HasInteractionPosition(c.Me)))
            {
                var cells = new HashSet<UnityEngine.Vector2Int>(nav.StandingCells(source.Pos));
                if (nav.Path(PosOf(cook.Me), cells) == null) continue;
                foreach (var pass in Appls)
                {
                    if (pass.E == source.E || !pass.HasHolder || pass.IsTable || Reserved.Contains(pass.E)
                        || IsReturnCounter(pass) || !IsServiceCounter(pass)
                        || !HasInteractionPosition(pass.E) || ServerPath(pass, false) == null) continue;
                    var item = HeldBy(pass.E);
                    // With a single pass, the waiter can take the first tray to
                    // free the same counter for the cook's next delivery.
                    if (item != Entity.Null && !ServerReadyTray(item, true) && !ServerReadyTray(item, false)) continue;
                    if (nav.Path(PosOf(cook.Me), new HashSet<UnityEngine.Vector2Int>(nav.StandingCells(pass.Pos))) != null) return true;
                }
            }
            return false;
        }

        // Ask the first table as soon as it is ready. Only a second, emergency
        // table needs a reserve for manual service while a buffet is installed.
        // A second waiter can take a second table while the first owns the
        // active delivery. Keep enough accessible food for both varieties.
        bool ParallelTacoPrompt(Entity candidate)
        {
            if (candidate == Entity.Null || !BusyDoor() || MyHeld() != Entity.Null) return false;
            var open = ServerOpenGroups();
            if (open.Count != 1 || ManualTacoService()) return false;
            if (!agents.Any(a => a != cur && !a.RemoveMe && a.Role == BotRole.Server
                && a.Me != Entity.Null && EntityManager.Exists(a.Me))) return false;
            if (!ClaimedByOther("taco-service-group:" + open[0].Index)) return false;
            if (Appls.Any(a => ServerBuffet(a) && (HeldBy(a.E) != Entity.Null || ServerBuffetNeeded(a)))) return false;
            if (Appls.Count(a => IsServiceCounter(a) && HasInteractionPosition(a.E)
                && ServerPath(a, false) != null) < 2) return false;
            bool cheese = AvailMatches2(AvailableIngredientsFor(TacoPrep.Individual), TacoPrep.Cheese)
                || Appls.Any(a => ServerReadyTray(HeldBy(a.E), true));
            int reserve = TacoPrep.PortionsPerTray * Math.Max(1, TablePartySize(candidate));
            return ServerTacoStockCoversOpenOrders(Entity.Null, reserve, cheese ? reserve : 0);
        }

        bool ServerCanOpenTacoOrder(Entity candidate = default)
        {
            var open = ServerOpenGroups();
            bool buffet = Appls.Any(ServerBuffet);
            if (open.Count >= 2 || ManualTacoService()) return ServerPromptBlocked("manual service active");
            if (open.Count == 1 && !ParallelTacoPrompt(candidate) && (candidate == Entity.Null || !EmergencyTacoGroup(candidate)
                || ServerSeconds(candidate) >= ServerSeconds(open[0])))
                return ServerPromptBlocked("open order remains");
            using (var q = EntityManager.CreateEntityQuery(typeof(CAssignedTable)))
            using (var groups = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach (var group in groups)
                    if (EntityManager.HasComponent<CGroupPromptedForOrder>(group))
                        return ServerPromptBlocked("order being opened group=" + group.Index);
            if (Appls.Any(StaleBuffetTray)) return ServerPromptBlocked("unowned buffet tray");
            if (open.Count == 0)
            {
                serverGateReason = null;
                return true;
            }
            if (ParallelTacoPrompt(candidate)) return true;
            if (!buffet) return true;
            // An emergency pair switches off buffet service. Under door pressure
            // keep the active table moving unless food and returns have separate
            // salon-accessible passes; kitchen-only counters cannot support it.
            if (BusyDoor() && Appls.Count(a => IsServiceCounter(a) && !ServerBuffet(a)
                && HasInteractionPosition(a.E) && ServerPath(a, false) != null) < 2)
                return ServerPromptBlocked("single pass serving active table");
            if (Appls.Any(a => ServerBuffet(a) && (HeldBy(a.E) != Entity.Null || ServerBuffetNeeded(a))))
                return ServerPromptBlocked("buffet in use");
            bool cheese = AvailMatches2(AvailableIngredientsFor(TacoPrep.Individual), TacoPrep.Cheese)
                || Appls.Any(a => HeldIdOf(a.E) == TacoPrep.Cheese);
            int reserve = TacoPrep.PortionsPerTray;
            return ServerTacoStockCoversOpenOrders(Entity.Null, reserve, cheese ? reserve : 0)
                || ServerPromptBlocked("no spare stock for manual service");
        }

        // For every table interaction, approach an
        // unobstructed edge of the table itself, never a guest's chair.
        List<Vector3> OrderPath(HashSet<Vector2Int> goals)
        {
            var blocked = MovementTraffic();
            blocked.UnionWith(occupiedSeats);
            return nav.ServicePath(MyPos, goals, false, blocked);
        }

        Appl OrderTarget(Entity group)
        {
            var em = EntityManager;
            if (!em.HasComponent<CAssignedTable>(group)) return null;
            var table = em.GetComponentData<CAssignedTable>(group).Table;
            var set = em.HasComponent<CPartOfTableSet>(table) ? em.GetComponentData<CPartOfTableSet>(table).TableSet : table;
            return Appls.Where(a => a.IsTable && HasInteractionPosition(a.E) && (a.E == table || a.E == set ||
                    (em.HasComponent<CPartOfTableSet>(a.E) && em.GetComponentData<CPartOfTableSet>(a.E).TableSet == set)))
                .Select(a => new { Table = a, Path = OrderPath(ServiceCells(a.E, a.Pos)) })
                .Where(a => a.Path != null).OrderBy(a => a.Path.Count).Select(a => a.Table).FirstOrDefault();
        }

        bool ServerPromptTableMatches(Entity candidate, Entity table, Entity target)
        {
            var em = EntityManager;
            if (!em.Exists(candidate) || !em.HasComponent<CAssignedTable>(candidate)
                || em.GetComponentData<CAssignedTable>(candidate).Table != table
                || !em.HasComponent<CGroupReadyToOrder>(candidate)
                || em.HasComponent<CGroupPromptedForOrder>(candidate)
                || !em.Exists(table) || !HasInteractionPosition(target)) return false;
            var set = em.HasComponent<CPartOfTableSet>(table) ? em.GetComponentData<CPartOfTableSet>(table).TableSet : table;
            return target == table || target == set || (em.HasComponent<CPartOfTableSet>(target)
                && em.GetComponentData<CPartOfTableSet>(target).TableSet == set);
        }

        sealed class ServerPromptChoice
        {
            internal Entity Candidate, WindowFirst;
        }

        ServerPromptChoice SelectServerPrompt(bool criticalOnly, bool allowWindow)
        {
            Entity candidate;
            Entity windowFirst = Entity.Null;
            var em = EntityManager;
            ObserveServerGroups();
            var opened = ServerOpenGroups();
            float openSeconds = opened.Select(ServerSeconds).DefaultIfEmpty(float.PositiveInfinity).Min();
            using (var q = em.CreateEntityQuery(typeof(CGroupReadyToOrder), typeof(CAssignedTable)))
            using (var groups = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                candidate = groups.Where(g => !em.HasComponent<CGroupPromptedForOrder>(g)
                        && !ClaimedByOther("server:group:" + g.Index))
                    .Where(g => !criticalOnly || ServerCritical(g))
                    .Where(g => opened.Count == 0 || (ServerCritical(g) && ServerSeconds(g) < openSeconds))
                    .OrderBy(g => ServerCritical(g) ? 0 : 1)
                    .ThenBy(g => ServerCritical(g) ? ServerSeconds(g) : serverArrival[g])
                    .ThenByDescending(ServerConsumed).ThenBy(g => g.Index).FirstOrDefault(g => OrderTarget(g) != null);
            if (candidate == Entity.Null && allowWindow && opened.Count > 0)
            {
                using (var q = em.CreateEntityQuery(typeof(CGroupReadyToOrder), typeof(CAssignedTable)))
                using (var groups = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                    candidate = groups.Where(g => !em.HasComponent<CGroupPromptedForOrder>(g)
                            && !ClaimedByOther("server:group:" + g.Index))
                        .OrderBy(g => windowTrial != null && g == windowTrial.Second ? 0 : 1)
                        .ThenBy(ServerSeconds).ThenBy(g => serverArrival[g]).FirstOrDefault(g => OrderTarget(g) != null);
                var first = opened.OrderBy(ServerSeconds).FirstOrDefault();
                if (candidate == Entity.Null || first == Entity.Null || !TryOrderWindow(first, candidate)) return null;
                windowFirst = first;
            }
            if (candidate == Entity.Null) return null;
            if (opened.Count > 0 && windowFirst == Entity.Null)
            {
                if (ServerCritical(candidate)) ForceOrderWindow(candidate); // settle only this candidate's forced wait
                else
                {
                    var first = opened.OrderBy(ServerSeconds).FirstOrDefault();
                    if (first == Entity.Null || !TryOrderWindow(first, candidate)) return null;
                    windowFirst = first;
                }
            }
            return new ServerPromptChoice { Candidate = candidate, WindowFirst = windowFirst };
        }

        IEnumerable<int> PromptServerOrder(bool criticalOnly, Action committed = null, ServerPromptChoice prepared = null, bool allowWindow = true)
        {
            R = false;
            if (Now < serverPromptAfter || ClaimedByOther("server:prompt")) yield break;
            Snapshot();
            bool tacoGate = IsServer && MenuItems().Contains(TacoPrep.Individual);
            if (tacoGate && MyHeld() != Entity.Null) yield break;
            if (!tacoGate && StartedMealGroup() != Entity.Null) yield break;
            // ServeReadyTacos handles routine clearing after the first prompt.
            // Food left on the buffet must still be removed before any new group.
            if ((!tacoGate || Appls.Any(StaleBuffetTray)) && MyHeld() == Entity.Null)
            {
                foreach (var step in ServerCleanupTrays()) yield return step;
                if (R || MyHeld() != Entity.Null) yield break;
                Snapshot();
            }
            MaintainServerReturnCounter();
            if (!tacoGate && (Appls.Any(StaleBuffetTray) || !ServerTacoStockCoversOpenOrders())) yield break;
            var em = EntityManager;
            Entity candidate;
            Entity deferred = Entity.Null;
            Entity windowFirst = Entity.Null;
            if (tacoGate)
            {
                candidate = NextTacoGroup(true);
                if (candidate == Entity.Null || !ServerCanOpenTacoOrder(candidate)) yield break;
                // Take a finished tray before walking away from the table.
                // Only a congested entrance justifies a separate trip.
                if (!ServerCritical(candidate) && ServerOpenGroups().Count == 0)
                {
                    bool busy = BusyDoor();
                    var done = Appls.Where(a => a.IsTable && !Reserved.Contains(a.E)
                            && (busy || (a.Pos - MyPos).sqrMagnitude <= 2.25f)
                            && ServerTray(HeldBy(a.E)) && !ServerTableNeedsTray(a, HeldBy(a.E))
                            && ServerPath(a, false) is { } path && (busy || path.Count <= 1))
                        .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
                    if (done != null && (ServerParking(Entity.Null) != null
                        || (IsEmptyTacoTray(HeldBy(done.E)) && Appls.Any(a => !Reserved.Contains(a.E)
                            && TacoRackHasRoom(a) && CanReachTacoReturn(a)))))
                    {
                        foreach (var step in ServerClearTray(done)) yield return step;
                        if (R || MyHeld() != Entity.Null) yield break;
                        Snapshot();
                        if (NextTacoGroup(true) != candidate || !ServerCanOpenTacoOrder(candidate)) yield break;
                    }
                }
            }
            else
            {
                var choice = prepared ?? SelectServerPrompt(criticalOnly, allowWindow && criticalOnly);
                if (choice == null) yield break;
                candidate = choice.Candidate;
                windowFirst = choice.WindowFirst;
                if (!em.Exists(candidate) || !em.HasComponent<CAssignedTable>(candidate)
                    || !em.HasComponent<CGroupReadyToOrder>(candidate)
                    || em.HasComponent<CGroupPromptedForOrder>(candidate)
                    || ClaimedByOther("server:group:" + candidate.Index)) yield break;
                var opened = ServerOpenGroups();
                if (opened.Count > 0 && !ServerCritical(candidate)
                    && (windowFirst == Entity.Null || !opened.Contains(windowFirst) || !CanUseWindow(windowFirst))) yield break;
            }

            var promptTrial = windowTrials.FirstOrDefault(t => t.Second == candidate && !t.Admitted);
            string key = "server:group:" + candidate.Index;
            Claim("server:prompt"); Claim(key);
            try
            {
                var table = em.GetComponentData<CAssignedTable>(candidate).Table;
                var edge = OrderTarget(candidate);
                if (edge == null) yield break;
                var target = edge.E;
                bool promptCommitted = false;
                Status = "Taking order";
                foreach (var _ in Go(target, takingOrder: true))
                {
                    if (!promptCommitted && body.MoveWorld.sqrMagnitude > .0001f)
                    { committed?.Invoke(); promptCommitted = true; }
                    yield return 0;
                }
                if (!R) yield break;
                if (promptTrial != null && !windowTrials.Contains(promptTrial)) yield break;
                R = false;
                if (!em.Exists(candidate) || !em.HasComponent<CAssignedTable>(candidate) ||
                    em.GetComponentData<CAssignedTable>(candidate).Table != table ||
                    !em.HasComponent<CGroupReadyToOrder>(candidate)) yield break;
                if (tacoGate && !ServerPromptTableMatches(candidate, table, target)) yield break;
                Snapshot();
                if (!tacoGate && StartedMealGroup() != Entity.Null) yield break;
                var currentOpen = ServerOpenGroups();
                if (tacoGate && currentOpen.Count >= 2) yield break;
                if (currentOpen.Count > 0 && !ServerCritical(candidate) && !(tacoGate && ParallelTacoPrompt(candidate))
                    && (windowFirst == Entity.Null || !currentOpen.Contains(windowFirst) || !CanUseWindow(windowFirst))) yield break;
                if (!tacoGate && ServerCritical(candidate))
                    ForceOrderWindow(candidate);
                float start = Now;
                bool promptLogged = false;
                while (em.Exists(candidate) && em.HasComponent<CGroupReadyToOrder>(candidate) && Now - start < 2f)
                {
                    if (!em.HasComponent<CAssignedTable>(candidate) || em.GetComponentData<CAssignedTable>(candidate).Table != table ||
                        (tacoGate && ServerOpenGroups().Count >= 2)) yield break;
                    if (tacoGate && !ServerPromptTableMatches(candidate, table, target)) yield break;
                    Snapshot();
                    if (tacoGate)
                    {
                        if (NextTacoGroup(true, candidate, out deferred) != candidate || !ServerCanOpenTacoOrder(candidate))
                        { R = false; yield break; }
                    }
                    else if (Appls.Any(StaleBuffetTray) || !ServerTacoStockCoversOpenOrders()) { R = false; yield break; }
                    if (!HasInteractionPosition(target) || !ServiceContact(target)) { R = false; yield break; }
                    body.MoveWorld = ContactDirection(target);
                    // Go's facing can drift while customers/players move. Never
                    // press Act against another table during this retry loop.
                    if (!FaceMatches(target)) { body.Act = false; yield return 0; continue; }
                    if (tacoGate && !promptLogged)
                    {
                        currentOpen = ServerOpenGroups();
                        string mode = currentOpen.Count > 0 ? (ParallelTacoPrompt(candidate) ? "parallel-pair" : "manual-pair") : "first-ready";
                        Log("SERVER opening order group=" + candidate.Index + " table=" + table.Index + " target=" + target.Index
                            + " priority=" + ServerSeconds(candidate).ToString("F3") + " mode=" + mode
                            + " party=" + TablePartySize(candidate) + " door=" + waitingAtDoor
                            + " deferred=" + (deferred == Entity.Null ? "-" : deferred.Index.ToString()));
                        promptLogged = true;
                    }
                    if (promptTrial != null && windowTrials.Contains(promptTrial)) promptTrial.Prompting = true;
                    if (!promptCommitted) { committed?.Invoke(); promptCommitted = true; }
                    body.Act = true;
                    yield return 0;
                }
                R = em.Exists(candidate) && !em.HasComponent<CGroupReadyToOrder>(candidate);
                if (R) ConfirmWindowAdmission(candidate);
                if (R) RecordServiceWork("ordered", candidate, target);
                if (tacoGate && R)
                {
                    if (deferred != Entity.Null) deferredDoorGroup = deferred;
                    else if (candidate == deferredDoorGroup) deferredDoorGroup = Entity.Null;
                    if (currentOpen.Count == 1)
                    {
                        manualTacoGroups.Add(currentOpen[0]);
                        manualTacoGroups.Add(candidate);
                    }
                    Log("SERVER opened order group=" + candidate.Index + " table=" + table.Index);
                }
                serverPromptAfter = Now + 1f;
            }
            finally
            {
                if (promptTrial != null)
                {
                    promptTrial.Prompting = false;
                    if (!promptTrial.Admitted && windowTrials.Contains(promptTrial))
                    {
                        // Keep the selected action across an aborted approach; retries
                        // must not become new random policy samples.
                        promptTrial.RetryAfter = Now + 2f;
                        windowTrial = promptTrial;
                        serverPromptAfter = promptTrial.RetryAfter;
                    }
                }
                Release(key); Release("server:prompt");
            }
        }
    }
}
