using System;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        // Only called for completed trays. A newly merged group can precede its split component.
        int TacoPortions(Entity item)
        {
            if (item == Entity.Null || !EntityManager.Exists(item)) return 0;
            if (!EntityManager.HasComponent<CSplittableItem>(item)) return TacoPrep.PortionsPerTray;
            var split = EntityManager.GetComponentData<CSplittableItem>(item);
            return Math.Max(0, Math.Min(TacoPrep.PortionsPerTray, split.RemainingCount));
        }
    }
}
