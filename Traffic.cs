using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Kitchen;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        readonly HashSet<int> positionedToday = new HashSet<int>();
        readonly Dictionary<int, Vector2Int> idleSpots = new Dictionary<int, Vector2Int>();
        readonly Dictionary<int, float> idleResume = new Dictionary<int, float>();
        readonly Dictionary<int, Vector2Int> idleVacated = new Dictionary<int, Vector2Int>();
        static float FlatDistance(Vector3 a, Vector3 b)
        {
            var d = a - b;
            return d.x * d.x + d.z * d.z;
        }

        // Seated guests never move. A bot that wants to go somewhere but has not left its spot
        // beside one for three seconds pushes out to the clearest neighbouring tile.
        sealed class Wedge { public Vector3 At; public float Since, Until; public Vector3 Goal; }
        readonly Dictionary<int, Wedge> wedges = new Dictionary<int, Wedge>();
        bool WedgeEscape(BotAgent a, bool wanted, out Vector2 move)
        {
            move = Vector2.zero;
            var me = MyPos;
            if (!wedges.TryGetValue(a.Index, out var w)) wedges[a.Index] = w = new Wedge { At = me, Since = Now };
            if (Now >= w.Until)
            {
                bool beside = walkingCustomers.Any(p => FlatDistance(p, me) < 1.21f);
                if (!wanted || !beside || FlatDistance(me, w.At) > .09f) { if (!wanted && beside && FlatDistance(me, w.At) <= .09f) return false; w.At = me; w.Since = Now; return false; }
                if (Now - w.Since < 3f) return false;
                var here = Nav.Cell(me);
                var options = new[] { here, here + Vector2Int.up, here + Vector2Int.down, here + Vector2Int.left, here + Vector2Int.right }
                    .Where(c => (c == here && FlatDistance(Nav.Center(c), me) > .04f) || (c != here && nav.CanStep(here, c) && !nav.IsOutside(Nav.Center(c)) && !occupiedSeats.Contains(c)))
                    .Select(Nav.Center).ToList();
                w.Since = Now;
                if (options.Count == 0) return false;
                // Never the same way out twice in a row: the first one may be blocked by a chair.
                var last = w.Goal;
                w.Goal = options.OrderBy(p => FlatDistance(p, last) < .01f && options.Count > 1)
                    .ThenByDescending(p => walkingCustomers.Min(c => FlatDistance(c, p))).First();
                w.Until = Now + .7f;
                Log("TRAFFIC wedged at " + me.ToString("F1") + " leaving to " + Nav.Cell(w.Goal));
            }
            var d = new Vector2(w.Goal.x - me.x, w.Goal.z - me.z);
            if (d.magnitude < .15f) { w.Until = 0; w.At = me; w.Since = Now; return false; }
            move = d.normalized;
            return true;
        }

        bool IsChairCell(Vector2Int c)
        {
            var e = TileManager.GetOccupant(Nav.Center(c));
            return e != Unity.Entities.Entity.Null && EntityManager.HasComponent<CApplianceChair>(e);
        }

        HashSet<Vector2Int> MovementTraffic()
        {
            var blocked = UsesServiceNavigation || IsLearningDishwasher ? ServerTraffic() : new HashSet<Vector2Int>();
            blocked.UnionWith(occupiedSeats);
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

        List<Vector3> GoPath(HashSet<Vector2Int> goals, HashSet<Vector2Int> extraBlocked = null, bool takingOrder = false)
        {
            var blocked = MovementTraffic();
            if (extraBlocked != null) blocked.UnionWith(extraBlocked);
            if (takingOrder) blocked.UnionWith(occupiedSeats);
            var allowed = new HashSet<Vector2Int>(goals);
            allowed.ExceptWith(blocked);
            if (IsLearningDishwasher && allowed.Count > 0)
            {
                // Prefer the clear aisle over an unoccupied chair that may fill mid-trip.
                var aisle = new HashSet<Vector2Int>(blocked);
                foreach (var a in Appls)
                    if (EntityManager.HasComponent<CApplianceChair>(a.E)) aisle.Add(Nav.Cell(a.Pos));
                var clear = UsesServiceNavigation ? nav.ServicePath(MyPos, allowed, false, aisle) : nav.Path(MyPos, allowed, aisle);
                // Go around tiles where it has held teammates up, unless that is a long detour.
                var costly = CostlyTiles();
                if (costly.Count > 0)
                {
                    costly.ExceptWith(allowed); costly.Remove(Nav.Cell(MyPos)); costly.UnionWith(aisle);
                    var quiet = UsesServiceNavigation ? nav.ServicePath(MyPos, allowed, false, costly) : nav.Path(MyPos, allowed, costly);
                    if (quiet != null && (clear == null || quiet.Count <= clear.Count + 4)) return quiet;
                }
                if (clear != null) return clear;
            }
            // The same for everybody else out there: a guest who sits down behind a bot can shut it in a corner for the whole meal.
            bool crossing = cur != null && cur.Role == BotRole.Cook && !nav.IsKitchen(MyPos);
            if (!IsLearningDishwasher && allowed.Count > 0 && (crossing || UsesServiceNavigation))
            {
                var seats = new HashSet<Vector2Int>(blocked);
                foreach (var a in Appls) if (EntityManager.HasComponent<CApplianceChair>(a.E)) seats.Add(Nav.Cell(a.Pos));
                seats.Remove(Nav.Cell(MyPos));
                bool inside = !takingOrder && (CleanerWasteNavigation || ServerWashNavigation);
                List<Vector3> Way(HashSet<Vector2Int> shut) => UsesServiceNavigation ? nav.ServicePath(MyPos, allowed, inside, shut) : nav.Path(MyPos, allowed, shut);
                var open = Way(seats);
                if (open != null && (crossing || open.Count <= (Way(blocked)?.Count ?? int.MaxValue - 4) + 4)) return open;
            }
            if (UsesServiceNavigation) return nav.ServicePath(MyPos, allowed, !takingOrder && (CleanerWasteNavigation || ServerWashNavigation), blocked);
            // A cook already at work must not route out through the dining room.
            if (cur != null && cur.Role == BotRole.Cook && nav.IsKitchen(MyPos) && !toolReturns.Contains(cur.Index))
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
                var relative = p - from; relative.y = 0;
                float along = length < 0.0001f ? 0 : Mathf.Clamp01(Vector3.Dot(relative, delta) / length);
                if (FlatDistance(p, from + delta * along) < 0.81f
                    && (length < 0.0001f || Vector3.Dot(relative, delta) > 0)) return true;
            }
            // Use actual teammate positions: cell centres miss fractional overlaps.
            // A washer already close to someone must still be able to escape.
            // With a guest's plate in hand an idle teammate half a step off the lane must not stop it.
            float room = ReliefServing && MyHeld() != Unity.Entities.Entity.Null ? .42f : .81f;
            if (IsLearningDishwasher)
                foreach (var p in TeammatePositions())
                {
                    var relative = p - from; relative.y = 0;
                    float along = length < 0.0001f ? 0 : Mathf.Clamp01(Vector3.Dot(relative, delta) / length);
                    if (FlatDistance(p, from + delta * along) < room
                        && (length < 0.0001f || Vector3.Dot(relative, delta) > 0)) return true;
                }
            return UsesServiceNavigation && !IsLearningDishwasher && ServerTraffic().Any(c =>
                FlatDistance(Nav.Center(c), to) < 0.7f);
        }

        IEnumerable<Vector3> TeammatePositions() => agents
            .Where(a => a != cur && !a.RemoveMe && HasInteractionPosition(a.Me))
            .Select(a => PosOf(a.Me));

        // The dishwasher gives way to a cook or waiter who is trying to walk right beside it.
        BotAgent PassingTeammate() => !IsLearningDishwasher ? null : agents.FirstOrDefault(a => a != cur && !a.RemoveMe
            && (a.Role == BotRole.Cook || a.Role == BotRole.Server) && HasInteractionPosition(a.Me)
            && a.Body.MoveWorld.sqrMagnitude > .25f && FlatDistance(PosOf(a.Me), MyPos) < 1.96f);

        bool WasherNearCook() => IsLearningDishwasher && agents.Any(a => a != cur && !a.RemoveMe
            && a.Role == BotRole.Cook && HasInteractionPosition(a.Me)
            && FlatDistance(PosOf(a.Me), MyPos) < 1.44f);

        bool ServiceSideClear(Vector3 target)
        {
            var me = MyPos;
            return !MovementTraffic().Contains(Nav.Cell(me))
                && nav.StandingCells(target).Contains(Nav.Cell(me))
                && !StepHasTraffic(me, me + (target - me).normalized * 0.2f);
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
            if (IsLearningDishwasher) obstacles.AddRange(TeammatePositions());
            else if (UsesServiceNavigation) obstacles.AddRange(ServerTraffic().Select(Nav.Center));
            float clearance = obstacles.Count == 0 ? 0 : obstacles.Min(p => FlatDistance(p, me));
            bool carryingDirty = IsLearningDishwasher && dirtyIds.Contains(ItemId(MyHeld()));
            if (carryingDirty && !PlatePolicy.ShouldStepAsideWithDish(obstacles.Count == 0 ? float.PositiveInfinity : clearance))
            {
                // Retry from here. Repeatedly maximising distance from a distant
                // cook used to send the washer back through the dining room.
                foreach (var step in Pause(.2f)) yield return step;
                yield break;
            }
            bool keepKitchenSide = carryingDirty && nav.IsKitchen(me);
            var candidates = nav.RoomCells().Where(c => FlatDistance(Nav.Center(c), me) > 0.1f
                && FlatDistance(Nav.Center(c), me) < 2.1f
                && !nav.IsOutside(Nav.Center(c))
                && (IsLearningDishwasher || !UsesServiceNavigation || ServerWashNavigation || nav.IsDining(Nav.Center(c)))
                && (cur == null || cur.Role != BotRole.Cook || !nav.IsKitchen(me) || nav.IsKitchen(Nav.Center(c)))
                && !agents.Any(a => a != cur && HasInteractionPosition(a.Me) && FlatDistance(PosOf(a.Me), Nav.Center(c)) < 0.8f)
                && (obstacles.Count == 0 || obstacles.Min(p => FlatDistance(p, Nav.Center(c))) > clearance + 0.15f))
                .OrderBy(c => keepKitchenSide && !nav.IsKitchen(Nav.Center(c)))
                .ThenByDescending(c => obstacles.Count == 0 ? 0 : obstacles.Min(p => FlatDistance(p, Nav.Center(c))));
            foreach (var c in candidates)
            {
                var path = GoPath(new HashSet<Vector2Int> { c });
                if (path == null || path.Count != 1 || StepHasTraffic(me, path[0])) continue;
                if (PassingTeammate() is BotAgent other)
                {
                    // Half a step only bounced back into the same doorway. Clear the tile completely
                    // and stay clear until the teammate is through.
                    foreach (var _ in WalkShortStep(path[0], 0.9f)) yield return 0;
                    float limit = Now + 1.5f;
                    while (Now < limit && PassingTeammate() == other && Nav.Cell(MyPos) != Nav.Cell(me)) { body.MoveWorld = Vector2.zero; yield return 0; }
                    yield break;
                }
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
            // The way out is taken: step out of the way once, then stand still instead of bouncing beside the cook.
            else if (!IsLearningDishwasher || PassingTeammate() != null || WasherNearCook())
                foreach (var _ in YieldServerTraffic()) yield return 0;
            else body.MoveWorld = Vector2.zero;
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

        IEnumerable<int> IdleServiceStep(bool opening = false)
        {
            bool cook = opening && cur.Role == BotRole.Cook;
            if (!opening && !UsesServiceNavigation && !IsLearningDishwasher) yield break;
            bool InRoom(Vector2Int cell) => cook ? nav.IsKitchen(Nav.Center(cell)) : nav.IsDining(Nav.Center(cell));
            if (cook && !nav.IsKitchen(MyPos)) yield break;
            if (!cook && !nav.IsDining(MyPos))
            {
                foreach (var _ in ClearServerKitchen()) yield return 0;
                yield break;
            }
            var me = MyPos;
            // Whoever carries a guest's plate goes first: an idle waiter at the pass clears the way.
            if (IsServer && !opening && MyHeld() == Unity.Entities.Entity.Null && agents.Any(a => a != cur && !a.RemoveMe && reliefTrips.Contains(a.Index)
                && HasInteractionPosition(a.Me) && HeldBy(a.Me) != Unity.Entities.Entity.Null && FlatDistance(PosOf(a.Me), me) < 2.9f))
            {
                foreach (var _ in YieldServerTraffic()) yield return 0;
                yield break;
            }
            var customers = CustomerPositions();
            HashSet<Vector2Int> reservedLane = null;
            if (!opening && (IsServer || IsLearningDishwasher) && OpenMeals().Count > 0)
            {
                var passCells = new HashSet<Vector2Int>(Appls.Where(a => IsServiceCounter(a) && !IsReturnCounter(a))
                    .SelectMany(a => nav.StandingCells(a.Pos)).Where(InRoom));
                var blocked = MovementTraffic();
                if (IsServer)
                {
                    // Stage at the nearest pass while the chef finishes the order.
                    // A seated neighbour alone must not trigger an endless sidestep.
                    var approach = nav.ServicePath(me, passCells, false, blocked);
                    if (approach != null)
                    {
                        if (approach.Count == 0 && !customers.Any(p => FlatDistance(p, me) < .81f))
                        { body.MoveWorld = Vector2.zero; yield break; }
                        if (approach.Count > 0 && !StepHasTraffic(me, approach[0]))
                        {
                            foreach (var step in WalkShortStep(approach[0], .25f)) yield return step;
                            yield break;
                        }
                    }
                }
                else
                {
                    // MovementTraffic excludes this washer. Plan from each waiter
                    // as if the washer stepped away, without ignoring diners.
                    reservedLane = new HashSet<Vector2Int>();
                    foreach (var waiter in agents.Where(a => !a.RemoveMe && a.Role == BotRole.Server
                        && HasInteractionPosition(a.Me)))
                    {
                        var start = PosOf(waiter.Me);
                        var otherTraffic = new HashSet<Vector2Int>(blocked);
                        otherTraffic.Remove(Nav.Cell(start));
                        var lane = nav.ServicePath(start, passCells, false, otherTraffic);
                        if (lane != null) reservedLane.UnionWith(lane.Select(v => Nav.Cell(v)));
                    }
                    if (reservedLane.Contains(Nav.Cell(me)))
                    {
                        var exits = new HashSet<Vector2Int>(nav.RoomCells().Where(c => InRoom(c)
                            && !reservedLane.Contains(c) && !passCells.Contains(c) && !blocked.Contains(c)
                            && nav.Walkable(c) && !Appls.Any(a => Nav.Cell(a.Pos) == c)));
                        var escape = nav.ServicePath(me, exits, false, blocked);
                        if (escape != null && escape.Count > 0 && !StepHasTraffic(me, escape[0]))
                        {
                            idleSpots.Remove(cur.Index);
                            idleResume[cur.Index] = Now + 1.5f;
                            Log("DISH clearing service lane " + Nav.Cell(me) + " -> " + Nav.Cell(escape[0]));
                            foreach (var step in WalkShortStep(escape[0], .3f)) yield return step;
                            yield break;
                        }
                    }
                }
            }
            // A seated neighbour may never move. After yielding, do not bounce
            // between adjacent cells while idle. Active jobs bypass this cooldown.
            if (!opening && IsLearningDishwasher && idleResume.TryGetValue(cur.Index, out var holdUntil)
                && Now < holdUntil && !customers.Any(p => FlatDistance(p, me) < .81f))
            { body.MoveWorld = Vector2.zero; yield break; }
            if ((!opening && IsLearningDishwasher && TeammatePositions().Any(p => FlatDistance(p, me) < 1.44f))
                || customers.Any(p => FlatDistance(p, me) < 1.3225f)
                || (IsFloorCleaner && agents.Any(a => !a.RemoveMe && a.Role == BotRole.Server
                    && HasInteractionPosition(a.Me) && FlatDistance(PosOf(a.Me), me) < 1.44f)))
            {
                idleVacated[cur.Index] = Nav.Cell(me);
                idleResume[cur.Index] = Now + (opening && IsLearningDishwasher ? .15f : 1.5f);
                idleSpots.Remove(cur.Index);
                foreach (var _ in YieldServerTraffic()) yield return 0;
                yield break;
            }
            // After yielding, let the customer pass before returning toward a waiting spot.
            if (idleResume.TryGetValue(cur.Index, out float resume) && Now < resume)
            { body.MoveWorld = Vector2.zero; yield break; }
            var directions = new[] { Vector2Int.up, Vector2Int.down, Vector2Int.left, Vector2Int.right };
            var cells = nav.RoomCells().Where(c => InRoom(c) && nav.Walkable(c)).ToList();
            if (cells.Count == 0) yield break;
            var center = new Vector3(cells.Average(c => (float)c.x), 0, cells.Average(c => (float)c.y));
            if (opening)
            {
                // Keep stable, separate destinations while the team leaves a shared spawn.
                // A position close to the room centre takes precedence over the idle edge score.
                var busy = MovementTraffic();
                busy.UnionWith(ServerTraffic());
                var peers = idleSpots.Where(kv => kv.Key != cur.Index).Select(kv => kv.Value).ToList();
                float nearest = cells.Where(c => !IsChairCell(c)).Select(c => FlatDistance(Nav.Center(c), center))
                    .DefaultIfEmpty(0f).Min();
                var openings = cells.Where(c => FlatDistance(Nav.Center(c),center) <= nearest + 4.5f
                    && !busy.Contains(c) && !peers.Contains(c) && !IsChairCell(c)
                    && !directions.Any(d => !InRoom(c+d) && nav.CanStep(c,c+d))
                    && directions.Count(d => InRoom(c+d) && nav.CanStep(c,c+d)) >= 2)
                    .OrderBy(c => idleSpots.TryGetValue(cur.Index, out var prior) && c==prior ? 0 : 1)
                    .ThenBy(c => FlatDistance(Nav.Center(c), center)
                        + peers.Sum(p => Mathf.Max(0f, 3f-FlatDistance(Nav.Center(c),Nav.Center(p)))*3f)
                        + directions.Count(d => !nav.CanStep(c,c+d)) * .65f)
                    .ThenBy(c => c.x).ThenBy(c => c.y);
                foreach(var c in openings)
                {
                    var goals = new HashSet<Vector2Int> { c };
                    var path = cook ? GoPath(goals, busy) : nav.ServicePath(me, goals, false, busy);
                    if (path == null || (path.Count > 0 && StepHasTraffic(me,path[0]))) continue;
                    idleSpots[cur.Index]=c;
                    if (path.Count>0) foreach(var step in WalkShortStep(path[0],.3f)) yield return step;
                    yield break;
                }
                idleSpots.Remove(cur.Index);
                body.MoveWorld = Vector2.zero;
                yield break;
            }
            // Once an order is open, wait on the dining side of the pass
            // instead of walking back to the middle between tray pickups.
            bool waitingForTray = false;
            if (!opening && IsServer && MenuItems().Contains(TacoPrep.Individual))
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
            // Prefer the edge of the dining room, away from the static serving
            // routes. Keep these as costs so a small room still has a reachable spot.
            var washerLanes = new HashSet<Vector2Int>();
            var washerEntrances = new HashSet<Vector2Int>();
            if (IsLearningDishwasher)
            {
                foreach (var c in cells)
                    if (directions.Any(d => !InRoom(c + d) && nav.Walkable(c + d))) washerEntrances.Add(c);
                foreach (var a in Appls.Where(a => IsServiceCounter(a) || IsReturnCounter(a)))
                    washerEntrances.UnionWith(nav.StandingCells(a.Pos).Where(InRoom));
                foreach (var start in washerEntrances)
                    foreach (var table in Appls.Where(a => a.IsTable))
                    {
                        // A geometric lane is enough for waiting preferences;
                        // never run a path search per entrance/table on idle ticks.
                        var from = Nav.Center(start);
                        var delta = table.Pos - from; delta.y = 0;
                        float length = delta.sqrMagnitude;
                        foreach (var c in cells)
                        {
                            var point = Nav.Center(c);
                            float along = length < 0.0001f ? 0 : Mathf.Clamp01(Vector3.Dot(point - from, delta) / length);
                            if (FlatDistance(point, from + delta * along) < 0.36f) washerLanes.Add(c);
                        }
                    }
            }
            var traffic = MovementTraffic();
            var teammates = ServerTraffic();
            traffic.UnionWith(teammates);
            if (reservedLane != null) traffic.UnionWith(reservedLane);
            teammates.Remove(Nav.Cell(me));
            var candidates = cells.Where(c => !traffic.Contains(c)
                && !idleSpots.Any(kv => kv.Key != cur.Index && kv.Value == c)
                && !agents.Any(a => a != cur && HasInteractionPosition(a.Me) && FlatDistance(PosOf(a.Me), Nav.Center(c)) < 1f)
                && !customers.Any(p => FlatDistance(p, Nav.Center(c)) < 1.69f)
                && !(idleVacated.TryGetValue(cur.Index, out var vacated) && c == vacated && Now < resume + 2f)
                && !Appls.Any(a => Nav.Cell(a.Pos) == c
                    || (waitingForTray && FlatDistance(a.Pos, Nav.Center(c)) <= 1f && ServerBuffet(a)))
                && directions.Count(d => InRoom(c + d) && nav.Walkable(c + d)) >= 2
                // A walkable exit from the room is a doorway, never a waiting spot.
                && !directions.Any(d => !InRoom(c + d) && nav.Walkable(c + d)))
                // A corner beside the front door can look quiet before guests arrive.
                // Prefer interior cells even after the opening walk has ended.
                .OrderBy(c => IsLearningDishwasher && directions.Any(d => nav.IsOutside(Nav.Center(c + d))))
                .ThenBy(c => FlatDistance(Nav.Center(c), center) * (IsLearningDishwasher ? 2f : 1f)
                    + directions.Count(d => !nav.Walkable(c + d)) * 2f
                    + (IsLearningDishwasher ? (washerLanes.Contains(c) ? 5f : 0f) + 40f * Manners().TileCost(MannersPolicy.Key(c.x, c.y))
                        + washerEntrances.Sum(e => Mathf.Max(0, 4f - FlatDistance(Nav.Center(e), Nav.Center(c))) * 4f)
                        + TeammatePositions().Sum(p => Mathf.Max(0, 4f - FlatDistance(p, Nav.Center(c))) * 3f) : 0f)
                    + Appls.Where(a => a.IsTable || IsReturnCounter(a))
                        .Sum(a => Mathf.Max(0, 4f - FlatDistance(a.Pos, Nav.Center(c))) * 2f)
                    + FlatDistance(Nav.Center(c), me) * 0.05f
                    - (idleSpots.TryGetValue(cur.Index, out var previous) && previous == c ? (IsLearningDishwasher ? 4f : 1f) : 0f));
            foreach (var c in candidates)
            {
                var goals = new HashSet<Vector2Int> { c };
                var path = cook ? GoPath(goals, teammates) : nav.ServicePath(me, goals, false, traffic);
                if (path == null) continue;
                if (IsLearningDishwasher && path.Count > 0 && StepHasTraffic(me, path[0])) continue;
                idleSpots[cur.Index] = c;
                if (path.Count > 0) foreach (var _ in WalkShortStep(path[0], 0.25f)) yield return 0;
                yield break;
            }
            idleSpots.Remove(cur.Index);
            body.MoveWorld = Vector2.zero;
        }
    }
}
