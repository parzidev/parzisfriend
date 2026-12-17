using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        List<int> FrozenComponents(Entity e)
        {
            var result = new List<int>();
            if (e == Entity.Null || !EntityManager.Exists(e) || !EntityManager.HasComponent<CItem>(e)) return result;
            var item = EntityManager.GetComponentData<CItem>(e);
            if (item.Items.IsNonGroup) result.Add(item.ID);
            else for (int i = 0; i < item.Items.Count; i++) if (item.Items[i] != 0) result.Add(item.Items[i]);
            return result;
        }

        bool TryFrozenOrder(Order o, out Node frozen)
        {
            frozen = null;
            if (!FrozenRecipe.IsFrozen(o.ItemId)) return false;
            if ((o.Sides != null && o.Sides.Count != 0) || !FrozenRecipe.TryParts(o.ItemId, o.Comps, o.ExtraId, out var parts)) return true;
            foreach (var a in Appls)
                if (!a.IsTable && !a.IsBin && !Reserved.Contains(a.E) && a.HeldId == o.ItemId && Reachable(a) && FrozenRecipe.Same(FrozenComponents(a.Held), parts))
                { frozen = new Node { Kind = NK.Pickup, Item = o.ItemId, Holder = a.E, Cost = 1 }; return true; }
            var root = new Node { Kind = NK.Frozen, Item = o.ItemId };
            foreach (int id in parts)
            {
                // Current provider selection is deliberately read again during execution.
                var provider = Appls.FirstOrDefault(a => a.IsProvider && Reachable(a) && EntityManager.HasComponent<CVariableProvider>(a.E)
                    && FrozenProvides(EntityManager.GetComponentData<CVariableProvider>(a.E), id));
                var part = provider != null ? new Node { Kind = NK.Fetch, Item = id, Provider = provider.E, Cost = 3 } : Plan(id, new HashSet<int>(), 0);
                if (part == null) return true;
                root.Parts.Add(part); root.Cost += part.Cost + 2;
            }
            frozen = root; return true;
        }

        bool FrozenProvides(CVariableProvider p, int id) => p.Provide1 == id || p.Provide2 == id || p.Provide3 == id;

        IEnumerable<int> FrozenPart(Node part, int depth)
        {
            if (part.Kind != NK.Fetch || !EntityManager.Exists(part.Provider) || !EntityManager.HasComponent<CVariableProvider>(part.Provider))
            { foreach (var x in ExecHand(part, depth + 1)) yield return x; yield break; }
            R = false;
            foreach (var x in Go(part.Provider)) yield return x;
            if (!R) yield break;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (!EntityManager.Exists(part.Provider)) { R = false; yield break; }
                var p = EntityManager.GetComponentData<CVariableProvider>(part.Provider);
                var supply = EntityManager.GetComponentData<CItemProvider>(part.Provider);
                if (p.Provide == part.Item && supply.ProvidedItem == part.Item && supply.HasAvailableItems())
                {
                    foreach (var x in TakeFrom(part.Provider, part.Item)) yield return x;
                    R = R && ItemId(MyHeld()) == part.Item;
                    yield break;
                }
                int before = p.Current;
                foreach (var x in Work(part.Provider, () => EntityManager.Exists(part.Provider) && EntityManager.GetComponentData<CVariableProvider>(part.Provider).Current != before, 2f)) yield return x;
                bool changed = R;
                foreach (var x in Pause(0.15f)) yield return x;
                if (!changed) { R = false; yield break; }
            }
            R = false;
        }

        IEnumerable<int> MakeFrozenOrder(Node n, int depth)
        {
            R = false;
            if (MyHeld() != Entity.Null || n.Parts.Count < 2) yield break;
            Snapshot();
            var counter = BestStash(NodePositions(n));
            if (counter == Entity.Null) yield break;
            Reserved.Add(counter);
            try
            {
                var accumulated = new List<int>();
                for (int i = 0; i < n.Parts.Count; i++)
                {
                    foreach (var x in FrozenPart(n.Parts[i], depth)) yield return x;
                    if (!R) yield break;
                    // Each individual component is checked before it can touch the serving.
                    if (ItemId(MyHeld()) != n.Parts[i].Item) { R = false; yield break; }
                    foreach (var x in PutOn(counter)) yield return x;
                    if (!R) yield break;
                    accumulated.Add(n.Parts[i].Item);
                    if (!FrozenRecipe.Same(FrozenComponents(HeldBy(counter)), accumulated)) { R = false; yield break; }
                }
                foreach (var x in TakeFrom(counter, n.Item)) yield return x;
                R = R && ItemId(MyHeld()) == n.Item && FrozenRecipe.Same(FrozenComponents(MyHeld()), accumulated);
            }
            finally { Reserved.Remove(counter); }
        }
    }
}
