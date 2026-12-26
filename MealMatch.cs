using System;
using System.Collections.Generic;
using System.Linq;

namespace ChefBot
{
    // Keep the last missed counter as a fallback when there is no other plate.
    internal static class PutDown
    {
        // The nearest spot this bot can really walk to. steps < 0 = no way there. A spot that failed is not chosen again.
        internal static T Next<T>(IEnumerable<T> spots, System.Func<T, int> steps, ICollection<T> tried)
            => spots.Where(s => !tried.Contains(s)).Select(s => new { Spot = s, Steps = steps(s) }).Where(s => s.Steps >= 0)
                .OrderBy(s => s.Steps).Select(s => s.Spot).FirstOrDefault();
        // A neighbour's item came along: something else is in the hand and it did not come from where we reached for.
        internal static bool Mistaken<T>(T held, T wanted, T from, T reached, T none) where T : System.IEquatable<T>
            => !held.Equals(none) && !held.Equals(wanted) && !from.Equals(none) && !from.Equals(reached);
    }

    internal sealed class PickupRetry<T>
    {
        readonly Dictionary<int, (T source, float until)> recent = new Dictionary<int, (T, float)>();
        public static bool CanPress(bool empty, bool samePlate, bool correctTarget, bool clear)
            => empty && samePlate && correctTarget && clear;
        public void Miss(int waiter, T source, float now) => recent[waiter] = (source, now + 6f);
        public bool Defer(int waiter, T source, float now) =>
            recent.TryGetValue(waiter, out var miss) && now < miss.until
            && EqualityComparer<T>.Default.Equals(source, miss.source);
        public IEnumerable<T> Rank(int waiter, IEnumerable<T> byCost, HashSet<T> tried, float now) =>
            byCost.Where(x => !tried.Contains(x)).OrderBy(x => Defer(waiter, x, now));
    }

    // Item lists are multisets: two identical scoops are two ingredients.
    public static class MealMatch
    {
        internal static bool CanRecover(bool sameGroup, bool exactRecipe, bool servingSpace, int needed, int committed)
            => sameGroup && exactRecipe && servingSpace && needed > committed;

        internal static bool CanRetrySection(int attempted, bool samePlate, bool liveOrder)
            => attempted < 2 && samePlate && liveOrder;

        public static bool SameOrder<TGroup>(TGroup leftGroup, int leftItem, int leftExtra,
            IEnumerable<int> leftComponents, IEnumerable<int> leftSides,
            TGroup rightGroup, int rightItem, int rightExtra,
            IEnumerable<int> rightComponents, IEnumerable<int> rightSides)
            => EqualityComparer<TGroup>.Default.Equals(leftGroup, rightGroup)
                && leftItem == rightItem && leftExtra == rightExtra
                && Same(leftComponents, rightComponents) && Same(leftSides, rightSides);

        public static List<int> SeatSides<T>(IEnumerable<T> waiting, int member,
            Func<T, int> memberIndex, Func<T, bool> isSide, Func<T, bool> satisfied, Func<T, int> itemId)
            => waiting.Where(entry => memberIndex(entry) == member && isSide(entry) && !satisfied(entry))
                .Select(itemId).Where(id => id != 0).ToList();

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
