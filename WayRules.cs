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

        // Steps to the plate, -1 = no way there. The nearer waiter goes first, but not for ever.
        internal static bool WaiterFirst(int waiter, int helper, float waited) => waiter >= 0 && (helper < 0 || waiter <= helper) && waited < 4;

        // Seconds to give a walk of so many tiles, with some room for people in the way.
        internal static float WalkLimit(int steps) => Math.Min(20, 4 + .6f * Math.Max(0, steps - 3));

        // One walk to the bucket serves every stain of the round, so its time is shared by all that were cleaned.
        internal static float PerSpot(float seconds, int spots) => seconds / Math.Max(1, spots);
        // Seconds for a round: to the bucket, from stain to the nearest next one, and back.
        internal static float Round((float x, float z) start, (float x, float z) bucket, IEnumerable<(float x, float z)> spots, float speed = 3)
        {
            float Far((float x, float z) a, (float x, float z) b) => (float)Math.Sqrt((a.x - b.x) * (a.x - b.x) + (a.z - b.z) * (a.z - b.z));
            var left = new List<(float x, float z)>(spots); float way = Far(start, bucket); var at = bucket;
            while (left.Count > 0)
            {
                int near = 0; for (int i = 1; i < left.Count; i++) if (Far(at, left[i]) < Far(at, left[near])) near = i;
                way += Far(at, left[near]); at = left[near]; left.RemoveAt(near);
            }
            return (way + Far(at, bucket)) / speed;
        }

        // Work often takes half as long again as estimated, and somebody can stand in the way.
        internal static bool TakeOff(float burnsIn, float away) => burnsIn < 1.5f * Math.Max(0, away) + 4;
    }
}
