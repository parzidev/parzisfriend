using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        float tacoConsolidateAfter;
        readonly Dictionary<Entity, (Entity tray, Entity group, float since)> humanTacoTrips
            = new Dictionary<Entity, (Entity, Entity, float)>();

        // A stationary player cannot reserve a table indefinitely. A new held
        // tray starts a new trip, while the same tray gets three seconds.
        bool HumanDeliveringTacos(Entity group, bool cheese)
        {
            bool delivering = false;
            using (var query = EntityManager.CreateEntityQuery(typeof(CPlayer), typeof(CPosition)))
            using (var players = query.ToEntityArray(Unity.Collections.Allocator.TempJob))
            {
                var live = new HashSet<Entity>(players);
                foreach (var stale in humanTacoTrips.Keys.Where(e => !live.Contains(e)).ToList())
                    humanTacoTrips.Remove(stale);
                foreach (var player in players)
                {
                    if (agents.Any(a => !a.RemoveMe && a.Me == player)) continue;
                    var tray = HeldBy(player);
                    if (!ServerReadyTray(tray, false) && !ServerReadyTray(tray, true))
                    { humanTacoTrips.Remove(player); continue; }
                    if (!humanTacoTrips.TryGetValue(player, out var trip) || trip.tray != tray)
                    {
                        trip = (tray, Entity.Null, Now);
                        humanTacoTrips[player] = trip;
                    }
                    if (!ServerReadyTray(tray, cheese)) continue;
                    var position = PosOf(player);
                    var table = Appls.Where(a => TacoTableFor(a, group) && HeldBy(a.E) == Entity.Null)
                        .OrderBy(a => (a.Pos - position).sqrMagnitude).FirstOrDefault();
                    if (table == null || (table.Pos - position).sqrMagnitude > 6.25f) continue;
                    if (trip.group == Entity.Null)
                    {
                        trip = (tray, group, Now);
                        humanTacoTrips[player] = trip;
                    }
                    if (trip.group == group && Now - trip.since < 3f) delivering = true;
                }
            }
            return delivering;
        }

        bool TacoConsolidationCounter(Appl a) => a != null && IsStash(a) && !a.IsTable
            && !ServerBuffet(a) && !Reserved.Contains(a.E)
            && EntityManager.Exists(a.E) && Reachable(a)
            && (cur == null || cur.Role != BotRole.Server || ServerPath(a, false) != null);

        IEnumerable<int> ConsolidateTacoTrays()
        {
            R = false;
            if (Now < tacoConsolidateAfter || MyHeld() != Entity.Null
                || (cur != null && cur.Role == BotRole.Dishwasher)) yield break;
            tacoConsolidateAfter = Now + 2f;
            Snapshot();
            if (ServerOpenGroups().Count > 0 || PendingTacoPreparationGroup() != Entity.Null
                || ServerCounterRequested() || WaiterReturningEmpty()) yield break;
            var partials = Appls.Where(TacoConsolidationCounter)
                .Where(a => (ServerReadyTray(HeldBy(a.E), false) || ServerReadyTray(HeldBy(a.E), true))
                    && TacoPortions(HeldBy(a.E)) < TacoPrep.PortionsPerTray).ToList();
            foreach (var source in partials.OrderBy(a => (a.Pos - MyPos).sqrMagnitude))
            {
                var tray = HeldBy(source.E);
                bool cheese = ServerReadyTray(tray, true);
                int count = TacoPortions(tray);
                var target = partials.Where(a => a.E != source.E && !IsReturnCounter(a) && ServerReadyTray(HeldBy(a.E), cheese)
                        && TacoPortions(HeldBy(a.E)) + count <= TacoPrep.PortionsPerTray)
                    .OrderByDescending(a => TacoPortions(HeldBy(a.E)))
                    .ThenBy(a => (a.Pos - source.Pos).sqrMagnitude).FirstOrDefault();
                if (target == null) continue;
                var other = HeldBy(target.E);
                int otherCount = TacoPortions(other);
                if (ClaimedByOther("taco:consolidate")) yield break;
                Status = "Combining taco trays";
                Claim("taco:consolidate");
                Reserved.Add(source.E); Reserved.Add(target.E);
                try
                {
                    foreach (var step in Go(source.E)) yield return step;
                    if (!R || HeldBy(source.E) != tray || TacoPortions(tray) != count
                        || ServerOpenGroups().Count > 0) { R = false; yield break; }
                    foreach (var step in Grab(source.E)) yield return step;
                    if (MyHeld() != tray) { R = false; yield break; }
                    foreach (var step in Go(target.E)) yield return step;
                    if (R && HeldBy(target.E) == other && TacoPortions(other) == otherCount
                        && ServerReadyTray(other, cheese) && ServerOpenGroups().Count == 0)
                        foreach (var step in Grab(target.E)) yield return step;
                    bool merged = HeldBy(target.E) == other && TacoPortions(other) == count + otherCount
                        && (IsEmptyTacoTray(MyHeld()) || MyHeld() == Entity.Null);
                    tacoConsolidateAfter = Now + (merged ? 2f : 15f);
                    Log("TACO consolidate " + (merged ? "done" : "retry later")
                        + " source=" + source.E.Index + " target=" + target.E.Index
                        + " portions=" + count + "+" + otherCount);
                    if (merged) RecordServiceWork("merged", tray, target.E);
                    if (IsEmptyTacoTray(MyHeld()))
                        foreach (var step in ReturnHeldTacoTray()) yield return step;
                    // The source was vacated by this action, so it is the first
                    // recovery destination when the game refuses consolidation.
                    if (MyHeld() != Entity.Null && HeldBy(source.E) == Entity.Null)
                        foreach (var step in PutOn(source.E)) yield return step;
                    R = merged;
                }
                finally { Reserved.Remove(source.E); Reserved.Remove(target.E); Release("taco:consolidate"); }
                yield break;
            }
        }
    }
}
