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
            int dirty = source.HeldId != 0 ? source.HeldId : source.Prov.ProvidedItem;
            if (dirty == 0 && StoredDirty(source)) dirty = 1517992271;
            if (DishNeedsClearing(dirty))
            {
                if (!CanClearPlateRemains()) return false;
                dirty = 1517992271;
            }
            if (Appls.Any(a => a.E != source.E && CanWashAt(a, dirty))) return true;
            var rack = FindRackFor();
            if (!ServerWashNavigation && !IsRackAppl(source) && rack != null && rack.E != source.E) return true;
            return !ServerWashNavigation && source.IsTable && FreeStash(MyPos) != Entity.Null;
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
            foreach (var a in Appls.Where(a => a.IsProvider && !BulkWasher(a) && !a.IsDirtyStack
                && DishAvailable(a) && PlatePolicy.CanReturn(id, a.Prov.ProvidedItem != 0 ? a.Prov.ProvidedItem : a.Prov.DefaultProvidedItem,
                    a.Prov.Available, a.Prov.Maximum, a.Prov.PreventReturns)).OrderBy(a => (a.Pos - MyPos).sqrMagnitude))
            {
                var plate = MyHeld();
                string key = "clean:" + a.E.Index;
                Claim(key);
                try { foreach (var _ in PutOn(a.E)) yield return 0; }
                finally { Release(key); }
                if (R) { RecordServiceWork("restocked", plate, a.E); yield break; }
                if (ItemId(MyHeld()) != id) { R = false; yield break; }
            }
            foreach (var _ in ParkDish()) yield return 0;
        }

        IEnumerable<int> FinishWasher(Appl a, int dirty, bool automatic)
        {
            string key = "wash:" + a.E.Index;
            if (ClaimedByOther(key)) { R = false; yield break; }
            Claim(key);
            try
            {
                Reserved.Add(a.E);
                if (BulkWasher(a))
                {
                    if (a.Id == -823922901)
                    {
                        if (EntityManager.HasComponent<CIsInactive>(a.E))
                            foreach (var _ in Work(a.E, () => !EntityManager.HasComponent<CIsInactive>(a.E), 2f)) yield return 0;
                        R = !EntityManager.HasComponent<CIsInactive>(a.E);
                        yield break;
                    }
                    else foreach (var _ in Work(a.E, () => CleanIds().Contains(LiveProviderItem(a.E)), 30f)) yield return 0;
                    if (!CleanIds().Contains(LiveProviderItem(a.E))) { R = false; yield break; }
                    foreach (var _ in TakeFrom(a.E, LiveProviderItem(a.E))) yield return 0;
                }
                else
                {
                    if (automatic) { R = true; yield break; }
                    foreach (var _ in Work(a.E, () => HeldIdOf(a.E) != dirty, 60f)) yield return 0;
                    if (!CleanIds().Contains(HeldIdOf(a.E))) { R = false; yield break; }
                    foreach (var _ in TakeFrom(a.E, HeldIdOf(a.E))) yield return 0;
                }
                if (R)
                {
                    if (CleanIds().Contains(ItemId(MyHeld()))) RecordServiceWork("washed", MyHeld(), a.E);
                    foreach (var _ in ReturnCleanPlate()) yield return 0;
                }
            }
            finally { Reserved.Remove(a.E); Release(key); }
        }

        IEnumerable<int> DoWash(Entity source, bool alreadyHolding, bool allowRack = false)
        {
            R = false;
            Snapshot(); BuildIndexes();
            if (!alreadyHolding)
            {
                var src = AppOf(source);
                // Storage can contain dirty plates beneath a customer's meal. Never grab that meal.
                if (src == null || !PlatePolicy.MayCollect(LiveDishSource(source), false,
                    src.HeldId != 0 && !dirtyIds.Contains(src.HeldId)) || !DishDestination(src)) yield break;
                foreach (var _ in Go(source)) yield return 0;
                if (!R || !LiveDishSource(source)) { R = false; yield break; }
                foreach (var _ in Grab(source)) yield return 0;
                R = dirtyIds.Contains(ItemId(MyHeld()));
                if (!R) yield break;
                if (src.IsTable) RecordServiceWork("collected", MyHeld(), source);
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
            foreach (var a in Appls.Where(DishAvailable).OrderBy(a => (a.Pos - MyPos).sqrMagnitude))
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
                foreach (var _ in Go(sink.E)) yield return 0;
                Snapshot();
                var current = AppOf(sink.E);
                if (!R || current == null || !CanWashAt(current, dirty) || ItemId(MyHeld()) != dirty)
                { R = false; yield break; }
                foreach (var _ in Grab(sink.E)) yield return 0;
                if (MyHeld() != Entity.Null) { R = false; yield break; }
                // Load a batch when dishes are plentiful, but never wait for a batch while low.
                if (!ServerWashNavigation && BulkWasher(sink) && LiveProviderCount(sink.E) < sink.Prov.Maximum && !PlatesUrgent()
                    && Appls.Any(a => a.IsTable && DishAvailable(a) && LiveDishSource(a.E)))
                { R = true; yield break; }
                foreach (var _ in FinishWasher(sink, dirty, automatic)) yield return 0;
            }
            finally { Release(sinkKey); }
        }

        IEnumerable<int> DishCycle()
        {
            R = false;
            if (MyHeld() != Entity.Null || IsFloorCleaner) yield break;
            Snapshot(); BuildIndexes();
            // Unblock all washers before collecting more dishes; also recover clean plates on counters.
            var clean = CleanIds();
            foreach (var a in Appls.Where(DishAvailable).OrderBy(a => (a.Pos - MyPos).sqrMagnitude))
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
                    foreach (var _ in Go(a.E)) yield return 0;
                    if (!R || Reserved.Contains(a.E) || (bulkClean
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
            var tables = Appls.Where(a => a.IsTable && DishAvailable(a) && LiveDishSource(a.E) && DishDestination(a))
                .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).ToList();
            var table = tables.FirstOrDefault();
            if (!ServerWashNavigation && table != null && !DishNeedsClearing(table.HeldId) && cfg.UseTray && !PlatesUrgent() && Now > trayDisabledUntil && CurrentTool() == Entity.Null
                && FindTrayStand() != null && DirtyPlateCount() >= 2 && RackRoomTotal() >= 2)
            { foreach (var _ in DoTrayRound()) yield return 0; yield break; }
            if (table != null)
            {
                foreach (var step in WashFromTable(tables)) yield return step;
                yield break;
            }
            foreach (var a in Appls.Where(DishAvailable))
            {
                if (BulkWasher(a) && a.Prov.Available > 0 && dirtyIds.Contains(a.Prov.ProvidedItem)
                    && (a.Id != -823922901 || EntityManager.HasComponent<CIsInactive>(a.E)))
                { foreach (var _ in FinishWasher(a, a.Prov.ProvidedItem, false)) yield return 0; yield break; }
                if (a.HasHolder && a.IsSink && dirtyIds.Contains(a.HeldId) && (!DishNeedsClearing(a.HeldId) || CanClearPlateRemains()))
                {
                    if (GameData.Main.ProcessesView.GetRelevantProcess(a.HeldId, a.Id, out var pair) && !pair.IsBad)
                    {
                        if (pair.IsAutomatic) continue;
                        foreach (var _ in FinishWasher(a, a.HeldId, false)) yield return 0;
                    }
                    else
                    {
                        foreach (var _ in Go(a.E)) yield return 0;
                        if (!R || !LiveDishSource(a.E)) { R = false; yield break; }
                        foreach (var _ in Grab(a.E)) yield return 0;
                        R = dirtyIds.Contains(ItemId(MyHeld()));
                        if (R) foreach (var _ in DoWash(Entity.Null, true)) yield return 0;
                    }
                    yield break;
                }
            }
            var dirty = Appls.Where(a => DishAvailable(a) && !a.IsSink && !a.IsBin
                && LiveDishSource(a.E) && DishDestination(a)
                && (a.HeldId == 0 || dirtyIds.Contains(a.HeldId))
                && (dirtyIds.Contains(a.HeldId) || StoredDirty(a) || (a.IsProvider && dirtyIds.Contains(a.Prov.ProvidedItem) && a.Prov.Available > 0)))
                .OrderBy(a => IsRackAppl(a) ? 1 : 0).ThenBy(a => a.IsTable ? 0 : 1)
                .ThenBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
            if (dirty == null) { R = false; yield break; }
            string washKey = "wash:" + dirty.E.Index; Claim(washKey);
            try { foreach (var _ in DoWash(dirty.E, false, !IsRackAppl(dirty))) yield return 0; }
            finally { Release(washKey); }
        }
    }
}
