using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        int ServerReturnDetour(Appl source, Appl destination)
        {
            var direct = ServerPath(destination, false);
            var pickup = ServerPath(source, false);
            if (direct == null || pickup == null || pickup.Count > 4) return int.MaxValue;
            var start = pickup.Count == 0 ? MyPos : pickup.Last();
            var onward = nav.ServicePath(start,
                new HashSet<Vector2Int>(nav.StandingCells(destination.Pos)), false);
            return onward == null ? int.MaxValue : pickup.Count + onward.Count - direct.Count;
        }

        bool LiveReturnRack(Entity target)
        {
            Snapshot();
            var rack = Appls.FirstOrDefault(a => a.E == target);
            return rack != null && IsRackAppl(rack) && RackHasRoom(rack);
        }

        bool ServerReturnBusy()
        {
            if (PendingOrders().Count > 0 || ServerOpenGroups().Count > 0) return true;
            using (var q = EntityManager.CreateEntityQuery(typeof(CAssignedTable), typeof(CGroupReadyToOrder)))
            using (var groups = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                return groups.Any();
        }

        // Called only after service and order prompting found no work.
        IEnumerable<int> ServerReturnRoute()
        {
            R = false;
            if (!IsServer || MyHeld() != Entity.Null || ServerReturnBusy()) yield break;
            Snapshot();
            var parking = ServerParking(Entity.Null);
            if (parking != null)
            {
                var traySource = Appls.Where(a => a.IsTable && !Reserved.Contains(a.E)
                    && ServerTray(HeldBy(a.E)) && !ServerTableNeedsTray(a, HeldBy(a.E)))
                    .Select(a => new { Source = a, Detour = ServerReturnDetour(a, parking) })
                    .Where(a => a.Detour <= 2).OrderBy(a => a.Detour).FirstOrDefault();
                if (traySource != null)
                {
                    Log("SERVER return-route tray source=" + traySource.Source.E.Index);
                    foreach (var step in ServerClearTray(traySource.Source)) yield return step;
                    yield break;
                }
            }
            // Dedicated wash staff own their table pickups. The solo waiter
            // handles plates on its wash trip rather than staging them twice.
            if (IsServer && (!ServerOwnsWashing || ServerHasWashWork())) yield break;
            var rack = Appls.Where(a => !a.IsTable && !ServerBuffet(a) && !Reserved.Contains(a.E)
                    && IsRackAppl(a) && RackHasRoom(a) && !ClaimedByOther("wash:" + a.E.Index)
                    && !ClaimedByOther("clean:" + a.E.Index) && ServerPath(a, false) != null)
                .OrderBy(a => ServerPath(a, false).Count).FirstOrDefault();
            if (rack == null) yield break;
            var source = Appls.Where(a => a.IsTable && a.HasHolder && !Reserved.Contains(a.E)
                    && dirtyIds.Contains(HeldIdOf(a.E)) && !DishNeedsClearing(HeldIdOf(a.E))
                    && !ClaimedByOther("clean:" + a.E.Index))
                .Select(a => new { Source = a, Detour = ServerReturnDetour(a, rack) })
                .Where(a => a.Detour <= 2).OrderBy(a => a.Detour).Select(a => a.Source).FirstOrDefault();
            if (source == null) yield break;
            Status = "Returning dirty plate";
            var plate = HeldBy(source.E);
            Claim("clean:" + source.E.Index);
            Claim("wash:" + rack.E.Index);
            Reserved.Add(source.E); Reserved.Add(rack.E);
            try
            {
                foreach (var step in Go(source.E)) yield return step;
                if (!R || ServerReturnBusy() || MyHeld() != Entity.Null || HeldBy(source.E) != plate
                    || !LiveReturnRack(rack.E)) { R = false; yield break; }
                foreach (var step in Grab(source.E)) yield return step;
                if (MyHeld() != plate) { R = false; yield break; }
                RecordServiceWork("collected", plate, source.E);
                foreach (var step in Go(rack.E)) yield return step;
                if (R && MyHeld() == plate && LiveReturnRack(rack.E))
                    foreach (var step in Grab(rack.E)) yield return step;
                R = MyHeld() == Entity.Null;
                if (R)
                {
                    RecordServiceWork("unloaded", plate, rack.E);
                    Log("SERVER return-route dish source=" + source.E.Index + " rack=" + rack.E.Index);
                }
                else if (MyHeld() == plate)
                {
                    // A player can occupy the rack despite bot reservations.
                    // Restore the plate to the source instead of blocking the pass.
                    foreach (var step in Go(source.E)) yield return step;
                    if (R && HeldBy(source.E) == Entity.Null && MyHeld() == plate)
                        foreach (var step in Grab(source.E)) yield return step;
                    R = false;
                }
            }
            finally
            {
                Reserved.Remove(source.E); Reserved.Remove(rack.E);
                Release("clean:" + source.E.Index); Release("wash:" + rack.E.Index);
            }
        }
    }
}
