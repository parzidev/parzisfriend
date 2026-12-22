using System;
using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        // Chairs have a live interaction proxy. Use its flank only when no
        // straight edge is open. A seat is never a destination or a waypoint.
        bool LinkedSeat(Entity seat, Entity table)
        {
            if (!HasInteractionPosition(seat) || !EntityManager.HasComponent<CInteractionProxy>(seat)) return false;
            var p = EntityManager.GetComponentData<CInteractionProxy>(seat);
            return p.IsActive && p.Target == table;
        }

        IEnumerable<(Vector2Int cell, Entity seat)> TableFlanks(Entity table, Vector3 pos)
        {
            if (!(IsServer || ReliefServing) || !HasInteractionPosition(table) || !EntityManager.HasComponent<CApplianceTable>(table)) yield break;
            var t = Nav.Cell(pos);
            foreach (var a in Appls)
            {
                if (!LinkedSeat(a.E, table)) continue;
                var s = Nav.Cell(a.Pos);
                if (Math.Abs(t.x-s.x)+Math.Abs(t.y-s.y) != 1) continue;
                foreach (var c in nav.StandingCells(a.Pos))
                    if (Math.Abs(t.x-c.x) == 1 && Math.Abs(t.y-c.y) == 1
                        && nav.IsDining(Nav.Center(c)) && !occupiedSeats.Contains(c))
                        yield return (c, a.E);
            }
        }

        HashSet<Vector2Int> ServiceCells(Entity target, Vector3 pos, HashSet<Vector2Int> banned = null)
        {
            if ((IsServer || ReliefServing) && cur != null && deliveryEdges.TryGetValue(cur.Index, out var selected)
                && deliveryTargets.TryGetValue(cur.Index, out var selectedTarget) && selectedTarget == target
                && EntityManager.HasComponent<CApplianceTable>(target))
                return banned != null && banned.Contains(selected) || MovementTraffic().Contains(selected)
                    ? new HashSet<Vector2Int>() : new HashSet<Vector2Int> { selected };
            var cells = new HashSet<Vector2Int>(nav.StandingCells(pos));
            if (banned != null) cells.ExceptWith(banned);
            if (IsLearningDishwasher && !ReliefServing && EntityManager.HasComponent<CApplianceTable>(target))
            {
                // Use the open side. A wall table may have chairs on every usable
                // side, so an empty chair with a clear exit must remain a fallback.
                var traffic = MovementTraffic();
                cells.ExceptWith(traffic);
                var exits = new HashSet<Vector2Int>(cells.Where(c => WasherExits(c,traffic).Any()));
                var openSide = new HashSet<Vector2Int>(exits.Where(c => !IsChairCell(c)));
                if (openSide.Count > 0 && nav.Path(MyPos,openSide,traffic) != null) return openSide;
                return exits;
            }
            if (!(IsServer || ReliefServing) || !EntityManager.HasComponent<CApplianceTable>(target)) return cells;
            var busy = MovementTraffic();
            cells.ExceptWith(busy);
            // Don't squeeze between a table and a wall when a reachable side
            // lets the waiter step away again. Retain narrow approaches as fallback.
            var table = Nav.Cell(pos);
            bool ClearStep(Vector2Int from, Vector2Int to) =>
                !busy.Contains(to) && nav.IsDining(Nav.Center(to)) && nav.CanStep(from, to);
            bool ReachableSide(HashSet<Vector2Int> sides) => sides.Count > 0
                && nav.ServicePath(MyPos, sides, false, busy) != null;
            var open = new HashSet<Vector2Int>(cells.Where(c => ClearStep(c, c + (c - table))));
            if (ReachableSide(open)) return open;
            var flanks = new HashSet<Vector2Int>(TableFlanks(target, pos).Select(f => f.cell)
                .Where(c => !busy.Contains(c) && (banned == null || !banned.Contains(c))));
            var clear = new HashSet<Vector2Int>(flanks.Where(c =>
                ClearStep(c, c + new Vector2Int(c.x - table.x, 0))
                || ClearStep(c, c + new Vector2Int(0, c.y - table.y))));
            if (ReachableSide(clear)) return clear;
            if (!ReachableSide(cells)) cells.UnionWith(flanks);
            return cells;
        }

        Entity FlankSeat(Entity target)
        {
            if (!(IsServer || ReliefServing) || !HasInteractionPosition(target)) return Entity.Null;
            var c = Nav.Cell(MyPos);
            var pos = PosOf(target);
            var t = Nav.Cell(pos);
            if (Math.Abs(t.x-c.x) != 1 || Math.Abs(t.y-c.y) != 1
                || !EntityManager.HasComponent<CApplianceTable>(target) || MovementTraffic().Contains(c)) return Entity.Null;
            return TableFlanks(target, pos).Where(x => x.cell == c).Select(x => x.seat).FirstOrDefault();
        }

        bool FaceMatches(Entity target)
        {
            var aimed = AttemptTarget();
            return aimed == target || ((IsServer || ReliefServing) && aimed != Entity.Null && LinkedSeat(aimed, target)
                && FlankSeat(target) != Entity.Null);
        }

        bool ServiceContact(Entity target) => ServiceSideClear(PosOf(target))
            || (FlankSeat(target) != Entity.Null && FaceMatches(target));

        Vector2 ContactDirection(Entity target) => (IsServer || ReliefServing) && FaceMatches(target) ? Vector2.zero : TowardsDir(target);
    }
}
