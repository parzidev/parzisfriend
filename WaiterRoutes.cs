using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        List<Vector3> WaiterPath(Appl target, Vector3 from) => target == null ? null
            : nav.ServicePath(from, ServiceCells(target.E, target.Pos),
                ServerWashNavigation, MovementTraffic());

        int WaiterOnward(Appl source, IEnumerable<Appl> destinations)
        {
            var first = WaiterPath(source, MyPos);
            if (first == null) return -1;
            var start = first.Count == 0 ? MyPos : first[first.Count - 1];
            int best = int.MaxValue;
            foreach (var destination in destinations)
            {
                var path = WaiterPath(destination, start);
                if (path != null && path.Count < best) best = path.Count;
            }
            return best == int.MaxValue ? -1 : best;
        }

        IEnumerable<Appl> WaiterRank(IEnumerable<Appl> choices)
        {
            // Use the waiter's measured approach delays, but route the washer
            // through its own legal cells. Its trips must not train the waiter.
            if (IsLearningDishwasher && !ReliefServing)
            {
                var layout = RouteLayout();
                return choices.Select(a => new { Target = a, Steps = CookWalkSteps(a) })
                    .Where(x => x.Steps >= 0)
                    .OrderBy(x => waiterRoutes.Cost(layout, nameof(BotRole.Server), RouteApproach(x.Target), x.Steps))
                    .Select(x => x.Target).ToList();
            }
            if (!IsServer && !ReliefServing) return choices;
            return choices.Select(a => new { Target = a, Path = WaiterPath(a, MyPos) })
                .Where(a => a.Path != null).Select(a => new { a.Target, Steps = a.Path.Count, Cost = RouteCost(a.Target, a.Path.Count, 0) })
                .OrderBy(a => a.Steps).ThenBy(a => a.Cost).Select(a => a.Target).ToList();
        }

        IEnumerable<int> WaiterGo(Appl target, int nextSteps = 0, System.Func<IEnumerable<Appl>> alternatives = null, IEnumerable<Appl> destinations = null)
        {
            if (target == null) { R = false; yield break; }
            var path = IsServer || ReliefServing ? WaiterPath(target, MyPos) : null;
            if ((IsServer || ReliefServing) && path == null) { R = false; yield break; }
            if (IsServer && alternatives != null)
            {
                if (destinations != null) nextSteps = WaiterOnward(target, destinations);
                var other = alternatives().Where(a => a.E != target.E)
                    .Select(a => new { Target = a, Path = WaiterPath(a, MyPos), Next = destinations == null ? 0 : WaiterOnward(a, destinations) })
                    .Where(a => a.Path != null && a.Next >= 0)
                    .OrderBy(a => a.Path.Count + a.Next).ThenBy(a => RouteCost(a.Target, a.Path.Count, a.Next)).FirstOrDefault();
                if (other != null && nextSteps >= 0)
                    NoteRouteAlternative(target, path.Count, nextSteps, other.Target, other.Path.Count, other.Next);
            }
            var turn = IsServer ? BeginRoute(target, path.Count, nextSteps) : null;
            foreach (var step in Go(target.E)) yield return step;
            EndRoute(turn, R);
        }
    }
}
