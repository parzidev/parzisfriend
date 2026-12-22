using System.Collections.Generic;
using System.Linq;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        // Only reuse a plated main whose existing ingredients all belong to this order.
        // Multiset subtraction preserves repeated sides and rejects another doneness/sauce.
        bool PartialSteakMatches(Order order, Entity item)
        {
            if (order.ItemId != -1034349623 || ItemId(item) != order.ItemId) return false;
            var present = FrozenComponents(item);
            if (!present.Contains(793377380) || !present.Any(MeatDecision.Steak)) return false;
            var remaining = MealMatch.Required(order.Comps, order.ExtraId, order.Sides);
            foreach (int id in present) if (!remaining.Remove(id)) return false;
            return remaining.Count > 0;
        }

        bool PartialSteakSource(Appl a, Order order) => a.HasHolder && !a.IsTable && !a.IsProvider
            && !a.IsBin && !ServerBuffet(a) && !IsReturnCounter(a) && !OnFire(a.E)
            && !Reserved.Contains(a.E) && !PlatingBlocked(a.E) && !PlatingBusy(a.E)
            && !ClaimedByOther(MealStockClaim(a.E)) && !ClaimedByOther(MealStockClaim(HeldBy(a.E)))
            && Reachable(a) && PartialSteakMatches(order, HeldBy(a.E));

        bool TryPartialSteakOrder(Order order, out Node result)
        {
            result = null;
            var source = Appls.Where(a => PartialSteakSource(a, order))
                .OrderByDescending(a => FrozenComponents(HeldBy(a.E)).Count)
                .ThenBy(a => CookWalkSteps(a)).FirstOrDefault();
            if (source == null) return false;
            var remaining = MealMatch.Required(order.Comps, order.ExtraId, order.Sides);
            foreach (int id in FrozenComponents(HeldBy(source.E))) remaining.Remove(id);
            var root = new Node { Kind = NK.Compose, Item = order.ItemId, Cost = 1 };
            root.Parts.Add(new Node { Kind = NK.Pickup, Item = order.ItemId, Holder = source.E, Cost = 1 });
            // Side and sauce trees have their own ingredient choices. Never make the
            // ordered main again when the missing portion is temporarily unavailable.
            var previous = orderWanted;
            Reserved.Add(source.E);
            try
            {
                orderWanted = null;
                foreach (int id in remaining)
                {
                    solved = false;
                    var part = Clone(Plan(id, new HashSet<int>(), 0));
                    if (part == null) return true;
                    root.Parts.Add(part);
                    root.Cost += part.Cost + 2;
                }
                result = root;
                return true;
            }
            finally { Reserved.Remove(source.E); orderWanted = previous; solved = false; }
        }
    }
}
