using System;
using System.Collections.Generic;

namespace ChefBot
{
    // How the game hands out a portion, for every dish. Holding Act takes one portion; Grab lifts the
    // whole pot unless the dish itself allows its portion to be poured straight onto a held plate.
    internal static class PortionRule
    {
        internal static bool UseAct(bool emptyHand, bool mergesOnGrab, bool actBlocked) => !actBlocked && (emptyHand || !mergesOnGrab);
        // An empty hand must end with the portion itself. A held plate must have changed, and never into the pot.
        internal static bool Taken(int before, int after, bool contentsChanged, int parent, int portion)
            => before == 0 ? after == portion : after != 0 && after != parent && (after != before || contentsChanged);
        // What to prepare first: long work for a dish that is likely to be ordered.
        internal static List<int> Order(IList<int> dish, IList<float> seconds, Func<int, double> chance)
        {
            var value = new Dictionary<int, double>(); var first = new Dictionary<int, int>(); var result = new List<int>();
            for (int i = 0; i < dish.Count; i++)
            {
                double v = chance(dish[i]) * Math.Max(0, seconds[i]);
                if (!first.ContainsKey(dish[i])) { first[dish[i]] = i; value[dish[i]] = v; }
                else value[dish[i]] = Math.Max(value[dish[i]], v);
                result.Add(i);
            }
            result.Sort((a, b) =>
            {
                int c = value[dish[b]].CompareTo(value[dish[a]]);
                if (c == 0) c = first[dish[a]].CompareTo(first[dish[b]]);
                return c != 0 ? c : a.CompareTo(b);
            });
            return result;
        }
    }
}
