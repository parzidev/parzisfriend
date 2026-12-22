using System.Collections.Generic;
using System.Linq;

namespace ChefBot
{
    public static class MushroomPolicy
    {
        public const int Pot = -486398094, Raw = -201067776, Water = 1657174953;
        public const int RawBroth = 1370203151, CookedBroth = -69847810, RawSauce = -2105805937, CookedPot = 65943925, Serving = -1217105161;
        public static bool Resumable(int id, IEnumerable<int> components)
        {
            var parts = components.ToList();
            return id == RawBroth && parts.Count > 0 && parts.Distinct().Count() == parts.Count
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
