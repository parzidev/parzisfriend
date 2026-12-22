using System.Collections.Generic;
using System.Linq;
using Kitchen;
using KitchenData;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        readonly HashSet<int> serverWashTrips = new HashSet<int>();
        bool ServerWashNavigation => IsServer && serverWashTrips.Contains(cur.Index);
        bool ServerOwnsWashing => IsServer && !agents.Any(a => a != cur && !a.RemoveMe
            && HasInteractionPosition(a.Me) && (a.Role == BotRole.All
                || (a.Role == BotRole.Dishwasher && !a.Spec.CleanFloorsOnly)));

        bool ServerHoldingDish() => IsServer && MyHeld() != Entity.Null
            && (dirtyIds.Contains(ItemId(MyHeld())) || CleanIds().Contains(ItemId(MyHeld())));

        bool ServerDishReachable(Appl a) => nav.ServicePath(MyPos,
            ServiceCells(a.E, a.Pos), true, MovementTraffic()) != null;

        bool ServerHasWashWork()
        {
            if (!IsServer) return false;
            if (ServerHoldingDish()) return true;
            if (!ServerOwnsWashing || MyHeld() != Entity.Null) return false;
            int agent = cur.Index;
            bool already = serverWashTrips.Contains(agent);
            serverWashTrips.Add(agent);
            try
            {
                Snapshot(); BuildIndexes();
                var clean = CleanIds();
                foreach (var a in Appls)
                {
                    // Most appliances contain ingredients or no item; do not pathfind for them.
                    if (!dirtyIds.Contains(a.HeldId) && !clean.Contains(a.HeldId) && !a.HasStorage
                        && !(a.IsProvider && a.Prov.Available > 0
                            && (dirtyIds.Contains(a.Prov.ProvidedItem) || clean.Contains(a.Prov.ProvidedItem)))) continue;
                    if (!DishAvailable(a)) continue;
                    bool bulkClean = BulkWasher(a) && a.Prov.Available > 0 && clean.Contains(a.Prov.ProvidedItem);
                    bool looseClean = a.HasHolder && !a.IsTable && clean.Contains(a.HeldId) && (!a.IsProvider || a.IsSink);
                    if (bulkClean || looseClean)
                    {
                        int id = bulkClean ? a.Prov.ProvidedItem : a.HeldId;
                        if (bulkClean || a.IsSink || IsRackAppl(a) || Appls.Any(p => p.IsProvider && !BulkWasher(p)
                            && DishAvailable(p) && PlatePolicy.CanReturn(id,
                                p.Prov.ProvidedItem != 0 ? p.Prov.ProvidedItem : p.Prov.DefaultProvidedItem,
                                p.Prov.Available, p.Prov.Maximum, p.Prov.PreventReturns))) return true;
                    }
                    if (BulkWasher(a) && a.Prov.Available > 0 && dirtyIds.Contains(a.Prov.ProvidedItem)
                        && WasherReady(a)) return true;
                    if (a.IsSink && a.HasHolder && dirtyIds.Contains(a.HeldId)
                        && (!DishNeedsClearing(a.HeldId) || CanClearPlateRemains()))
                    {
                        if (GameData.Main.ProcessesView.GetRelevantProcess(a.HeldId, a.Id, out var pair) && !pair.IsBad)
                        { if (!pair.IsAutomatic) return true; }
                        else return true;
                    }
                    if (!a.IsSink && !a.IsBin && LiveDishSource(a.E) && DishDestination(a)
                        && (a.HeldId == 0 || dirtyIds.Contains(a.HeldId))) return true;
                }
                return false;
            }
            finally { if (!already) serverWashTrips.Remove(agent); }
        }

        IEnumerable<int> ServerWashTrip()
        {
            R = false;
            if (!IsServer || (!ServerHoldingDish() && !ServerOwnsWashing)) yield break;
            int agent = cur.Index;
            serverWashTrips.Add(agent);
            bool worked = false;
            try
            {
                Status = "Washing plates";
                // Ownership can change while walking. Complete only the already selected action.
                if (ServerHoldingDish())
                {
                    if (CleanIds().Contains(ItemId(MyHeld())))
                        foreach (var step in ReturnCleanPlate()) yield return step;
                    else
                        foreach (var step in DoWash(Entity.Null, true)) yield return step;
                }
                else if (dutyTurns.TryGetValue(agent, out var turn) && turn.Action == DutyPolicy.Clear)
                    foreach (var step in ClearForService(turn)) yield return step;
                else
                    foreach (var step in DishCycle()) yield return step;
                worked = R;
                // A transient failed interaction can leave a plate in hand; the next trip recovers it.
                // Stop granting kitchen entry before returning to normal service.
            }
            finally { serverWashTrips.Remove(agent); }
            float until = Now + 10f;
            while (!nav.IsDining(MyPos) && Now < until)
            {
                foreach (var step in ClearServerKitchen()) yield return step;
                yield return 0;
            }
            R = worked;
        }
    }
}
