using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        Entity serverNeedsCounter;
        Entity serverNeedsCounterItem;
        float serverNeedsCounterUntil;

        void RequestServerCounter(Entity exclude)
        {
            if (cur == null || cur.Role != BotRole.Server) return;
            var counter = Appls.Where(a => a.E != exclude && IsServiceCounter(a)
                    && EntityManager.Exists(a.E) && HeldBy(a.E) != Entity.Null)
                .Where(a => ServerPath(a, false) != null)
                .OrderBy(a => IsReturnCounter(a) ? 0 : 1)
                .ThenBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
            if (counter == null) { ClearServerCounterRequest(); return; }
            serverNeedsCounter = counter.E;
            serverNeedsCounterItem = HeldBy(counter.E);
            serverNeedsCounterUntil = Now + 6f;
        }

        void MaintainServerReturnCounter()
        {
            var counter = Appls.FirstOrDefault(a => IsReturnCounter(a) && EntityManager.Exists(a.E)
                && ServerPath(a, false) != null);
            if (counter != null && HeldBy(counter.E) != Entity.Null)
            {
                // An empty-handed waiter can collect useful food itself, including
                // on the only pass. Requesting its removal races that pickup and
                // repeatedly sends the same ready tray back into the kitchen.
                var tray = HeldBy(counter.E);
                if (MyHeld() == Entity.Null && ((ServerReadyTray(tray, true) && HasOpenTacoDemand(true))
                    || (ServerReadyTray(tray, false) && HasOpenTacoDemand(false))))
                {
                    if (serverNeedsCounter == counter.E) ClearServerCounterRequest();
                    return;
                }
                serverNeedsCounter = counter.E;
                serverNeedsCounterItem = HeldBy(counter.E);
                serverNeedsCounterUntil = Now + 6f;
            }
            else ServerCounterRequested();
        }

        bool ServerCounterRequested()
        {
            if (serverNeedsCounter != Entity.Null && Now < serverNeedsCounterUntil
                && EntityManager.Exists(serverNeedsCounter) && serverNeedsCounterItem != Entity.Null
                && EntityManager.Exists(serverNeedsCounterItem)
                && HeldBy(serverNeedsCounter) == serverNeedsCounterItem) return true;
            ClearServerCounterRequest();
            return false;
        }

        void ClearServerCounterRequest()
        {
            serverNeedsCounter = Entity.Null;
            serverNeedsCounterItem = Entity.Null;
            serverNeedsCounterUntil = 0;
        }

        bool ServerTray(Entity item) => ItemId(item) == TacoPrep.Tray || IsEmptyTacoTray(item);

        bool ServerReadyTray(Entity item, bool cheese) => TacoPrep.MatchesVariant(ItemId(item), TacoComponents(item), cheese)
            && TacoPortions(item) > 0;

        bool ServerWaiting(Order order, bool cheese) => EntityManager.Exists(order.Group)
            && EntityManager.HasComponent<CWaitingForItem>(order.Group)
            && EntityManager.HasComponent<CAssignedTable>(order.Group) && HasWaitingTaco(order.Group, cheese)
            && TacoBatchReady(order.Group) && !HumanDeliveringTacos(order.Group, cheese);

        bool ServerTableNeedsTray(Appl table, Entity tray)
        {
            return (ServerReadyTray(tray, false) && TacoTableNeeded(table, false))
                || (ServerReadyTray(tray, true) && TacoTableNeeded(table, true));
        }

        bool ServerPartiallyServed(Entity group)
        {
            var waiting = EntityManager.GetBuffer<CWaitingForItem>(group);
            for (int i = 0; i < waiting.Length; i++)
                if (waiting[i].Satisfied && !waiting[i].IsSide && waiting[i].ItemID == TacoPrep.Individual) return true;
            return false;
        }

        bool ServerBuffet(Appl a) => a.Id == TacoPrep.Buffet || EntityManager.HasComponent<CProvidesBuffet>(a.E);

        // Preserve a buffet only while a customer actually targets this appliance.
        bool ServerBuffetNeeded(Appl source)
        {
            if (!ServerBuffet(source)) return false;
            using (var q = EntityManager.CreateEntityQuery(typeof(CGoingToBuffet)))
            using (var customers = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach (var customer in customers)
                    if (EntityManager.GetComponentData<CGoingToBuffet>(customer).Buffet == source.E) return true;
            return false;
        }

        List<Vector3> ServerPath(Appl a, bool allowKitchen) => nav.ServicePath(MyPos,
            new HashSet<Vector2Int>(nav.StandingCells(a.Pos)), allowKitchen);

        bool ServerSource(Appl a, bool cheese, Entity group) => ServerAvailableSource(a, cheese)
            && ServerCanAllocateTaco(group, cheese, HeldBy(a.E));

        bool ServerAvailableSource(Appl a, bool cheese) => EntityManager.Exists(a.E)
            && a.HasHolder && (a.IsTable || IsStash(a) || ServerBuffet(a))
            && ServerReadyTray(HeldBy(a.E), cheese)
            && (Now < tacoMergeRefusedUntil || !WaitForLargerTacoTray(a, cheese))
            && (!a.IsTable || !ServerTableNeedsTray(a, HeldBy(a.E)))
            && !WaitingForBuffetCustomers(a);

        bool ServerBuffetCoversGroup(Entity group, bool cheese)
        {
            int portions = Appls.Where(a => ServerBuffet(a) && ServerReadyTray(HeldBy(a.E), cheese)
                    && WaitingForBuffetCustomers(a))
                .Select(a => HeldBy(a.E)).Distinct().Sum(TacoPortions);
            if (portions <= 0) return false;
            var demand = OpenTacoDemand();
            return demand.TryGetValue(group, out var counts) && counts[cheese ? 1 : 0] > 0
                && portions >= counts[cheese ? 1 : 0];
        }

        // Grab spans multiple frames. Diners can finish the last portion and
        // replace the meal entity with an empty tray before the check runs.
        bool ServerTrayDropped(Appl target, Entity carried)
        {
            if (MyHeld() != Entity.Null || !EntityManager.Exists(target.E)) return false;
            var after = HeldBy(target.E);
            return after == carried || (target.IsTable && IsEmptyTacoTray(after));
        }

        IEnumerable<int> ServeReadyTacos(List<Order> orders)
        {
            R = false;
            Snapshot();
            var serviceOrders = ServerOrderPriority(orders).GroupBy(o => new { o.Group, Cheese = TacoPrep.WantsCheese(o.Comps, o.ExtraId) })
                .Select(g => g.First()).ToList();
            // Deliver reachable food before collecting unrelated table leftovers.
            // Otherwise cleanup can occupy our hands and ask the cook to move
            // the very tray we could have taken from the only pass.
            bool readyDelivery = serviceOrders.Any(o => ServerWaiting(o, TacoPrep.WantsCheese(o.Comps, o.ExtraId))
                && !ClaimedByOther("taco-service-group:" + o.Group.Index)
                && !ServerBuffetCoversGroup(o.Group, TacoPrep.WantsCheese(o.Comps, o.ExtraId))
                && !Appls.Any(a => TacoTableFor(a, o.Group)
                    && ServerReadyTray(HeldBy(a.E), TacoPrep.WantsCheese(o.Comps, o.ExtraId)))
                && Appls.Any(a => a.HasHolder && TacoTableFor(a, o.Group) && !Reserved.Contains(a.E)
                    && HeldBy(a.E) == Entity.Null && ServerPath(a, false) != null)
                && Appls.Any(a => !Reserved.Contains(a.E)
                    && ServerSource(a, TacoPrep.WantsCheese(o.Comps, o.ExtraId), o.Group)
                    && ServerPath(a, false) != null));
            bool urgentPartial = serviceOrders.Any(o => ServerCritical(o.Group)
                && ServerPartiallyServed(o.Group));
            if (MyHeld() == Entity.Null && !urgentPartial && (!readyDelivery || Appls.Any(StaleBuffetTray)))
            {
                foreach (var step in ServerCleanupTrays()) yield return step;
                if (R || MyHeld() != Entity.Null) yield break;
            }
            foreach (var order in serviceOrders)
            {
                bool cheese = TacoPrep.WantsCheese(order.Comps, order.ExtraId);
                string key = "taco-service-group:" + order.Group.Index;
                if (!ServerWaiting(order, cheese) || ClaimedByOther(key)) continue;
                // A tray already on any member of this table set is already serving it.
                if (Appls.Any(a => TacoTableFor(a, order.Group) && ServerReadyTray(HeldBy(a.E), cheese))) continue;
                // Leave assigned buffet trays alone. A second tray may still be
                // needed at the table when more than one full tray was ordered.
                if (ServerBuffetCoversGroup(order.Group, cheese)) continue;
                var tables = Appls.Where(a => a.HasHolder && TacoTableFor(a, order.Group) && !Reserved.Contains(a.E))
                    .Where(a => ServerPath(a, false) != null).OrderBy(a => (a.Pos - MyPos).sqrMagnitude).ToList();
                var target = tables.FirstOrDefault(a => HeldBy(a.E) == Entity.Null);
                if (target == null)
                {
                    // Clear only reusable trays which no customer at this table still needs.
                    var blocked = tables.FirstOrDefault(a => ServerTray(HeldBy(a.E)) && !ServerTableNeedsTray(a, HeldBy(a.E)));
                    if (blocked != null && MyHeld() == Entity.Null)
                    {
                        Claim(key);
                        try { foreach (var step in ServerClearTray(blocked)) yield return step; }
                        finally { Release(key); }
                        bool cleared = R;
                        R = false;
                        if (cleared || MyHeld() != Entity.Null) yield break;
                    }
                    continue;
                }
                Entity carried = MyHeld();
                if (carried != Entity.Null && (!ServerReadyTray(carried, cheese)
                    || !ServerCanAllocateTaco(order.Group, cheese, carried))) continue;
                int needed = System.Math.Min(TacoPrep.PortionsPerTray, orders.Count(o => o.Group == order.Group
                    && TacoPrep.WantsCheese(o.Comps, o.ExtraId) == cheese));
                var source = carried == Entity.Null ? Appls.Where(a => !Reserved.Contains(a.E) && ServerSource(a, cheese, order.Group))
                    .Where(a => ServerPath(a, false) != null)
                    .OrderBy(a => TacoPortions(HeldBy(a.E)) >= needed ? 0 : 1)
                    .ThenBy(a => TacoPortions(HeldBy(a.E)) >= needed
                        ? TacoPortions(HeldBy(a.E)) - needed : -TacoPortions(HeldBy(a.E)))
                    .ThenBy(a => ServerBuffet(a) ? 1 : 0)
                    .ThenBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault() : null;
                if (carried == Entity.Null && source == null) continue;
                Status = "Serving tacos";
                Log("SERVER choice group=" + order.Group.Index + " need=" + needed
                    + " source=" + (source == null ? "hand" : source.E.Index.ToString())
                    + " portions=" + TacoPortions(source == null ? carried : HeldBy(source.E)));
                Claim(key);
                Reserved.Add(target.E);
                if (source != null) Reserved.Add(source.E);
                bool delivered = false;
                Entity deliveredTo = target.E;
                var selected = source == null ? Entity.Null : HeldBy(source.E);
                string pickup = source != null && IsServiceCounter(source)
                    ? TacoPickupKey(order.Group, source.E, selected) : null;
                if (pickup != null) Claim(pickup);
                try
                {
                    if (source != null)
                    {
                        foreach (var step in Go(source.E)) yield return step;
                        if (!R || !ServerWaiting(order, cheese) || !TacoTableFor(target, order.Group)
                            || HeldBy(target.E) != Entity.Null || HeldBy(source.E) != selected || !ServerSource(source, cheese, order.Group)) { R = false; yield break; }
                        carried = HeldBy(source.E);
                        foreach (var step in Grab(source.E)) yield return step;
                        ServerCounterRequested();
                        if (MyHeld() != carried || HeldBy(source.E) == carried || !ServerReadyTray(carried, cheese)) { R = false; yield break; }
                    }
                    // If the waiter claimed the ready tray first, use the same final-order rule.
                    if (source != null && !ServerBuffet(source) && !source.IsTable && FinishesTacoOrder(carried, cheese))
                    {
                        var buffet = Appls.Where(a => ServerBuffet(a) && a.HasHolder && !Reserved.Contains(a.E)
                            && HeldBy(a.E) == Entity.Null && ServerPath(a, false) != null)
                            .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
                        if (buffet != null)
                        {
                            Reserved.Add(buffet.E);
                            try
                            {
                                foreach (var step in Go(buffet.E)) yield return step;
                                Snapshot();
                                if (R && MyHeld() == carried && ServerWaiting(order, cheese)
                                    && HeldBy(buffet.E) == Entity.Null && FinishesTacoOrder(carried, cheese))
                                {
                                    foreach (var step in Grab(buffet.E)) yield return step;
                                    delivered = MyHeld() == Entity.Null && HeldBy(buffet.E) == carried;
                                    if (delivered) { deliveredTo = buffet.E; RecordBuffetDrop(carried, buffet.E); }
                                }
                            }
                            finally { Reserved.Remove(buffet.E); }
                            if (delivered || MyHeld() != carried) yield break;
                        }
                    }
                    foreach (var step in Go(target.E)) yield return step;
                    if (R && ServerWaiting(order, cheese) && TacoTableFor(target, order.Group)
                        && HeldBy(target.E) == Entity.Null && MyHeld() == carried && ServerReadyTray(carried, cheese))
                    {
                        foreach (var step in Grab(target.E)) yield return step;
                        delivered = ServerTrayDropped(target, carried);
                    }
                }
                finally
                {
                    if (pickup != null) Release(pickup);
                    if (source != null) Reserved.Remove(source.E);
                    Reserved.Remove(target.E);
                    Release(key);
                    R = delivered;
                    if (delivered) Log("SERVER delivered group=" + order.Group.Index
                        + " target=" + deliveredTo.Index);
                    if (delivered) RecordServiceWork("served", carried, deliveredTo);
                }
                // A failed approach may be temporary. Release our own table
                // reservation first so the retry can still choose that table.
                if (!delivered && ServerTray(MyHeld()))
                    foreach (var step in ParkServerTray()) yield return step;
                yield break;
            }
            R = false;
        }

        readonly Dictionary<Entity, float> staleBuffetSince = new Dictionary<Entity, float>();

        IEnumerable<int> ServerCleanupTrays()
        {
            R = false;
            Snapshot();
            MaintainServerReturnCounter();
            foreach (var old in staleBuffetSince.Keys.Where(e => !Appls.Any(a => a.E == e && StaleBuffetTray(a))).ToList())
                staleBuffetSince.Remove(old);
            foreach (var buffet in Appls.Where(StaleBuffetTray))
                if (!staleBuffetSince.ContainsKey(buffet.E)) staleBuffetSince[buffet.E] = Now;
            var sources = Appls.Where(a => !Reserved.Contains(a.E)
                    && ((StaleBuffetTray(a) && (!CookOnDuty() || Now - staleBuffetSince[a.E] >= 3f))
                        || (a.IsTable && ServerTray(HeldBy(a.E)) && !ServerTableNeedsTray(a, HeldBy(a.E)))))
                .Where(a => ServerPath(a, false) != null)
                .OrderBy(a => StaleBuffetTray(a) ? 0 : 1)
                .ThenBy(a => (a.Pos - MyPos).sqrMagnitude).ToList();
            foreach (var source in sources)
            {
                foreach (var step in ServerClearTray(source)) yield return step;
                if (R || MyHeld() != Entity.Null) yield break;
            }
        }

        // When a group is already waiting, its order buffer can outlive the
        // visible indicator. Never infer an order for a group still choosing.
        Order ServerTransferOrder(Entity tray)
        {
            bool cheese = ServerReadyTray(tray, true);
            if (!cheese && !ServerReadyTray(tray, false)) return default;
            var visible = new HashSet<Entity>(TacoServiceOrders().Select(o => o.Group));
            var candidates = OpenTacoDemand()
                .Where(pair => pair.Value[cheese ? 1 : 0] > 0
                    && (visible.Contains(pair.Key) || EntityManager.HasComponent<CGroupAwaitingOrder>(pair.Key)))
                .Select(pair => new Order { Group = pair.Key }).ToList();
            return ServerOrderPriority(candidates).FirstOrDefault(o =>
                !ClaimedByOther("taco-service-group:" + o.Group.Index)
                && ServerWaiting(o, cheese) && ServerCanAllocateTaco(o.Group, cheese, tray)
                && !ServerBuffetCoversGroup(o.Group, cheese)
                && !Appls.Any(a => TacoTableFor(a, o.Group) && ServerReadyTray(HeldBy(a.E), cheese))
                && Appls.Any(a => a.HasHolder && TacoTableFor(a, o.Group) && !Reserved.Contains(a.E)
                    && HeldBy(a.E) == Entity.Null && ServerPath(a, false) != null));
        }

        // Leave the tray in hand. The next decision starts with a fresh
        // snapshot and no reservations from the interrupted return trip.
        bool RedirectServerReturn(Entity tray)
        {
            var order = ServerTransferOrder(tray);
            if (order.Group == Entity.Null) return false;
            Log("SERVER redirect return group=" + order.Group.Index + " portions=" + TacoPortions(tray));
            return true;
        }

        IEnumerable<int> DeliverOrReturnTray(Appl target, Entity tray, Order order)
        {
            bool returning = order.Group == Entity.Null;
            Status = returning ? "Returning tray" : "Serving tacos";
            bool cheese = ServerReadyTray(tray, true);
            float checkAfter = Now + 0.35f;
            foreach (var step in Go(target.E))
            {
                yield return step;
                if (!returning || Now < checkAfter || MyHeld() != tray) continue;
                checkAfter = Now + 0.35f;
                if (RedirectServerReturn(tray)) { body.MoveWorld = Vector2.zero; R = false; yield break; }
            }
            if (!R || MyHeld() != tray || HeldBy(target.E) != Entity.Null) { R = false; yield break; }
            R = false;
            if (returning)
            {
                if (RedirectServerReturn(tray)) yield break;
            }
            else if (!ServerWaiting(order, cheese) || !ServerReadyTray(tray, cheese)
                || !TacoTableFor(target, order.Group) || ServerBuffetCoversGroup(order.Group, cheese)
                || Appls.Any(a => TacoTableFor(a, order.Group) && ServerReadyTray(HeldBy(a.E), cheese))) yield break;
            int portions = IsEmptyTacoTray(tray) ? 0 : TacoPortions(tray);
            foreach (var step in Grab(target.E)) yield return step;
            R = ServerTrayDropped(target, tray);
            if (R) Log("SERVER tray " + (returning ? "parked counter=" + target.E.Index
                : "served group=" + order.Group.Index) + " portions=" + portions);
            if (R && !returning) RecordServiceWork("served", tray, target.E);
            if (R && returning) RecordServiceWork("parked", tray, target.E);
            MaintainServerReturnCounter();
        }

        IEnumerable<int> ServerClearTray(Appl source)
        {
            R = false;
            Status = "Clearing tray";
            if (IsEmptyTacoTray(HeldBy(source.E)))
            {
                foreach (var step in ReturnEmptyTacoTray(source)) yield return step;
                if (R) ClearServerCounterRequest();
                if (R || MyHeld() != Entity.Null) yield break;
            }
            // Prefer a live order, otherwise reserve a reachable service counter.
            var initialTray = HeldBy(source.E);
            if (MyHeld() != Entity.Null || Reserved.Contains(source.E)
                || !ServerTray(initialTray) || ServerTableNeedsTray(source, initialTray)
                || (ServerBuffet(source) && !StaleBuffetTray(source))
                || ServerPath(source, false) == null) yield break;
            var order = ServerTransferOrder(initialTray);
            bool transfer = order.Group != Entity.Null;
            bool cheese = transfer && ServerReadyTray(initialTray, true);
            var park = transfer ? Appls.Where(a => a.E != source.E && a.HasHolder && TacoTableFor(a, order.Group)
                    && !Reserved.Contains(a.E) && HeldBy(a.E) == Entity.Null && ServerPath(a, false) != null)
                .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault() : ServerParking(source.E);
            if (park == null)
            {
                // Only the active table or an unsafe buffet can justify moving
                // food off a full pass. An unrelated table can wait for a free
                // return slot without triggering a kitchen round trip.
                bool activeTable = source.IsTable && OpenTacoDemand().Keys.Any(g => TacoTableFor(source, g));
                bool blockedTable = activeTable && IsEmptyTacoTray(initialTray) && CookOnDuty();
                bool usefulPass = Appls.Any(a => IsServiceCounter(a) && ServerPath(a, false) != null
                    && ((ServerReadyTray(HeldBy(a.E), true) && HasOpenTacoDemand(true))
                        || (ServerReadyTray(HeldBy(a.E), false) && HasOpenTacoDemand(false))));
                if (activeTable || StaleBuffetTray(source) || !usefulPass) RequestServerCounter(source.E);
                if (!blockedTable && !StaleBuffetTray(source)) yield break;
                if (blockedTable && serverNeedsCounter == Entity.Null) yield break;
                Reserved.Add(source.E);
                try
                {
                    foreach (var step in Go(source.E)) yield return step;
                    if (!R || MyHeld() != Entity.Null || !EntityManager.Exists(source.E)
                        || HeldBy(source.E) != initialTray || (blockedTable
                            ? !IsEmptyTacoTray(initialTray) : !StaleBuffetTray(source)))
                    { R = false; yield break; }
                    foreach (var step in Grab(source.E)) yield return step;
                    ServerCounterRequested();
                    R = MyHeld() == initialTray && HeldBy(source.E) != initialTray;
                    RequestServerCounter(source.E);
                }
                finally { Reserved.Remove(source.E); }
                yield break;
            }
            MaintainServerReturnCounter();
            string key = transfer ? "taco-service-group:" + order.Group.Index : null;
            if (key != null) Claim(key);
            Reserved.Add(source.E);
            Reserved.Add(park.E);
            try
            {
                foreach (var step in Go(source.E)) yield return step;
                var tray = HeldBy(source.E);
                if (!R || tray != initialTray || !ServerTray(tray) || ServerTableNeedsTray(source, tray)
                    || (ServerBuffet(source) && !StaleBuffetTray(source))
                    || HeldBy(park.E) != Entity.Null || (transfer && !ServerWaiting(order, cheese))) { R = false; yield break; }
                foreach (var step in Grab(source.E)) yield return step;
                ServerCounterRequested();
                if (MyHeld() != tray || HeldBy(source.E) == tray) { R = false; yield break; }
                if (source.IsTable) RecordServiceWork("cleared", tray, source.E);
                if (!transfer && RedirectServerReturn(tray)) { R = false; yield break; }
                foreach (var step in DeliverOrReturnTray(park, tray, order)) yield return step;
            }
            finally
            {
                Reserved.Remove(source.E); Reserved.Remove(park.E);
                if (key != null) Release(key);
            }
        }

        Appl ServerParking(Entity exclude)
        {
            return Appls.Where(a => a.E != exclude && IsServiceCounter(a) && !ServerBuffet(a)
                    && !Reserved.Contains(a.E) && EntityManager.Exists(a.E) && HeldBy(a.E) == Entity.Null)
                .Where(a => ServerPath(a, false) != null)
                .OrderBy(a => IsReturnCounter(a) ? 0 : 1).ThenBy(TacoCounterDistance).ThenBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
        }

        IEnumerable<int> ParkServerTray()
        {
            R = false;
            var tray = MyHeld();
            if (!ServerTray(tray)) yield break;
            if (IsEmptyTacoTray(tray))
            {
                foreach (var step in ReturnHeldTacoTray()) yield return step;
                if (R || MyHeld() == Entity.Null) yield break;
                tray = MyHeld();
            }
            Snapshot();
            MaintainServerReturnCounter();
            var order = ServerTransferOrder(tray);
            var park = order.Group == Entity.Null ? ServerParking(Entity.Null) : Appls.FirstOrDefault(a =>
                a.HasHolder && TacoTableFor(a, order.Group) && HeldBy(a.E) == Entity.Null
                && !Reserved.Contains(a.E) && ServerPath(a, false) != null);
            string key = order.Group == Entity.Null ? null : "taco-service-group:" + order.Group.Index;
            if (park == null) { RequestServerCounter(Entity.Null); yield break; }
            if (key != null) Claim(key);
            MaintainServerReturnCounter();
            Reserved.Add(park.E);
            try
            {
                foreach (var step in DeliverOrReturnTray(park, tray, order)) yield return step;
            }
            finally { Reserved.Remove(park.E); if (key != null) Release(key); }
        }
    }
}
