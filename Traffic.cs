using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        readonly Dictionary<int, Vector2Int> idleSpots = new Dictionary<int, Vector2Int>();
        readonly Dictionary<int, float> idleResume = new Dictionary<int, float>();
        readonly Dictionary<int, Vector2Int> idleVacated = new Dictionary<int, Vector2Int>();
        static float FlatDistance(Vector3 a, Vector3 b)
        {
            var d = a - b;
            return d.x * d.x + d.z * d.z;
        }

        HashSet<Vector2Int> MovementTraffic()
        {
            var blocked = UsesServiceNavigation ? ServerTraffic() : new HashSet<Vector2Int>();
            foreach (var p in CustomerPositions())
            {
                var cell = Nav.Cell(p);
                blocked.Add(cell);
                // Fractional customer positions can also obstruct a neighbouring centre.
                for (int x = -1; x <= 1; x++)
                    for (int z = -1; z <= 1; z++)
                    {
                        var nearby = cell + new Vector2Int(x, z);
                        if (FlatDistance(p, Nav.Center(nearby)) < 0.81f) blocked.Add(nearby);
                    }
            }
            return blocked;
        }

        List<Vector3> GoPath(HashSet<Vector2Int> goals)
        {
            var blocked = MovementTraffic();
            var allowed = new HashSet<Vector2Int>(goals);
            allowed.ExceptWith(blocked);
            if (UsesServiceNavigation) return nav.ServicePath(MyPos, allowed, CleanerWasteNavigation || ServerWashNavigation, blocked);
            // A cook already at work must not route out through the dining room.
            if (cur != null && cur.Role == BotRole.Cook && nav.IsKitchen(MyPos))
            {
                allowed.RemoveWhere(c => !nav.IsKitchen(Nav.Center(c)));
                blocked.UnionWith(nav.RoomCells().Where(c => !nav.IsKitchen(Nav.Center(c))));
            }
            return allowed.Count == 0 ? null : nav.Path(MyPos, allowed, blocked);
        }

        bool StepHasTraffic(Vector3 from, Vector3 to)
        {
            var delta = to - from;
            delta.y = 0;
            float length = delta.sqrMagnitude;
            foreach (var p in CustomerPositions())
            {
                // CustomerPositions excludes seated customers at the source.
                var relative = p - from; relative.y = 0;
                float along = length < 0.0001f ? 0 : Mathf.Clamp01(Vector3.Dot(relative, delta) / length);
                if (FlatDistance(p, from + delta * along) < 0.81f
                    && (length < 0.0001f || Vector3.Dot(relative, delta) > 0)) return true;
            }
            return UsesServiceNavigation && ServerTraffic().Any(c =>
                FlatDistance(Nav.Center(c), to) < 0.7f);
        }

        IEnumerable<int> YieldServerTraffic()
        {
            string previous = Status;
            Status = "Blocked by traffic";
            try { foreach (var step in StepAsideForTraffic()) yield return step; }
            finally { Status = previous; }
        }

        IEnumerable<int> StepAsideForTraffic()
        {
            body.MoveWorld = Vector2.zero;
            var me = MyPos;
            var obstacles = CustomerPositions().ToList();
            if (UsesServiceNavigation) obstacles.AddRange(ServerTraffic().Select(Nav.Center));
            float clearance = obstacles.Count == 0 ? 0 : obstacles.Min(p => FlatDistance(p, me));
            var candidates = nav.RoomCells().Where(c => FlatDistance(Nav.Center(c), me) > 0.1f
                && FlatDistance(Nav.Center(c), me) < 2.1f
                && !nav.IsOutside(Nav.Center(c))
                && (!UsesServiceNavigation || ServerWashNavigation || nav.IsDining(Nav.Center(c)))
                && (cur == null || cur.Role != BotRole.Cook || !nav.IsKitchen(me) || nav.IsKitchen(Nav.Center(c)))
                && !agents.Any(a => a != cur && HasInteractionPosition(a.Me) && FlatDistance(PosOf(a.Me), Nav.Center(c)) < 0.8f)
                && (obstacles.Count == 0 || obstacles.Min(p => FlatDistance(p, Nav.Center(c))) > clearance + 0.15f))
                .OrderByDescending(c => obstacles.Count == 0 ? 0 : obstacles.Min(p => FlatDistance(p, Nav.Center(c))));
            foreach (var c in candidates)
            {
                var path = GoPath(new HashSet<Vector2Int> { c });
                if (path == null || path.Count != 1 || StepHasTraffic(me, path[0])) continue;
                foreach (var _ in WalkShortStep(path[0], 0.3f)) yield return 0;
                yield break;
            }
            // Nothing safe to do: stop briefly, then let the caller re-plan.
            float until = Now + 0.2f;
            while (Now < until) { body.MoveWorld = Vector2.zero; yield return 0; }
        }

        IEnumerable<int> WalkShortStep(Vector3 point, float duration)
        {
            float until = Now + duration;
            while (Now < until)
            {
                var me = MyPos;
                var d = new Vector2(point.x - me.x, point.z - me.z);
                if (d.sqrMagnitude < 0.04f || StepHasTraffic(me, point)) break;
                body.MoveWorld = d.normalized;
                yield return 0;
            }
            body.MoveWorld = Vector2.zero;
        }

        IEnumerable<int> ReturnCookToKitchen()
        {
            var goals = new HashSet<Vector2Int>(nav.RoomCells().Where(c => nav.IsKitchen(Nav.Center(c))));
            if (goals.Count == 0) yield break;
            var path = GoPath(goals);
            if (path != null && path.Count > 0)
                foreach (var _ in WalkShortStep(path[0], 0.3f)) yield return 0;
            else
                foreach (var _ in YieldServerTraffic()) yield return 0;
        }

        IEnumerable<int> ClearServerKitchen()
        {
            if (nav.IsDining(MyPos)) yield break;
            var goals = new HashSet<Vector2Int>(nav.RoomCells().Where(c => nav.IsDining(Nav.Center(c))));
            var path = GoPath(goals);
            if (path != null && path.Count > 0)
                foreach (var _ in WalkShortStep(path[0], 0.3f)) yield return 0;
            else
                foreach (var _ in YieldServerTraffic()) yield return 0;
        }

        // Travel back during the refill, leaving the final approach clear
        // until the waiter can actually drop the empty tray.
        IEnumerable<int> ApproachTrayReturn()
        {
            if (!IsServer || !IsEmptyTacoTray(MyHeld()) || !nav.IsDining(MyPos)) yield break;
            var pass = Appls.FirstOrDefault(a => a.E == serverNeedsCounter && IsServiceCounter(a));
            if (pass == null) yield break;
            var path = GoPath(new HashSet<Vector2Int>(nav.StandingCells(pass.Pos)));
            if (path == null || path.Count < 2) yield break;
            foreach (var step in WalkShortStep(path[0], 0.3f)) yield return step;
        }

        IEnumerable<int> IdleServiceStep()
        {
            if (!UsesServiceNavigation) yield break;
            if (!nav.IsDining(MyPos))
            {
                foreach (var _ in ClearServerKitchen()) yield return 0;
                yield break;
            }
            var me = MyPos;
            var customers = CustomerPositions();
            if (customers.Any(p => FlatDistance(p, me) < 1.3225f)
                || (IsFloorCleaner && agents.Any(a => !a.RemoveMe && a.Role == BotRole.Server
                    && HasInteractionPosition(a.Me) && FlatDistance(PosOf(a.Me), me) < 1.44f)))
            {
                idleVacated[cur.Index] = Nav.Cell(me);
                idleResume[cur.Index] = Now + 1.5f;
                idleSpots.Remove(cur.Index);
                foreach (var _ in YieldServerTraffic()) yield return 0;
                yield break;
            }
            // After yielding, let the customer pass before returning toward a waiting spot.
            if (idleResume.TryGetValue(cur.Index, out float resume) && Now < resume)
            { body.MoveWorld = Vector2.zero; yield break; }
            var directions = new[] { Vector2Int.up, Vector2Int.down, Vector2Int.left, Vector2Int.right };
            var cells = nav.RoomCells().Where(c => nav.IsDining(Nav.Center(c)) && nav.Walkable(c)).ToList();
            if (cells.Count == 0) yield break;
            var center = new Vector3(cells.Average(c => (float)c.x), 0, cells.Average(c => (float)c.y));
            // Once an order is open, wait on the dining side of the pass
            // instead of walking back to the middle between tray pickups.
            bool waitingForTray = false;
            if (IsServer && MenuItems().Contains(TacoPrep.Individual))
            {
                if (ServerOpenGroups().Count == 0)
                {
                    var group = NextTacoGroup(true);
                    if (group != Unity.Entities.Entity.Null)
                    {
                        var table = Appls.FirstOrDefault(a => TacoTableFor(a, group));
                        if (table != null) center = table.Pos;
                    }
                }
                else if (OpenTacoDemand().Count > 0)
                {
                    var pass = Appls.Where(a => IsServiceCounter(a) && !IsReturnCounter(a)
                        && ServerPath(a, false) != null).OrderBy(a => FlatDistance(me, a.Pos)).FirstOrDefault();
                    if (pass != null) { center = pass.Pos; waitingForTray = true; }
                }
            }
            var traffic = MovementTraffic();
            var candidates = cells.Where(c => !traffic.Contains(c)
                && !idleSpots.Any(kv => kv.Key != cur.Index && kv.Value == c)
                && !agents.Any(a => a != cur && HasInteractionPosition(a.Me) && FlatDistance(PosOf(a.Me), Nav.Center(c)) < 1f)
                && !customers.Any(p => FlatDistance(p, Nav.Center(c)) < 1.69f)
                && !(idleVacated.TryGetValue(cur.Index, out var vacated) && c == vacated && Now < resume + 2f)
                && !Appls.Any(a => Nav.Cell(a.Pos) == c
                    || (waitingForTray && FlatDistance(a.Pos, Nav.Center(c)) <= 1f && ServerBuffet(a)))
                && directions.Count(d => nav.IsDining(Nav.Center(c + d)) && nav.Walkable(c + d)) >= 2
                // A walkable exit from the room is a doorway, never a waiting spot.
                && !directions.Any(d => !nav.IsDining(Nav.Center(c + d)) && nav.Walkable(c + d)))
                .OrderBy(c => FlatDistance(Nav.Center(c), center)
                    + directions.Count(d => !nav.Walkable(c + d)) * 2f
                    + Appls.Where(a => a.IsTable || IsReturnCounter(a))
                        .Sum(a => Mathf.Max(0, 4f - FlatDistance(a.Pos, Nav.Center(c))) * 2f)
                    + FlatDistance(Nav.Center(c), me) * 0.05f
                    - (idleSpots.TryGetValue(cur.Index, out var previous) && previous == c ? 1f : 0f));
            foreach (var c in candidates)
            {
                var path = GoPath(new HashSet<Vector2Int> { c });
                if (path == null) continue;
                idleSpots[cur.Index] = c;
                if (path.Count > 0) foreach (var _ in WalkShortStep(path[0], 0.25f)) yield return 0;
                yield break;
            }
            idleSpots.Remove(cur.Index);
            body.MoveWorld = Vector2.zero;
        }
    }
}
