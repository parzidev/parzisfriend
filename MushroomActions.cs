using System.Collections.Generic;
using System.Linq;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        IEnumerable<int> MakeMushroomBroth(Node n, int depth)
        {
            R = false;
            if (MyHeld() != Entity.Null) yield break;
            Snapshot();
            var existing = Appls.Where(a => !a.IsTable && !a.IsBin && !Reserved.Contains(a.E)
                && !agents.Any(agent => agent != cur && agent.Reserved.Contains(a.E))
                && MushroomPolicy.Resumable(a.HeldId, FrozenComponents(a.Held)) && Reachable(a))
                .OrderByDescending(a => FrozenComponents(a.Held).Count).ThenBy(CookPickupCost).FirstOrDefault();
            if (existing != null)
            {
                foreach (var x in TakeFrom(existing.E, MushroomPolicy.RawBroth)) yield return x;
            }
            else
            {
                var pot = n.Parts.FirstOrDefault(p => p.Item == MushroomPolicy.Pot);
                if (pot == null) yield break;
                foreach (var x in ExecHand(pot, depth + 1)) yield return x;
            }
            if (!R) yield break;
            foreach (var part in n.Parts.Where(p => p.Item != MushroomPolicy.Pot))
            {
                if (FrozenComponents(MyHeld()).Contains(part.Item)) continue;
                if (DirectIngredient(part))
                {
                    foreach (var x in AddDirectIngredient(part)) yield return x;
                    if (!R) yield break;
                    continue;
                }
                var before = FrozenComponents(MyHeld());
                var expected = new List<int>(before) { part.Item };
                Snapshot();
                var counter = BestStash(NodePositions(n));
                if (counter == Entity.Null) { R = false; yield break; }
                Reserved.Add(counter);
                try
                {
                    foreach (var x in PutOn(counter)) yield return x;
                    if (!R) yield break;
                    foreach (var x in ExecHand(part, depth + 1)) yield return x;
                    if (!R) yield break;
                    foreach (var x in PutOn(counter)) yield return x;
                    if (!R || !FrozenRecipe.Same(FrozenComponents(HeldBy(counter)), expected)) { R = false; yield break; }
                    foreach (var x in TakeFrom(counter, MushroomPolicy.RawBroth)) yield return x;
                    if (!R) yield break;
                }
                finally { Reserved.Remove(counter); }
            }
            R = MushroomPolicy.Complete(ItemId(MyHeld()), FrozenComponents(MyHeld()));
        }

        IEnumerable<int> PortionMushroom(Entity source)
        {
            R = false;
            if (HeldIdOf(source) != MushroomPolicy.CookedPot || OnFire(source)
                || agents.Any(a => a != cur && a.Reserved.Contains(source))) yield break;
            var before = FrozenComponents(MyHeld());
            if (before.Contains(MushroomPolicy.Serving)) yield break;
            bool added = Reserved.Add(source);
            try
            {
                foreach (var step in Work(source,
                    () => MushroomPolicy.PortionMatches(before, FrozenComponents(MyHeld()))
                        || HeldIdOf(source) != MushroomPolicy.CookedPot, 5f)) yield return step;
                R = MushroomPolicy.PortionMatches(before, FrozenComponents(MyHeld()));
            }
            finally { if (added) Reserved.Remove(source); }
        }
    }
}
