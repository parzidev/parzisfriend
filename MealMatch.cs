using System.Collections.Generic;
using System.Linq;

namespace ChefBot
{
    // Item lists are multisets: two identical scoops are two ingredients.
    public static class MealMatch
    {
        public static List<int> Required(IEnumerable<int> components, int extra, IEnumerable<int> sides)
        {
            var result = (components ?? Enumerable.Empty<int>()).Where(x => x != 0).ToList();
            if (extra != 0 && !result.Contains(extra)) result.Add(extra);
            result.AddRange((sides ?? Enumerable.Empty<int>()).Where(x => x != 0));
            return result;
        }

        public static bool Same(IEnumerable<int> left, IEnumerable<int> right) =>
            (left ?? Enumerable.Empty<int>()).Where(x => x != 0).OrderBy(x => x)
                .SequenceEqual((right ?? Enumerable.Empty<int>()).Where(x => x != 0).OrderBy(x => x));
    }
}
