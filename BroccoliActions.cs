using System.Collections.Generic;
using System.Linq;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        IEnumerable<int> MakeBroccoliPot(Node n, int depth)
        {
            R = false;
            if (MyHeld() != Entity.Null) yield break;
            Snapshot();
            var existing = Appls.Where(a => !a.IsTable && !a.IsBin && !Reserved.Contains(a.E)
                && !agents.Any(agent => agent != cur && agent.Reserved.Contains(a.E))
                && BroccoliPolicy.Resumable(a.HeldId, FrozenComponents(a.Held)) && Reachable(a))
                .OrderByDescending(a => FrozenComponents(a.Held).Count).ThenBy(CookPickupCost).FirstOrDefault();
            if (existing != null)
            {
                foreach (var x in TakeFrom(existing.E, BroccoliPolicy.RawPot)) yield return x;
            }
            else
            {
                var pot = n.Parts.FirstOrDefault(p => p.Item == BroccoliPolicy.Pot);
                if (pot == null) yield break;
                foreach (var x in ExecHand(pot, depth + 1)) yield return x;
            }
            if (!R) yield break;
            foreach (var part in n.Parts.Where(p => p.Item != BroccoliPolicy.Pot))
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
                    foreach (var x in TakeFrom(counter, BroccoliPolicy.RawPot)) yield return x;
                    if (!R) yield break;
                }
                finally { Reserved.Remove(counter); }
            }
            R = BroccoliPolicy.Complete(ItemId(MyHeld()), FrozenComponents(MyHeld()));
        }

        // Both an empty hand and a held meal receive a portion through Act.
        IEnumerable<int> PortionBroccoli(Entity source)
        {
            R = false;
            if (HeldIdOf(source) != BroccoliPolicy.CookedPot
                || agents.Any(a => a != cur && a.Reserved.Contains(source))) yield break;
            var before = FrozenComponents(MyHeld());
            if (before.Contains(BroccoliPolicy.Serving)) yield break;
            bool added = Reserved.Add(source);
            try
            {
                foreach (var step in Work(source,
                    () => BroccoliPolicy.PortionMatches(before, FrozenComponents(MyHeld()))
                        || HeldIdOf(source) != BroccoliPolicy.CookedPot, 5f)) yield return step;
                R = BroccoliPolicy.PortionMatches(before, FrozenComponents(MyHeld()));
            }
            finally { if (added) Reserved.Remove(source); }
        }
    }
}
