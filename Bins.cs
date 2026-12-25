using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        bool BinHasRoom(Appl a)
        {
            if (!EntityManager.HasComponent<CApplianceBin>(a.E)) return false;
            var b = EntityManager.GetComponentData<CApplianceBin>(a.E);
            return b.Capacity <= 0 || b.CurrentAmount < b.Capacity;
        }

        bool BinIsFull(Appl a)
        {
            if (!EntityManager.HasComponent<CApplianceBin>(a.E)) return false;
            var b = EntityManager.GetComponentData<CApplianceBin>(a.E);
            return b.Capacity > 0 && b.CurrentAmount >= b.Capacity && WastePolicy.Bag(b.EmptyBinItem);
        }

        bool HandlesBins => cfg.EmptyBins && cur != null && !IsFloorCleaner
            && (cur.Role == BotRole.All || cur.Role == BotRole.Dishwasher);

        Appl WasteBin(bool outside, bool full = false)
        {
            if (outside && !HandlesBins) return null;
            return Appls.Where(a => a.IsBin && a.IsExternalBin == outside
                && !ClaimedByOther("bin:" + a.E.Index) && (full ? BinIsFull(a) : BinHasRoom(a)))
                .OrderBy(a => (a.Pos - MyPos).sqrMagnitude)
                .FirstOrDefault(a => GoPath(new HashSet<Vector2Int>(nav.StandingCells(a.Pos, filtered: false))) != null);
        }

        const int TableRubbish = -1863985141, DisposableRubbish = -1931641307;
        bool CanEmptyVessel() => WasteBin(false) != null;
        bool CanClearPlateRemains() => WasteBin(false) != null;

        // A dirty plate with scraps stays in the hand. Only its contents go in the bin.
        IEnumerable<int> ClearPlateRemains()
        {
            R = false;
            if (!WastePolicy.Remains(ItemId(MyHeld()))) yield break;
            foreach (var step in DiscardHeld()) yield return step;
            if (!R && WastePolicy.Remains(ItemId(MyHeld())))
            {
                foreach (var step in ParkDish()) yield return step;
                R = false;
            }
        }

        // vessel: what must stay in the hand once its leftovers are gone.
        IEnumerable<int> DiscardHeld(int vessel = 0)
        {
            R = false;
            int id = ItemId(MyHeld());
            bool outside = WastePolicy.Bag(id);
            Snapshot();
            var bin = WasteBin(outside);
            if (bin == null || (vessel == 0 ? !WastePolicy.CanDiscard(id, outside, BinHasRoom(bin)) : !BinHasRoom(bin))) yield break;
            string key = "bin:" + bin.E.Index;
            Claim(key);
            try
            {
                foreach (var step in Go(bin.E)) yield return step;
                if (!R || ItemId(MyHeld()) != id || !BinHasRoom(bin)) { R = false; yield break; }
                foreach (var step in Grab(bin.E)) yield return step;
                R = vessel != 0 ? ItemId(MyHeld()) == vessel : WastePolicy.Remains(id) ? ItemId(MyHeld()) == 1517992271 : MyHeld() == Entity.Null;
            }
            finally { Release(key); }
        }

        IEnumerable<int> DropJunk()
        {
            foreach (var step in DiscardHeld()) yield return step;
            // Leave the bag or scrap for a later trip if the bin is inaccessible.
            if (MyHeld() != Entity.Null) foreach (var step in ParkDish()) yield return step;
        }

        IEnumerable<int> WasteCycle()
        {
            R = false;
            if (!HandlesBins || MyHeld() != Entity.Null) yield break;
            Snapshot();
            var full = WasteBin(false, true);
            if (full != null && WasteBin(true) != null)
            {
                string key = "bin:" + full.E.Index;
                Claim(key);
                try
                {
                    Status = "Emptying the bin";
                    foreach (var step in Go(full.E)) yield return step;
                    if (!R || MyHeld() != Entity.Null || !BinIsFull(full)) { R = false; yield break; }
                    foreach (var step in Grab(full.E)) yield return step;
                    if (!WastePolicy.Bag(ItemId(MyHeld()))) { R = false; yield break; }
                    foreach (var step in DropJunk()) yield return step;
                }
                finally { Release(key); }
                yield break;
            }

            var source = Appls.Where(a => a.HasHolder && !a.IsBin && !a.IsProvider && !Reserved.Contains(a.E)
                && (WastePolicy.Bag(a.HeldId) || WastePolicy.Scrap(a.HeldId) || (a.IsTable && a.HeldId == TableRubbish))
                && !CleanerOwnsTableWaste(a) && !ClaimedByOther("waste:" + a.E.Index) && Reachable(a))
                .OrderByDescending(a => a.IsTable).ThenBy(a => (a.Pos - MyPos).sqrMagnitude)
                .FirstOrDefault(a => WasteBin(WastePolicy.Bag(a.HeldId)) != null);
            if (source == null) yield break;
            foreach (var step in TakeWasteSource(source)) yield return step;
        }

        IEnumerable<int> TakeWasteSource(Appl source)
        {
            var original = source.Held;
            int originalId = source.HeldId;
            string wasteKey = "waste:" + source.E.Index;
            Claim(wasteKey);
            try
            {
                foreach (var step in Go(source.E)) yield return step;
                if (!R || MyHeld() != Entity.Null || CurrentTool() != Entity.Null || HeldBy(source.E) != original || HeldIdOf(source.E) != originalId || Reserved.Contains(source.E))
                { R = false; yield break; }
                // Table rubbish is fixed in place. Only the split portion can be carried.
                if (originalId == TableRubbish && !SplitReady(original))
                {
                    foreach (var step in Work(source.E, () => HeldBy(source.E) != original || SplitReady(original), 3f)) yield return step;
                    if (HeldBy(source.E) != original || HeldIdOf(source.E) != TableRubbish || MyHeld() != Entity.Null)
                    { R = false; yield break; }
                    foreach (var step in Go(source.E)) yield return step;
                    if (!R || HeldBy(source.E) != original) { R = false; yield break; }
                }
                foreach (var step in Grab(source.E)) yield return step;
                if (ItemId(MyHeld()) != (originalId == TableRubbish ? DisposableRubbish : originalId)) { R = false; yield break; }
                if (IsFloorCleaner)
                {
                    foreach (var step in CleanerDiscardWaste()) yield return step;
                }
                else foreach (var step in DropJunk()) yield return step;
            }
            finally { Release(wasteKey); }
        }
    }
}
