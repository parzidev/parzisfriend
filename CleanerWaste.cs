using System.Collections.Generic;
using System.Linq;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        readonly HashSet<int> cleanerWasteTrips = new HashSet<int>();
        readonly Dictionary<int, Entity> cleanerMopSpots = new Dictionary<int, Entity>();
        bool CleanerWasteNavigation => IsFloorCleaner && cleanerWasteTrips.Contains(cur.Index);
        const int FoodRemains = -1527669626;
        readonly Dictionary<int, Entity> cleanerDishSpots = new Dictionary<int, Entity>();
        bool IsTableWaste(Appl a) => a.IsTable && (a.HeldId == TableRubbish || a.HeldId == DisposableRubbish || a.HeldId == FoodRemains);
        Appl CleanerDishLanding() => Appls.Where(a => a.HasHolder && a.Held == Entity.Null
                && !a.IsTable && !a.IsBin && !a.IsProvider && (a.IsSink || IsStash(a))
                && !ServerBuffet(a) && !IsReturnCounter(a) && !IsServiceCounter(a) && !Reserved.Contains(a.E)
                && !ClaimedByOther("wash:" + a.E.Index) && !ClaimedByOther("clean:" + a.E.Index))
            .OrderByDescending(a => a.IsSink).ThenBy(a => (a.Pos - MyPos).sqrMagnitude)
            .FirstOrDefault(a => nav.ServicePath(MyPos, new HashSet<Vector2Int>(nav.StandingCells(a.Pos)), true, MovementTraffic()) != null);

        bool CleanerOwnsTableWaste(Appl source) => IsTableWaste(source) && cfg.EmptyBins && CleanerWasteBin() != null && (source.HeldId != FoodRemains || CleanerDishLanding() != null) && agents.Any(a => !a.RemoveMe
            && a.Role == BotRole.Dishwasher && a.Spec.CleanFloorsOnly && HasInteractionPosition(a.Me)
            && nav.ServicePath(PosOf(a.Me), new HashSet<Vector2Int>(nav.StandingCells(source.Pos)), false) != null);

        Appl CleanerWasteBin() => Appls.Where(a => a.IsBin && !a.IsExternalBin && BinHasRoom(a)
                && !ClaimedByOther("bin:" + a.E.Index))
            .OrderBy(a => (a.Pos - MyPos).sqrMagnitude)
            .FirstOrDefault(a => nav.ServicePath(MyPos,
                new HashSet<Vector2Int>(nav.StandingCells(a.Pos, filtered: false)), true, MovementTraffic()) != null);

        IEnumerable<int> CleanerWasteCycle()
        {
            R = false;
            if (!cfg.EmptyBins || MyHeld() != Entity.Null || CleanerWasteBin() == null) yield break;
            var source = Appls.Where(a => IsTableWaste(a) && !Reserved.Contains(a.E)
                    && !ClaimedByOther("waste:" + a.E.Index) && !ClaimedByOther("wash:" + a.E.Index) && !ClaimedByOther("clean:" + a.E.Index)
                    && (a.HeldId != FoodRemains || CleanerDishLanding() != null)
                    && nav.ServicePath(MyPos, new HashSet<Vector2Int>(nav.StandingCells(a.Pos)), false, MovementTraffic()) != null)
                .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
            if (source == null) yield break;
            // Reserve before walking away to park equipment; another worker must not take the same rubbish.
            string key = "waste:" + source.E.Index;
            Claim(key);
            Claim("clean:" + source.E.Index);
            var landing = source.HeldId == FoodRemains ? CleanerDishLanding() : null;
            if (landing != null) { Reserved.Add(landing.E); Claim("wash:" + landing.E.Index); cleanerDishSpots[cur.Index] = landing.E; }
            try
            {
                if (HoldsMop()) foreach (var step in ReleaseMop()) yield return step;
                if (CurrentTool() != Entity.Null) { R = false; yield break; }
                Status = "Clearing table rubbish";
                foreach (var step in TakeWasteSource(source)) yield return step;
                // If the bin or landing changed while walking, return the plate to its original table.
                if ((ItemId(MyHeld()) == FoodRemains || ItemId(MyHeld()) == 1517992271) && HeldBy(source.E) == Entity.Null)
                    foreach (var step in PutOn(source.E)) yield return step;
            }
            finally
            {
                Release(key);
                Release("clean:" + source.E.Index);
                if (landing != null) { Reserved.Remove(landing.E); Release("wash:" + landing.E.Index); cleanerDishSpots.Remove(cur.Index); }
            }
        }

        IEnumerable<int> CleanerDiscardWaste()
        {
            R = false;
            if (ItemId(MyHeld()) != DisposableRubbish && ItemId(MyHeld()) != FoodRemains) yield break;
            int agent = cur.Index;
            cleanerWasteTrips.Add(agent);
            try
            {
                foreach (var step in DiscardHeld()) yield return step;
                if (ItemId(MyHeld()) == 1517992271 && cleanerDishSpots.TryGetValue(agent, out var landing)
                    && HeldBy(landing) == Entity.Null)
                    foreach (var step in PutOn(landing)) yield return step;
            }
            finally { cleanerWasteTrips.Remove(agent); }
            bool discarded = MyHeld() == Entity.Null;
            // Kitchen access ends with the bin interaction, even if the bin became unavailable.
            foreach (var step in ClearServerKitchen()) yield return step;
            if (discarded && nav.IsDining(MyPos))
                foreach (var step in RecoverCleanerMop()) yield return step;
            R = discarded;
        }

        bool CleanerMopAvailable(Appl appliance)
        {
            int held = HeldIdOf(appliance.E);
            return held != 0 ? MopIds().Contains(held) : appliance.IsProvider
                && MopIds().Contains(appliance.Prov.ProvidedItem != 0 ? appliance.Prov.ProvidedItem : appliance.Prov.DefaultProvidedItem);
        }

        IEnumerable<int> RecoverCleanerMop()
        {
            if (MyHeld() != Entity.Null || CurrentTool() != Entity.Null
                || !cleanerMopSpots.TryGetValue(cur.Index, out var spot)) yield break;
            if (!HasInteractionPosition(spot)) { cleanerMopSpots.Remove(cur.Index); yield break; }
            var appliance = Appls.FirstOrDefault(a => a.E == spot);
            if (appliance == null || !MopReachable(appliance)) yield break;
            // The old counter can have been reused; never grab its food or tray.
            if (!CleanerMopAvailable(appliance))
            { cleanerMopSpots.Remove(cur.Index); yield break; }
            foreach (var step in Go(spot)) yield return step;
            if (R && MyHeld() == Entity.Null && CurrentTool() == Entity.Null && CleanerMopAvailable(appliance))
                foreach (var step in GrabUntilChanged(spot, HoldsMopFn)) yield return step;
            if (HoldsMop()) cleanerMopSpots.Remove(cur.Index);
        }
    }
}
