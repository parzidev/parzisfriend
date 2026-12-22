using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
namespace ChefBot
{
    public partial class ChefBotSystem
    {
        sealed class TargetAlternative
        {
            public BotAgent Agent; public Appl Target; public Vector2Int Start; public int Frame; public float Cost;
        }
        TargetAlternative pendingAlternative;
        void NoteRouteAlternative(Appl chosen, int chosenSteps, int nextSteps, Appl other, int otherSteps, int otherNext)
        {
            pendingAlternative = null;
            if (cur == null || chosen == null || other == null || chosen == other || chosenSteps < 0 || nextSteps < 0
                || otherSteps < 0 || otherNext < 0) return;
            pendingAlternative = new TargetAlternative { Agent = cur, Target = chosen, Start = Nav.Cell(MyPos), Frame = UnityEngine.Time.frameCount,
                Cost = RouteCost(other, otherSteps, otherNext) };
        }
        sealed class PathTrial
        {
            public List<Vector3> Path; public Vector2Int Start; public RouteTurn Turn; public string Key; public float Expected, Alternative;
            public bool HasAlternative;
        }
        string WalkKey(List<Vector3> path)
        {
            // Cell sequences distinguish both approach sides and same-side detours.
            string cells = Nav.Cell(MyPos).x + "," + Nav.Cell(MyPos).y + ":"
                + string.Join(";", path.Select(p => Nav.Cell(p).x + "," + Nav.Cell(p).y));
            using (var hash = System.Security.Cryptography.SHA256.Create())
                return "walk:" + BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(cells))).Replace("-", "");
        }
        static string EdgeKey(Vector2Int from, Vector2Int to) => from.x + "," + from.y + ">" + to.x + "," + to.y;
        float WalkEdgeDelay(List<Vector3> path)
        {
            var from = Nav.Cell(MyPos); float delay = 0;
            foreach (var point in path)
            {
                var to = Nav.Cell(point);
                delay += Routes(cur.Role).EdgeDelay(RouteLayout(), cur.Role.ToString(), EdgeKey(from, to));
                from = to;
            }
            return delay;
        }
        void WalkEdgeResult(PathTrial trial, int waypoint, bool clear)
        {
            var turn = trial == null ? null : trial.Turn;
            if (turn == null || waypoint < 0 || waypoint >= trial.Path.Count || !historyDay || Time.IsPaused
                || turn.Pause != routePause || turn.Day != routeDay || cur != turn.Agent || cur.RemoveMe
                || cur.Role != turn.Role || turn.Layout != RouteLayout()) return;
            var from = waypoint == 0 ? trial.Start : Nav.Cell(trial.Path[waypoint - 1]);
            var to = Nav.Cell(trial.Path[waypoint]);
            if (Math.Abs(from.x - to.x) + Math.Abs(from.y - to.y) != 1) return;
            Routes(cur.Role).ObserveEdge(turn.Layout, turn.Role.ToString(), EdgeKey(from, to), clear);
        }
        PathTrial ChooseWalk(HashSet<Vector2Int> goals, bool order, List<Vector3> baseline)
        {
            var trial = new PathTrial { Path = baseline, Start = Nav.Cell(MyPos) };
            if (baseline == null || baseline.Count == 0 || cur == null || !historyDay
                || (cur.Role != BotRole.Cook && cur.Role != BotRole.Server)) return trial;
            activeRoutes.TryGetValue(cur, out var wrapper);
            if (wrapper != null && wrapper.Next > 0)
                goals = new HashSet<Vector2Int> { Nav.Cell(baseline[baseline.Count - 1]) };
            var candidates = new List<List<Vector3>> { baseline };
            // Four standing sides and two interior exclusions bound search work per replan.
            foreach (var goal in goals.OrderBy(c => c.x).ThenBy(c => c.y).Take(4))
            {
                var path = GoPath(new HashSet<Vector2Int> { goal }, null, order);
                if (path != null) candidates.Add(path);
            }
            foreach (int index in new[] { baseline.Count / 3, baseline.Count * 2 / 3 }.Distinct())
            {
                var path = GoPath(goals, new HashSet<Vector2Int> { Nav.Cell(baseline[index]) }, order);
                if (path != null) candidates.Add(path);
            }
            var layout = RouteLayout(); var role = cur.Role.ToString(); var policy = Routes(cur.Role);
            bool waiter = cur.Role == BotRole.Server;
            var ranked = candidates.Where(p => p.Count > 0 && p.Count <= baseline.Count + 4 && p.Count <= 128)
                .GroupBy(WalkKey).Select(g => g.First())
                .Select(p => new { Path = p, Key = WalkKey(p), Cost = policy.Cost(layout, role, WalkKey(p), p.Count) + WalkEdgeDelay(p) })
                .OrderBy(p => waiter ? p.Path.Count : 0)
                .ThenBy(p => waiter ? RoutePolicy.Turns(new[] { trial.Start }.Concat(p.Path.Select(v => Nav.Cell(v))), (a,b) => a-b) : 0)
                .ThenBy(p => p.Cost).ThenBy(p => p.Path.Count).ToList();
            if (ranked.Count < 2) return trial;
            var best = ranked[0]; trial.Path = best.Path; trial.Key = best.Key; trial.Expected = best.Cost;
            trial.Alternative = ranked[1].Cost; trial.HasAlternative = true;
            trial.Turn = new RouteTurn { Agent = cur, Role = cur.Role, Day = routeDay, Pause = routePause,
                Steps = best.Path.Count, Started = Now, Layout = layout, Approach = best.Key, Expected = best.Cost,
                Alternative = trial.Alternative, HasAlternative = true };
            return trial;
        }
        void FinishWalk(PathTrial trial, bool reached = true)
        {
            var turn = trial == null ? null : trial.Turn;
            if (turn == null || turn.Ended) return;
            turn.Ended = true;
            if (!historyDay || Time.IsPaused || turn.Pause != routePause || turn.Day != routeDay || cur != turn.Agent
                || cur.RemoveMe || cur.Role != turn.Role || turn.Layout != RouteLayout()) return;
            var model = Routes(turn.Role); float seconds = Now - turn.Started;
            if (!model.Compare(turn.Layout, turn.Role.ToString(), trial.Key, turn.Steps, seconds, trial.Expected, trial.Alternative, reached)) return;
            // Wrapper turns own the single aggregate sample. Order walks have no wrapper.
            activeRoutes.TryGetValue(cur, out var activeRoute);
            if (activeRoute == null && reached)
                model.ObservePace(turn.Layout, turn.Role.ToString(), turn.Steps, seconds);
            if (activeRoute == null || !activeRoute.HasAlternative)
            {
                SetRouteSignal(turn, true, reached, seconds);
                if (activeRoute != null) activeRoute.PathSignal = true;
            }
        }
    }
}
