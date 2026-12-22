using System.Collections.Generic;
using System.Linq;

namespace ChefBot
{
    public static class BroccoliPolicy
    {
        public const int Pot = -486398094, Raw = -1774883004, Water = 1657174953;
        public const int RawPot = 2141493703, CookedPot = 98665743, Serving = -1520921913;
        public static bool Resumable(int id, IEnumerable<int> components)
        {
            var parts = components.ToList();
            return id == RawPot && parts.Count > 0 && parts.Distinct().Count() == parts.Count
                && parts.Contains(Pot) && parts.All(p => p == Pot || p == Raw || p == Water);
        }
        public static bool PortionMatches(IEnumerable<int> before, IEnumerable<int> after)
        {
            var parts = before.ToList();
            if (parts.Contains(Serving)) return false;
            parts.Add(Serving);
            return parts.OrderBy(p => p).SequenceEqual(after.OrderBy(p => p));
        }
        public static bool Complete(int id, IEnumerable<int> components)
        {
            var parts = components.ToList();
            return Resumable(id, parts) && parts.Count == 3;
        }
    }
}
