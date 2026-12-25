using System;
using System.Collections.Generic;

namespace ChefBot
{
    // Where to go when somebody has to get through, on any kitchen layout.
    internal static class WayRules
    {
        // The nearest tile off the route, as steps from start. Null = the only way out leads past whoever is asking.
        internal static List<(int x, int z)> Exit((int x, int z) start, ICollection<(int x, int z)> route,
            Func<(int x, int z), (int x, int z), bool> canStep, Func<(int x, int z), bool> taken, int reach = 6)
        {
            var from = new Dictionary<(int x, int z), (int x, int z)> { [start] = start };
            var queue = new Queue<((int x, int z) cell, int steps)>(); queue.Enqueue((start, 0));
            while (queue.Count > 0)
            {
                var (cell, steps) = queue.Dequeue();
                if (cell != start && !route.Contains(cell))
                {
                    var path = new List<(int x, int z)>();
                    for (var c = cell; c != start; c = from[c]) path.Add(c);
                    path.Reverse(); return path;
                }
                if (steps >= reach) continue;
                foreach (var next in new[] { (cell.x, cell.z - 1), (cell.x, cell.z + 1), (cell.x - 1, cell.z), (cell.x + 1, cell.z) })
                    if (!from.ContainsKey(next) && !taken(next) && canStep(cell, next)) { from[next] = cell; queue.Enqueue((next, steps + 1)); }
            }
            return null;
        }
        // Two in one aisle. The options are always the same three; which one is quickest is measured.
        // yield = the other one leaves, wait = stand clear until it is gone by itself, other = do something else instead.
        internal static string[] Ways(bool otherCanLeave, bool elsewhere)
        {
            var ways = new List<string>(); if (otherCanLeave) ways.Add("yield"); ways.Add("wait"); if (elsewhere) ways.Add("other");
            return ways.ToArray();
        }
        internal static double Guess(string way) => way == "yield" ? 2 : way == "wait" ? 4 : 7;
        internal static string Context(string who, bool loaded, bool otherWorks) => "aisle:" + who + ":" + (loaded ? "loaded" : "empty") + ":" + (otherWorks ? "busy" : "idle");
        // What a try cost the team: the time of the one who wanted through, and half of what the other one lost.
        internal static float Cost(float mine, float others) => Math.Max(0, mine) + .5f * Math.Max(0, others);

        // Food done on the hob that the next job only uses later: take it off now, or trust to be back in time.
        internal static readonly string[] HotWays = { "off", "go" };
        internal static string HotContext(float burnsIn, float back) => "hot:" + (burnsIn - back < -1 ? "late" : burnsIn - back < 2 ? "close" : "early");
        internal static double[] HotGuess(float burnsIn, float back) => new double[] { 3, burnsIn - back < -1 ? 20 : burnsIn - back < 2 ? 5 : 0 };
    }
}
