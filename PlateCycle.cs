using System;
using System.Collections.Generic;
using System.Linq;
using Kitchen;
using KitchenData;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        bool BulkWasher(Appl a) => a.Id == -214126192 || a.Id == -823922901;
        int LiveProviderItem(Entity e) => EntityManager.Exists(e) && EntityManager.HasComponent<CItemProvider>(e)
            ? EntityManager.GetComponentData<CItemProvider>(e).ProvidedItem : 0;
        int LiveProviderCount(Entity e) => EntityManager.Exists(e) && EntityManager.HasComponent<CItemProvider>(e)
            ? EntityManager.GetComponentData<CItemProvider>(e).Available : 0;
        bool DishAvailable(Appl a) => Reachable(a) && (!ServerWashNavigation || ServerDishReachable(a)) && !Reserved.Contains(a.E) && !CleanerOwnsTableWaste(a)
            && !ClaimedByOther("wash:" + a.E.Index) && !ClaimedByOther("clean:" + a.E.Index);

        bool StoredDirty(Appl a)
        {
            if (!a.HasStorage || !EntityManager.HasComponent<CItemStored>(a.E)) return false;
            var stored = EntityManager.GetBuffer<CItemStored>(a.E);
            bool found = false;
            for (int i = 0; i < stored.Length; i++)
            {
                int id = ItemId(stored[i].StoredItem);
                if (id == 0) continue;
                if (!dirtyIds.Contains(id) || (DishNeedsClearing(id) && !CanClearPlateRemains())) return false;
                found = true;
            }
            return found;
        }

        bool DishNeedsClearing(int id) => WastePolicy.Remains(id);
        bool LiveDishSource(Entity e)
        {
            if (!EntityManager.Exists(e)) return false;
            int id = HeldIdOf(e);
            if (id != 0) return dirtyIds.Contains(id) && (!DishNeedsClearing(id) || CanClearPlateRemains());
            var a = AppOf(e);
            return a != null && (StoredDirty(a) || (a.IsProvider && LiveProviderCount(e) > 0 && dirtyIds.Contains(LiveProviderItem(e))));
        }
        bool CanWashAt(Appl a, int dirty)
        {
            if (!DishAvailable(a)) return false;
            if (BulkWasher(a))
                return dirty == 1517992271 && (a.Prov.ProvidedItem != 0 ? a.Prov.ProvidedItem : a.Prov.DefaultProvidedItem) == 1517992271 && a.Prov.Maximum > 0 && a.Prov.Available < a.Prov.Maximum
                    && (a.Prov.Available == 0 || dirtyIds.Contains(a.Prov.ProvidedItem))
                    && (a.Id != -823922901 || EntityManager.HasComponent<CIsInactive>(a.E));
            return a.HasHolder && a.Held == Entity.Null && a.Def != null && !a.IsTable && !a.IsBin
                && GameData.Main.ProcessesView.GetRelevantProcess(dirty, a.Id, out var pair) && !pair.IsBad;
        }
        bool DishDestination(Appl source)
        {
            // A partially filled washer exposes its dirty load as a provider.
            // Only the clean unloading path may take plates out of a washer.
            if (BulkWasher(source)) return false;
            if (IsLearningDishwasher && source.IsTable)
            {
                var sides = ServiceCells(source.E, source.Pos);
                if (sides.Count == 0 || GoPath(sides) == null) return false;
            }
            int dirty = source.HeldId != 0 ? source.HeldId : source.Prov.ProvidedItem;
            if (dirty == 0 && StoredDirty(source)) dirty = 1517992271;
            if (DishNeedsClearing(dirty))
            {
                if (!CanClearPlateRemains()) return false;
                dirty = 1517992271;
            }
            if (Appls.Any(a => a.E != source.E && CanWashAt(a, dirty))) return true;
            if (LearnsDishWork) return DishCanPark(source);
            var rack = FindRackFor();
            if (!ServerWashNavigation && !IsRackAppl(source) && rack != null && rack.E != source.E) return true;
            return !ServerWashNavigation && source.IsTable && FreeStash(MyPos) != Entity.Null;
        }

        bool WasherReady(Appl washer)
        {
            if (washer.Id != -823922901) return true;
            var e = washer.E;
            if (!EntityManager.Exists(e) || !EntityManager.HasComponent<CIsInactive>(e)
                || !dirtyIds.Contains(LiveProviderItem(e))) return false;
            var load = EntityManager.GetComponentData<CItemProvider>(e);
            if (load.Available <= 0 || load.Maximum <= 0) return false;
            if (load.Available >= load.Maximum) return true;
            DishwasherStock(washer, out int ready, out int outstanding);
            bool moreDirty = DishwasherHasMoreDirty(washer);
            if (historyDay && LearnsDishWork)
                return washerBatches.ShouldStart(e.Index, load.Available, load.Maximum, ready, outstanding, moreDirty, washerClock);
            return PlatePolicy.StartDishwasher(load.Available, load.Maximum, ready, outstanding, moreDirty);
        }
        bool DishwasherHasMoreDirty(Appl washer)
        {
            // Other machines' loads and dishes underneath meals cannot be collected now.
            if (Appls.Any(a => a.E != washer.E && !BulkWasher(a) && !a.IsSink && !a.IsBin
                && (a.HeldId == 0 || dirtyIds.Contains(a.HeldId))
                && DishAvailable(a) && LiveDishSource(a.E))) return true;
            // A colleague already bringing a dish can still improve the batch.
            return agents.Any(bot => !bot.RemoveMe && EntityManager.Exists(bot.Me)
                && dirtyIds.Contains(ItemId(HeldBy(bot.Me))));
        }

        void DishwasherStock(Appl washer, out int ready, out int outstanding, bool requireReachable = true)
        {
            var e = washer.E;
            var clean = CleanIds();
            ready = 0;
            var items = new HashSet<Entity>();
            foreach (var a in Appls)
            {
                if (a.IsTable || a.E == e || !EntityManager.Exists(a.E) || (requireReachable && !Reachable(a))) continue;
                if (a.IsProvider && clean.Contains(LiveProviderItem(a.E)))
                    ready += Math.Max(0, LiveProviderCount(a.E));
                if (a.HasHolder && HeldBy(a.E) != Entity.Null) items.Add(HeldBy(a.E));
            }
            foreach (var bot in agents.Where(x => !x.RemoveMe && EntityManager.Exists(x.Me)))
                if (HeldBy(bot.Me) != Entity.Null) items.Add(HeldBy(bot.Me));
            ready += items.Count(item => clean.Contains(ItemId(item)));
            var meals = OpenMeals().Where(o => o.Comps != null && o.Comps.Any(id => clean.Contains(id))).ToList();
            outstanding = meals.Count - MealTimingPolicy.Ready(meals, items, MealMatches);
        }

        bool PlatesUrgent()
        {
            Snapshot();
            var clean = CleanIds();
            int ready = 0;
            foreach (var a in Appls.Where(DishAvailable))
            {
                if (a.IsProvider && !BulkWasher(a) && clean.Contains(a.Prov.ProvidedItem)) ready += Math.Max(0, a.Prov.Available);
                if (!a.IsTable && clean.Contains(a.HeldId)) ready++;
            }
            return PlatePolicy.Urgent(ready, PendingOrders().Count > 0);
        }

        IEnumerable<int> ParkDish()
        {
            Snapshot();
            var spot = FreeStash(MyPos);
            R = false;
            if (spot == Entity.Null) yield break;
            foreach (var _ in PutOn(spot)) yield return 0;
        }

        IEnumerable<int> ReturnCleanPlate()
        {
            R = false;
            int id = ItemId(MyHeld());
            if (!CleanIds().Contains(id)) yield break;
            Snapshot();
            DishRecovered(MyHeld());
            if (cur != null && cur.Role == BotRole.Cook && DedicatedWasherOnDuty())
            {
                // Leave spare plates nearby for wash staff, keeping the food pass clear.
                var handoff = Appls.Where(a => IsStash(a) && !IsServiceCounter(a) && !IsReturnCounter(a)
                    && !ServerBuffet(a) && !cfg.AllOutputCells.Contains(Nav.Cell(a.Pos))
                    && HeldBy(a.E) == Entity.Null && !Reserved.Contains(a.E) && !PlatingBlocked(a.E)
                    && !PlatingBusy(a.E) && DishAvailable(a) && CookWalkSteps(a) >= 0 && CookWalkSteps(a) <= 4
                    && agents.Any(w => w != cur && !w.RemoveMe && w.Role == BotRole.Dishwasher
                        && !w.Spec.CleanFloorsOnly && HasInteractionPosition(w.Me)
                        && nav.ServicePath(PosOf(w.Me), new HashSet<UnityEngine.Vector2Int>(nav.StandingCells(a.Pos)), true) != null))
                    .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
                if (handoff != null)
                {
                    Reserved.Add(handoff.E);
                    try { foreach (var step in PutOn(handoff.E)) yield return step; }
                    finally { Reserved.Remove(handoff.E); }
                    if (R) yield break;
                }
            }
            foreach (var a in WaiterRank(Appls.Where(a => a.IsProvider && !BulkWasher(a) && !a.IsDirtyStack
                && DishAvailable(a) && PlatePolicy.CanReturn(id, a.Prov.ProvidedItem != 0 ? a.Prov.ProvidedItem : a.Prov.DefaultProvidedItem,
                    a.Prov.Available, a.Prov.Maximum, a.Prov.PreventReturns)).OrderBy(a => (a.Pos - MyPos).sqrMagnitude)))
            {
                var plate = MyHeld();
                string key = "clean:" + a.E.Index;
                Claim(key);
                try
                {
                    if (!IsServer) { foreach (var _ in PutOn(a.E)) yield return 0; }
                    else
                    {
                        foreach (var _ in WaiterGo(a)) yield return 0;
                        Snapshot();
                        var current = AppOf(a.E);
                        if (R && current != null && MyHeld() == plate && PlatePolicy.CanReturn(id,
                            current.Prov.ProvidedItem != 0 ? current.Prov.ProvidedItem : current.Prov.DefaultProvidedItem,
                            current.Prov.Available, current.Prov.Maximum, current.Prov.PreventReturns))
                        { foreach (var _ in Grab(a.E)) yield return 0; R = MyHeld() == Entity.Null; }
                        else R = false;
                    }
                }
                finally { Release(key); }
                if (R) { RecordServiceWork("restocked", plate, a.E); yield break; }
                if (ItemId(MyHeld()) != id) { R = false; yield break; }
            }
            foreach (var _ in ParkDish()) yield return 0;
        }

        IEnumerable<int> FinishWasher(Appl a, int dirty, bool automatic)
        {
            if (!DishRouteReady(a) || !WasherReady(a)) { R = false; yield break; }
            string key = "wash:" + a.E.Index;
            if (ClaimedByOther(key)) { R = false; yield break; }
            Claim(key);
            try
            {
                if (LiveLearningActive && !IsServer)
                {
                    float routeStarted = Now;
                    foreach (var step in LearnedDishGo(a)) yield return step;
                    DishRouteResult(a, routeStarted, R);
                    if (!R) yield break;
                }
                bool acted = false;
                if (IsServer)
                {
                    foreach (var step in WaiterGo(a)) yield return step;
                    if (!R || !EntityManager.Exists(a.E)) { R = false; yield break; }
                    if (BulkWasher(a) ? !dirtyIds.Contains(LiveProviderItem(a.E)) : HeldIdOf(a.E) != dirty)
                    { R = false; yield break; }
                }
                Reserved.Add(a.E);
                if (BulkWasher(a))
                {
                    if (a.Id == -823922901)
                    {
                        if (!WasherReady(a)) { R = false; yield break; }
                        int startingLoad = LiveProviderCount(a.E);
                        int startingCapacity = EntityManager.GetComponentData<CItemProvider>(a.E).Maximum;
                        Log("DISH start loaded=" + startingLoad + "/" + startingCapacity);
                        if (EntityManager.HasComponent<CIsInactive>(a.E))
                            foreach (var _ in Work(a.E, () => !EntityManager.HasComponent<CIsInactive>(a.E), 2f, () => acted = true)) yield return 0;
                        R = !EntityManager.HasComponent<CIsInactive>(a.E);
                        if (R) washerBatches.Started(a.E.Index, startingLoad, startingCapacity);
                        if (R && acted && cleaningOutcomes.TryGetValue(cur.Index, out var startedOutcome)) startedOutcome.Started++;
                        yield break;
                    }
                    else foreach (var _ in Work(a.E, () => CleanIds().Contains(LiveProviderItem(a.E)), 30f, () => acted = true)) yield return 0;
                    if (!CleanIds().Contains(LiveProviderItem(a.E))) { R = false; yield break; }
                    foreach (var _ in TakeFrom(a.E, LiveProviderItem(a.E))) yield return 0;
                }
                else
                {
                    if (automatic) { R = true; yield break; }
                    foreach (var _ in Work(a.E, () => HeldIdOf(a.E) != dirty, 60f, () => acted = true)) yield return 0;
                    if (!CleanIds().Contains(HeldIdOf(a.E))) { R = false; yield break; }
                    foreach (var _ in TakeFrom(a.E, HeldIdOf(a.E))) yield return 0;
                }
                if (R)
                {
                    if (acted && cleaningOutcomes.TryGetValue(cur.Index, out var washedOutcome)) washedOutcome.Washed++;
                    if (CleanIds().Contains(ItemId(MyHeld()))) RecordServiceWork("washed", MyHeld(), a.E);
                    foreach (var _ in ReturnCleanPlate()) yield return 0;
                }
            }
            finally { Reserved.Remove(a.E); Release(key); }
        }

        IEnumerable<int> DoWash(Entity source, bool alreadyHolding, bool allowRack = false, Action onPickup = null)
        {
            R = false;
            Snapshot(); BuildIndexes();
            if (!alreadyHolding)
            {
                var src = AppOf(source);
                // Storage can contain dirty plates beneath a customer's meal. Never grab that meal.
                if (src == null || !PlatePolicy.MayCollect(LiveDishSource(source), false,
                    src.HeldId != 0 && !dirtyIds.Contains(src.HeldId)) || !DishDestination(src)) yield break;
                int before = src.IsTable ? TableDishCount(src) : 0;
                if (LearnsDishWork) DishDecision("collect", new[] { src.IsTable ? "table" : "stored" });
                foreach (var _ in WaiterGo(src)) yield return 0;
                if (!R || !LiveDishSource(source)) { R = false; yield break; }
                foreach (var _ in Grab(source)) yield return 0;
                R = dirtyIds.Contains(ItemId(MyHeld()));
                if (!R) yield break;
                onPickup?.Invoke();
                DishCollected(src, before);
                if (src.IsTable)
                {
                    RecordServiceWork("collected", MyHeld(), source);
                    foreach(var step in LeaveWasherSeat()) yield return step;
                }
            }
            int dirty = ItemId(MyHeld());
            if (!dirtyIds.Contains(dirty)) { R = false; yield break; }
            if (DishNeedsClearing(dirty))
            {
                if (!CanClearPlateRemains())
                {
                    foreach (var step in ParkDish()) yield return step;
                    R = false;
                    yield break;
                }
                foreach (var _ in ClearPlateRemains()) yield return 0;
                dirty = ItemId(MyHeld());
                if (!R || !dirtyIds.Contains(dirty)) { R = false; yield break; }
            }
            Snapshot();
            if (LearnsDishWork)
            {
                foreach (var step in LearnedDishDeposit(source, dirty)) yield return step;
                yield break;
            }
            if (allowRack && !ServerWashNavigation && (!PlatesUrgent() || !Appls.Any(a => CanWashAt(a, dirty))))
            {
                var rack = FindRackFor();
                if (rack != null && DishAvailable(rack) && rack.E != source)
                {
                    string rackKey = "wash:" + rack.E.Index;
                    Claim(rackKey);
                    try { foreach (var _ in PutOn(rack.E)) yield return 0; }
                    finally { Release(rackKey); }
                    if (R) yield break;
                    rackBadUntil[rack.E] = Now + 120f;
                }
            }
            Snapshot();
            Appl sink = null; bool automatic = false;
            foreach (var a in WaiterRank(Appls.Where(a => DishAvailable(a) && (!IsServer || CanWashAt(a, dirty))).OrderBy(a => (a.Pos - MyPos).sqrMagnitude)))
            {
                if (BulkWasher(a))
                {
                    int receiving = a.Prov.ProvidedItem != 0 ? a.Prov.ProvidedItem : a.Prov.DefaultProvidedItem;
                    if (receiving != 1517992271) continue;
                    if (a.Prov.Maximum <= 0 || a.Prov.Available >= a.Prov.Maximum || (a.Prov.Available > 0 && !dirtyIds.Contains(a.Prov.ProvidedItem))) continue;
                    if (a.Id == -823922901 && !EntityManager.HasComponent<CIsInactive>(a.E)) continue;
                    if (dirty != 1517992271) continue;
                    sink = a; break;
                }
                if (!a.HasHolder || a.Held != Entity.Null || a.Def == null || a.IsTable || a.IsBin) continue;
                if (!GameData.Main.ProcessesView.GetRelevantProcess(dirty, a.Id, out var pair) || pair.IsBad) continue;
                sink = a; automatic = pair.IsAutomatic; break;
            }
            if (sink == null) { foreach (var _ in ParkDish()) yield return 0; yield break; }
            string sinkKey = "wash:" + sink.E.Index;
            Claim(sinkKey);
            try
            {
                foreach (var _ in WaiterGo(sink)) yield return 0;
                Snapshot();
                var current = AppOf(sink.E);
                if (!R || current == null || !CanWashAt(current, dirty) || ItemId(MyHeld()) != dirty)
                { R = false; yield break; }
                foreach (var _ in Grab(sink.E)) yield return 0;
                if (MyHeld() != Entity.Null) { R = false; yield break; }
                // Preserve soaking-sink batching; manual dishwashers use WasherReady.
                if (!ServerWashNavigation && BulkWasher(sink) && sink.Id != -823922901
                    && LiveProviderCount(sink.E) < sink.Prov.Maximum && !PlatesUrgent()
                    && Appls.Any(a => a.IsTable && DishAvailable(a) && LiveDishSource(a.E)))
                { R = true; yield break; }
                foreach (var _ in FinishWasher(sink, dirty, automatic)) yield return 0;
            }
            finally { Release(sinkKey); }
        }

        IEnumerable<int> DishCycle(int liveAction = -1)
        {
            R = false;
            if (MyHeld() != Entity.Null || IsFloorCleaner) yield break;
            Snapshot(); BuildIndexes();
            // Honor the learned finish/defer commitment before choosing another queue action.
            if (deferredDishTables.TryGetValue(cur.Index, out var deferredTable))
            {
                deferredDishTables.Remove(cur.Index);
                var next = AppOf(deferredTable);
                bool available = next != null && next.IsTable && DishAvailable(next)
                    && LiveDishSource(next.E) && DishDestination(next);
                Log("DISH defer-resume table=" + deferredTable.Index + " available=" + available);
                if (available)
                {
                    foreach (var step in WashFromTable(new List<Appl> { next })) yield return step;
                    yield break;
                }
                // Another worker may already have cleared it; this is not a failed decision.
            }
            // Unblock all washers before collecting more dishes; also recover clean plates on counters.
            var clean = CleanIds();
            foreach (var a in WaiterRank(Appls.Where(a =>
                ((BulkWasher(a) && a.Prov.Available > 0 && clean.Contains(a.Prov.ProvidedItem))
                    || (a.HasHolder && !a.IsTable && clean.Contains(a.HeldId) && (!a.IsProvider || a.IsSink)))
                && DishAvailable(a) && !PlatingBlocked(a.E) && !PlatingBusy(a.E)).OrderBy(a => (a.Pos - MyPos).sqrMagnitude)))
            {
                bool bulkClean = BulkWasher(a) && a.Prov.Available > 0 && clean.Contains(a.Prov.ProvidedItem);
                bool looseClean = a.HasHolder && !a.IsTable && clean.Contains(a.HeldId) && (!a.IsProvider || a.IsSink);
                if (!bulkClean && !looseClean) continue;
                // Leave a loose plate alone when no provider can accept it, avoiding endless counter shuffling.
                int id = bulkClean ? a.Prov.ProvidedItem : a.HeldId;
                if (!bulkClean && !a.IsSink && !IsRackAppl(a) && !Appls.Any(p => p.IsProvider && !BulkWasher(p) && DishAvailable(p)
                    && PlatePolicy.CanReturn(id, p.Prov.ProvidedItem != 0 ? p.Prov.ProvidedItem : p.Prov.DefaultProvidedItem,
                        p.Prov.Available, p.Prov.Maximum, p.Prov.PreventReturns))) continue;
                string key = "clean:" + a.E.Index; Claim(key);
                try
                {
                    foreach (var _ in WaiterGo(a)) yield return 0;
                    if (!R || Reserved.Contains(a.E) || PlatingBlocked(a.E) || PlatingBusy(a.E) || (bulkClean
                        ? LiveProviderItem(a.E) != id || LiveProviderCount(a.E) <= 0
                        : HeldIdOf(a.E) != id))
                    { R = false; yield break; }
                    foreach (var _ in Grab(a.E)) yield return 0;
                    R = ItemId(MyHeld()) == id;
                    if (R) foreach (var _ in ReturnCleanPlate()) yield return 0;
                }
                finally { Release(key); }
                yield break;
            }
            if (liveAction < 0 && LiveLearningActive && IsLearningDishwasher && CurrentTool() == Entity.Null)
            {
                var chosen = new bool[1];
                foreach (var step in LiveDiningClean(chosen)) yield return step;
                if (chosen[0]) yield break;
            }
            // Start full/urgent loads before another collection can divert the worker.
            var readyWasher = WaiterRank(Appls.Where(a => a.Id == -823922901
                && DishAvailable(a) && DishRouteReady(a) && WasherReady(a))).FirstOrDefault();
            if (readyWasher != null)
            {
                foreach (var step in FinishWasher(readyWasher, readyWasher.Prov.ProvidedItem, false)) yield return step;
                yield break;
            }
            var tables = WaiterRank(Appls.Where(a => a.IsTable && DishAvailable(a) && LiveDishSource(a.E) && DishDestination(a))
                .OrderBy(a => (a.Pos - MyPos).sqrMagnitude)).ToList();
            var table = liveAction == 2 ? null : tables.FirstOrDefault();
            if (liveAction < 0 && LearnsDishWork && table != null && DishWorkReady()
                && DishDecision("queue", new[] { "table", "work" }) == "work") table = null;
            if (!ServerWashNavigation && table != null && !DishNeedsClearing(table.HeldId) && cfg.UseTray && !PlatesUrgent() && Now > trayDisabledUntil && CurrentTool() == Entity.Null
                && FindTrayStand() != null && DirtyPlateCount() >= 2 && RackRoomTotal() >= 2)
            { foreach (var _ in DoTrayRound()) yield return 0; yield break; }
            if (table != null)
            {
                foreach (var step in WashFromTable(tables)) yield return step;
                yield break;
            }
            foreach (var a in WaiterRank(Appls.Where(a => (BulkWasher(a) || a.IsSink) && DishAvailable(a) && DishRouteReady(a))))
            {
                if (BulkWasher(a) && a.Prov.Available > 0 && dirtyIds.Contains(a.Prov.ProvidedItem)
                    && WasherReady(a))
                {
                    if (LearnsDishWork && DishDefer(a)) yield break;
                    foreach (var _ in FinishWasher(a, a.Prov.ProvidedItem, false)) yield return 0; yield break;
                }
                if (a.HasHolder && a.IsSink && dirtyIds.Contains(a.HeldId) && (!DishNeedsClearing(a.HeldId) || CanClearPlateRemains()))
                {
                    if (GameData.Main.ProcessesView.GetRelevantProcess(a.HeldId, a.Id, out var pair) && !pair.IsBad)
                    {
                        if (pair.IsAutomatic) continue;
                        if (LearnsDishWork && DishDefer(a)) yield break;
                        foreach (var _ in FinishWasher(a, a.HeldId, false)) yield return 0;
                    }
                    else
                    {
                        foreach (var _ in WaiterGo(a)) yield return 0;
                        if (!R || !LiveDishSource(a.E)) { R = false; yield break; }
                        foreach (var _ in Grab(a.E)) yield return 0;
                        R = dirtyIds.Contains(ItemId(MyHeld()));
                        if (R) foreach (var _ in DoWash(Entity.Null, true)) yield return 0;
                    }
                    yield break;
                }
            }
            var dirty = WaiterRank(Appls.Where(a => DishAvailable(a) && !a.IsSink && !a.IsBin
                && (liveAction != 2 || !a.IsTable) && LiveDishSource(a.E) && DishDestination(a)
                && (a.HeldId == 0 || dirtyIds.Contains(a.HeldId))
                && (dirtyIds.Contains(a.HeldId) || StoredDirty(a) || (a.IsProvider && dirtyIds.Contains(a.Prov.ProvidedItem) && a.Prov.Available > 0)))
                .OrderBy(a => IsRackAppl(a) ? 1 : 0).ThenBy(a => a.IsTable ? 0 : 1)
                .ThenBy(a => (a.Pos - MyPos).sqrMagnitude)).FirstOrDefault();
            if (dirty == null) { R = false; yield break; }
            string washKey = "wash:" + dirty.E.Index; Claim(washKey);
            try { foreach (var _ in DoWash(dirty.E, false, !IsRackAppl(dirty))) yield return 0; }
            finally { Release(washKey); }
        }
    }
}
