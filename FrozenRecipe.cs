using System;
using System.Collections.Generic;
using System.Linq;

namespace ChefBot
{
    public static class FrozenRecipe
    {
        public const int Serving = -1307479546, Vanilla = 1570518340, Chocolate = 502129042, Strawberry = 186895094;
        public const int Affogato = -249136431, Coffee = -1293050650, Sundae = 1695786399, Giant = -1990180123, Glass = 1116040881;
        public static bool IsFrozen(int id) => id == Serving || id == Affogato || id == Sundae || id == Giant;
        public static bool IsScoop(int id) => id == Vanilla || id == Chocolate || id == Strawberry;
        public static bool TryParts(int id, IEnumerable<int> components, int extra, out List<int> parts)
        {
            parts = (components ?? Enumerable.Empty<int>()).Where(x => x != 0 && x != id).ToList();
            if (extra != 0 && !parts.Contains(extra)) parts.Add(extra);
            if (!IsFrozen(id)) return false;
            if (id == Affogato)
            {
                if (parts.Count == 0) parts.AddRange(new[] { Coffee, Vanilla });
                if (!Same(parts, new[] { Coffee, Vanilla })) return false;
                parts = new List<int> { Coffee, Vanilla }; return true;
            }
            if (id == Serving) return parts.Count >= 2 && parts.Count <= 3 && parts.All(IsScoop);
            if (!parts.Contains(Glass)) parts.Insert(0, Glass);
            int scoops = parts.Count(IsScoop);
            if (scoops < 2 || scoops > (id == Giant ? 6 : 4) || parts.Count(x => x == Glass) != 1) return false;
            if (parts.Any(x => x != Glass && !IsScoop(x) && x != 118692718 && x != -1927341553 && x != -2100850612 && x != -2056677123)) return false;
            if (parts.Count(x => x == 118692718 || x == -1927341553) > 1 || parts.Count(x => x == -2100850612 || x == -2056677123) > (id == Giant ? 2 : 1)) return false;
            // Container, ordered scoops (including repeats), then the requested extras.
            parts = new[] { Glass }.Concat(parts.Where(IsScoop)).Concat(parts.Where(x => x != Glass && !IsScoop(x))).ToList();
            return true;
        }
        public static bool Same(IEnumerable<int> a, IEnumerable<int> b) => a.Where(x => x != 0).OrderBy(x => x).SequenceEqual(b.Where(x => x != 0).OrderBy(x => x));
    }
}
