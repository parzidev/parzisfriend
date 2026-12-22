using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;

namespace ChefBot
{
    internal struct RouteSignal
    {
        public int Steps, NextSteps, Updates;
        public float Time, Seconds, ExpectedSeconds, AlternativeSeconds, ComparisonSeconds;
        public bool HasAlternative;
        public bool Active, Completed, Reached;
    }
    public partial class ChefBotSystem
    {
        readonly RoutePolicy waiterRoutes = new RoutePolicy(), chefRoutes = new RoutePolicy();
        RouteSignal waiterRoute, chefRoute;
        int routeDay, routePause;
        string routeLayout;
        void SampleRoutePause() { if (Time.IsPaused) routePause++; }
        static string WaiterRoutePath => Path.Combine(Dump.Dir, "waiter-routes-v1.bin");
        static string ChefRoutePath => Path.Combine(Dump.Dir, "chef-routes-v1.bin");
        sealed class RouteTurn
        {
            public BotAgent Agent;
            public int Day, Pause, Steps, Next;
            public float Started, Expected, Alternative, Onward;
            public bool HasAlternative, PathSignal;
            public string Layout, Approach;
            public BotRole Role;
            public bool Ended;
        }
        // Stable topology and appliance identity, excluding entities, food and customers.
        // Recomputed at decisions so furniture movement cannot contaminate another map.
        string RouteLayout()
        {
            if (routeLayout != null) return routeLayout;
            var text = new StringBuilder(nav.RouteTopology());
            foreach (var a in Appls.OrderBy(a => a.Pos.x).ThenBy(a => a.Pos.z).ThenBy(a => a.Id))
                text.Append(a.Id).Append('@').Append(Nav.Cell(a.Pos).x).Append(',').Append(Nav.Cell(a.Pos).y).Append(';');
            // SHA256 is deterministic across processes and avoids runtime string hash randomization.
            using (var hash = System.Security.Cryptography.SHA256.Create())
                return routeLayout = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(text.ToString()))).Replace("-", "");
        }
        string RouteApproach(Appl target)
        {
            var from = Nav.Cell(MyPos); var to = Nav.Cell(target.Pos);
            int dx = Math.Sign(from.x - to.x), dy = Math.Sign(from.y - to.y);
            return target.Id + ":" + to.x + "," + to.y + ":" + dx + "," + dy;
        }
        RoutePolicy Routes(BotRole role) => role == BotRole.Server ? waiterRoutes : chefRoutes;
        void ResetRouteDay() { routeDay++; routeLayout = null; waiterRoute = default; chefRoute = default; activeRoutes.Clear(); pendingAlternative = null; }
        float RouteCost(Appl target, int firstSteps, int nextSteps)
        {
            if (target == null || firstSteps < 0 || nextSteps < 0) return float.PositiveInfinity;
            if (cur == null || (cur.Role != BotRole.Server && cur.Role != BotRole.Cook)) return ((float)firstSteps + nextSteps) * .35f;
            return Routes(cur.Role).Cost(RouteLayout(), cur.Role.ToString(), RouteApproach(target), firstSteps, nextSteps);
        }
        readonly Dictionary<BotAgent, RouteTurn> activeRoutes = new Dictionary<BotAgent, RouteTurn>();
        RouteTurn BeginRoute(Appl target, int firstSteps, int nextSteps)
        {
            if (!historyDay || cur == null || cur.RemoveMe || target == null || firstSteps < 0 || nextSteps < 0
                || (cur.Role != BotRole.Server && cur.Role != BotRole.Cook)) return null;
            var turn = new RouteTurn { Agent = cur, Role = cur.Role, Day = routeDay, Pause = routePause, Steps = firstSteps,
                Next = nextSteps, Started = Now, Layout = RouteLayout(), Approach = RouteApproach(target) };
            turn.Expected = Routes(turn.Role).Cost(turn.Layout, turn.Role.ToString(), turn.Approach, firstSteps);
            if (pendingAlternative != null && pendingAlternative.Agent == cur && pendingAlternative.Target == target
                && pendingAlternative.Start == Nav.Cell(MyPos) && pendingAlternative.Frame == UnityEngine.Time.frameCount)
            { turn.HasAlternative = true; turn.Alternative = pendingAlternative.Cost; }
            pendingAlternative = null;
            turn.Onward = Routes(turn.Role).Cost(turn.Layout, turn.Role.ToString(), turn.Approach, 0, nextSteps);
            SetRouteSignal(turn, false, false, 0);
            activeRoutes[cur] = turn;
            return turn;
        }
        void EndRoute(RouteTurn turn, bool reached)
        {
            if (turn == null || turn.Ended) return;
            turn.Ended = true;
            if (activeRoutes.TryGetValue(turn.Agent, out var active) && active == turn) activeRoutes.Remove(turn.Agent);
            if (!historyDay || turn.Pause != routePause || Time.IsPaused || turn.Day != routeDay || cur != turn.Agent || cur.RemoveMe || cur.Role != turn.Role
                || turn.Layout != RouteLayout()) return;
            float seconds = Now - turn.Started;
            var model = Routes(turn.Role);
            bool updated = model.Observe(turn.Layout, turn.Role.ToString(), turn.Approach, turn.Steps, seconds, reached,
                turn.HasAlternative ? turn.Alternative : float.NaN, turn.Onward);
            var previous = turn.Role == BotRole.Server ? waiterRoute : chefRoute;
            if (turn.HasAlternative || (!turn.PathSignal && (!previous.HasAlternative || UnityEngine.Time.unscaledTime - previous.Time > 30f)))
                SetRouteSignal(turn, true, reached, seconds);
            if (updated && model.Updates % 20 == 0) SaveTraining(false);
        }
        void SetRouteSignal(RouteTurn turn, bool completed, bool reached, float seconds)
        {
            var signal = new RouteSignal { Active = true, Steps = turn.Steps, NextSteps = turn.Next,
                Updates = Routes(turn.Role).Updates, Time = UnityEngine.Time.unscaledTime, Seconds = Math.Max(0, seconds),
                ExpectedSeconds = turn.Expected, HasAlternative = turn.HasAlternative, AlternativeSeconds = turn.Alternative,
                ComparisonSeconds = completed ? seconds + turn.Onward : turn.Expected + turn.Onward, Completed = completed, Reached = reached };
            if (turn.Role == BotRole.Server) waiterRoute = signal; else chefRoute = signal;
        }
        string RouteSummary(string role, RouteSignal signal, RoutePolicy policy) =>
            "TRAINING_ROUTE role=" + role + " updates=" + policy.Updates + " steps=" + signal.Steps
            + " next_steps=" + signal.NextSteps + " expected_seconds=" + signal.ExpectedSeconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
            + " alternative_seconds=" + (signal.HasAlternative ? signal.AlternativeSeconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) : "none")
            + " comparison_seconds=" + signal.ComparisonSeconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
            + " actual_seconds=" + signal.Seconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
            + " completed=" + signal.Completed + " reached=" + signal.Reached + "\n";
    }
}
