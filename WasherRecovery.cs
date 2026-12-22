using System.Collections.Generic;
using System.Linq;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        IEnumerable<Vector2Int> WasherExits(Vector2Int c, HashSet<Vector2Int> traffic)
            => nav.StandingCells(Nav.Center(c), false).Where(n => !IsChairCell(n) && !traffic.Contains(n)
                && nav.CanStep(c,n) && !nav.IsOutside(Nav.Center(n)));

        IEnumerable<int> LeaveWasherSeat()
        {
            var c=Nav.Cell(MyPos);
            if (!IsLearningDishwasher || !IsChairCell(c)) yield break;
            var traffic=MovementTraffic();
            foreach(var n in WasherExits(c,traffic).OrderByDescending(n=>TeammatePositions()
                .Select(p=>FlatDistance(p,Nav.Center(n))).DefaultIfEmpty(0).Min()))
            {
                if(StepHasTraffic(MyPos,Nav.Center(n))) continue;
                foreach(var step in WalkShortStep(Nav.Center(n),.42f)) yield return step;
                yield break;
            }
        }
        // Called after DropHeld fails. Never convert a transient route failure
        // into a parking job on the food pass or another cooking surface.
        IEnumerable<int> RecoverWasherPlate()
        {
            R = false;
            if (!IsLearningDishwasher || MyHeld() == Entity.Null || CurrentTool() != Entity.Null) yield break;
            var plate = MyHeld();
            int dirty = ItemId(plate);
            if (!dirtyIds.Contains(dirty) || DishNeedsClearing(dirty)) yield break;
            float deadline = Now + 4f;
            var attempted = new HashSet<Entity>();
            Status = "Lavaboya erişim bekliyor";
            for (int retry = 0; retry < 12 && Now < deadline && MyHeld() == plate; retry++)
            {
                Snapshot();
                var sinks = Appls.Where(a => (a.IsSink || BulkWasher(a)) && CanWashAt(a, dirty)
                    && !attempted.Contains(a.E)).ToList();
                var reachable = sinks.Select(a => new { Target = a, Steps = CookWalkSteps(a) })
                    .Where(a => a.Steps >= 0).OrderBy(a => a.Steps).FirstOrDefault();
                if (reachable != null)
                {
                    attempted.Add(reachable.Target.E);
                    foreach (var step in LearnedDishDeposit(Entity.Null, dirty, reachable.Target)) yield return step;
                    if (MyHeld() != plate) yield break;
                }
                else
                {
                    // Plan toward each sink without temporary bodies, then walk only
                    // a prefix that is currently reachable with all traffic respected.
                    // A newly free route/alternate sink is reconsidered next iteration.
                    List<Vector3> advance = null;
                    int bestRemaining = int.MaxValue;
                    foreach (var sink in sinks)
                    {
                        var route = nav.Path(MyPos, new HashSet<Vector2Int>(nav.StandingCells(sink.Pos)), occupiedSeats);
                        if (route == null) continue;
                        for (int i = route.Count - 1; i >= 0; i--)
                        {
                            if (FlatDistance(MyPos, route[i]) < .16f) continue;
                            var safe = GoPath(new HashSet<Vector2Int> { Nav.Cell(route[i]) });
                            if (safe == null || safe.Count == 0 || StepHasTraffic(MyPos, safe[0])) continue;
                            int remaining = route.Count - i;
                            if (remaining < bestRemaining) { advance = safe; bestRemaining = remaining; }
                            break;
                        }
                    }
                    if (advance != null)
                    {
                        foreach (var step in WalkShortStep(advance[0], .3f)) yield return step;
                    }
                    else
                    {
                        foreach (var step in YieldServerTraffic()) yield return step;
                    }
                }
                if (MyHeld() != plate) yield break;
                body.MoveWorld = Vector2.zero;
                foreach (var step in Pause(.2f)) yield return step;
            }
            // Failure leaves exactly the same plate in the washer's hands.
            R = false;
        }
    }
}
