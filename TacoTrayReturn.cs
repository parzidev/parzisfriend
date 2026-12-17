using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        // Per source cooldown also lets other loose trays make progress after a failed trip.
        readonly Dictionary<Entity, float> tacoReturnRetry = new Dictionary<Entity, float>();

        bool CanReturnTacoTrays => cur == null || cur.Role == BotRole.Cook || cur.Role == BotRole.Server || cur.Role == BotRole.All;

        bool CanReachTacoReturn(Appl a) => cur != null && cur.Role == BotRole.Server
            ? ServerPath(a, false) != null : Reachable(a);

        bool IsEmptyTacoTray(Entity item) => ItemId(item) == TacoPrep.EmptyTray
            && !TacoComponents(item).Any(x => x != 0 && x != TacoPrep.EmptyTray);

        bool TacoReturnSource(Appl a) => a != null && EntityManager.Exists(a.E)
            && (!a.IsTable || cur == null || cur.Role != BotRole.Cook)
            && (IsStash(a) || EntityManager.HasComponent<CProvidesBuffet>(a.E) || a.IsTable)
            && IsEmptyTacoTray(HeldBy(a.E));

        bool TacoRackHasRoom(Appl a)
        {
            if (a == null || !EntityManager.Exists(a.E) || !EntityManager.HasComponent<CItemProvider>(a.E)) return false;
            var p = EntityManager.GetComponentData<CItemProvider>(a.E);
            int item = p.Available <= 0 || p.ProvidedItem == 0 ? p.DefaultProvidedItem : p.ProvidedItem;
            return item == TacoPrep.EmptyTray && !p.PreventReturns && p.Maximum > 0
                && p.Available < p.Maximum && HeldBy(a.E) == Entity.Null;
        }

        IEnumerable<int> PlaceEmptyTacoTrayOnRack(Appl rack)
        {
            R = false;
            if (!IsEmptyTacoTray(MyHeld()) || !TacoRackHasRoom(rack)) yield break;
            foreach (var step in Go(rack.E)) yield return step;
            if (!R || !IsEmptyTacoTray(MyHeld()) || !TacoRackHasRoom(rack)) { R = false; yield break; }
            var tray = MyHeld();
            foreach (var step in Grab(rack.E)) yield return step;
            R = MyHeld() == Entity.Null;
            if (R)
            {
                RecordServiceWork("returned", tray, rack.E);
                Log("TACO returned empty tray to rack");
            }
        }

        IEnumerable<int> ReturnHeldTacoTray()
        {
            R = false;
            if (!CanReturnTacoTrays || !IsEmptyTacoTray(MyHeld())) yield break;
            Snapshot();
            var rack = Appls.Where(a => TacoRackHasRoom(a) && !Reserved.Contains(a.E) && CanReachTacoReturn(a)
                && (!tacoReturnRetry.TryGetValue(a.E, out var until) || Now >= until))
                .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
            if (rack == null) yield break;
            bool returned = false;
            Reserved.Add(rack.E);
            try
            {
                foreach (var step in PlaceEmptyTacoTrayOnRack(rack)) yield return step;
                returned = R;
            }
            finally
            {
                if (!returned) tacoReturnRetry[rack.E] = Now + 5f;
                Reserved.Remove(rack.E);
                R = returned;
            }
        }

        IEnumerable<int> ReturnLooseTacoTray()
        {
            R = false;
            if (!CanReturnTacoTrays || MyHeld() != Entity.Null) yield break;
            Snapshot();
            var source = Appls.Where(a => (IsStash(a) || a.IsTable) && TacoReturnSource(a)
                && !Reserved.Contains(a.E) && CanReachTacoReturn(a)
                && (!tacoReturnRetry.TryGetValue(a.E, out var until) || Now >= until))
                .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
            if (source != null)
                foreach (var step in ReturnEmptyTacoTray(source)) yield return step;
        }

        IEnumerable<int> ReturnEmptyTacoTray(Appl source)
        {
            R = false;
            if (!CanReturnTacoTrays || MyHeld() != Entity.Null || !TacoReturnSource(source)
                || Reserved.Contains(source.E) || !CanReachTacoReturn(source)
                || (tacoReturnRetry.TryGetValue(source.E, out var until) && Now < until)) yield break;
            var rack = Appls.Where(a => TacoRackHasRoom(a) && !Reserved.Contains(a.E) && CanReachTacoReturn(a))
                .OrderBy(a => (a.Pos - source.Pos).sqrMagnitude).FirstOrDefault();
            if (rack == null) yield break;
            bool returned = false;
            bool sourceReserved = true;
            Reserved.Add(source.E);
            Reserved.Add(rack.E);
            try
            {
                // Recheck live components after walking; snapshots can predate player/customer actions.
                foreach (var step in Go(source.E)) yield return step;
                if (!R || !TacoReturnSource(source) || !TacoRackHasRoom(rack)) { R = false; yield break; }
                foreach (var step in Grab(source.E)) yield return step;
                R = IsEmptyTacoTray(MyHeld());
                if (R)
                {
                    if (source.IsTable) RecordServiceWork("cleared", MyHeld(), source.E);
                    // The pass is usable as soon as the empty is in our hands.
                    Reserved.Remove(source.E);
                    sourceReserved = false;
                    foreach (var step in PlaceEmptyTacoTrayOnRack(rack)) yield return step;
                    returned = R;
                }
                if (!returned && MyHeld() != Entity.Null)
                {
                    // Never use DropHeld: its fallback may discard the reusable tray in a bin.
                    if (EntityManager.Exists(source.E) && HeldBy(source.E) == Entity.Null
                        && !Reserved.Contains(source.E) && !IsServiceCounter(source) && !ServerBuffet(source))
                    {
                        Reserved.Add(source.E);
                        sourceReserved = true;
                        foreach (var step in Go(source.E)) yield return step;
                        if (R && HeldBy(source.E) == Entity.Null)
                            foreach (var step in Grab(source.E)) yield return step;
                    }
                    if (MyHeld() != Entity.Null)
                    {
                        Snapshot();
                        var park = cur != null && cur.Role == BotRole.Server
                            ? (ServerParking(source.E)?.E ?? Entity.Null)
                            : (Appls.Where(a => IsStash(a) && !IsServiceCounter(a) && !ServerBuffet(a)
                                && !Reserved.Contains(a.E) && HeldBy(a.E) == Entity.Null && Reachable(a))
                                .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault()?.E ?? Entity.Null);
                        if (park != Entity.Null)
                        {
                            Reserved.Add(park);
                            try
                            {
                                foreach (var step in Go(park)) yield return step;
                                if (R && HeldBy(park) == Entity.Null)
                                    foreach (var step in Grab(park)) yield return step;
                            }
                            finally { Reserved.Remove(park); }
                        }
                    }
                }
                R = returned;
            }
            finally
            {
                if (!returned) tacoReturnRetry[source.E] = Now + 5f;
                if (sourceReserved) Reserved.Remove(source.E);
                Reserved.Remove(rack.E);
                R = returned;
            }
        }
    }
}
