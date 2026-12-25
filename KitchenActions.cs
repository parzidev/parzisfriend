using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        bool DirectIngredient(Node comp)
        {
            return comp != null && comp.Kind == NK.Fetch && EntityManager.Exists(comp.Provider)
                && EntityManager.HasComponent<CItemProvider>(comp.Provider)
                && EntityManager.GetComponentData<CItemProvider>(comp.Provider).DirectInsertionOnly;
        }

        IEnumerable<int> AddDirectIngredient(Node comp)
        {
            R = false;
            if (!DirectIngredient(comp) || MyHeld() == Entity.Null) yield break;
            var vessel = MyHeld();
            var before = FrozenComponents(vessel);
            var expected = new List<int>(before) { comp.Item };
            foreach (var x in CookGo(comp.Provider)) yield return x;
            if (!R) yield break;
            var p = EntityManager.GetComponentData<CItemProvider>(comp.Provider);
            if (!p.DirectInsertionOnly || p.ProvidedItem != comp.Item || !Stocked(p)) { R = false; yield break; }
            // TakeFromProvider permits direct insertion into the interactor's held item.
            // Grab's hand-change flag alone cannot prove that a merge was correct.
            foreach (var x in Grab(comp.Provider)) yield return x;
            // Sinks can place the vessel on their holder before water is inserted.
            // Filling is an Act interaction; a successful placement is not a filled recipe.
            if (comp.Item == BroccoliPolicy.Water && MyHeld() == Entity.Null
                && HeldBy(comp.Provider) == vessel)
            {
                bool added = Reserved.Add(comp.Provider);
                try
                {
                    foreach (var x in Work(comp.Provider,
                        () => FrozenRecipe.Same(FrozenComponents(HeldBy(comp.Provider)), expected), 4f)) yield return x;
                    if (!FrozenRecipe.Same(FrozenComponents(HeldBy(comp.Provider)), expected)) { R = false; yield break; }
                    foreach (var x in TakeFrom(comp.Provider, 0)) yield return x;
                }
                finally { if (added) Reserved.Remove(comp.Provider); }
            }
            R = MyHeld() != Entity.Null && FrozenRecipe.Same(FrozenComponents(MyHeld()), expected);
        }

        IEnumerable<int> DrainPasta(Node n, int depth)
        {
            R = false;
            if (n.Item != -748726515 || n.Child == null || n.Child.Item != -1514413821) yield break;
            Snapshot();
            // The sink is only needed for the last two seconds; it stays free for dishes while the pasta boils.
            foreach (var x in ExecHand(n.Child, depth + 1)) yield return x;
            if (!R || ItemId(MyHeld()) != -1514413821) { R = false; yield break; }
            Appl sink = null; float waiting = Now;
            while (true)
            {
                Snapshot();
                sink = Appls.Where(a => a.IsSink && HeldBy(a.E) == Entity.Null && !Reserved.Contains(a.E) && Reachable(a))
                    .OrderBy(CookPickupCost).FirstOrDefault();
                if (sink != null || Now - waiting > 8f) break;
                Status = "Waiting for the sink"; body.MoveWorld = UnityEngine.Vector2.zero;
                foreach (var x in Pause(.1f)) yield return x;
            }
            SinkWaited(Now - waiting);
            if (sink == null) { R = false; yield break; }
            Reserved.Add(sink.E);
            try
            {
                if (HeldBy(sink.E) != Entity.Null) { R = false; yield break; }
                // Act uses the sink disposal operation while retaining the drained pot.
                foreach (var x in Work(sink.E, () => ItemId(MyHeld()) == n.Item, 2f)) yield return x;
                if (ItemId(MyHeld()) == -1514413821 && HeldBy(sink.E) == Entity.Null)
                    foreach (var x in Grab(sink.E)) yield return x;
                if (MyHeld() == Entity.Null && HeldIdOf(sink.E) == n.Item)
                    foreach (var x in TakeFrom(sink.E, n.Item)) yield return x;
                R = ItemId(MyHeld()) == n.Item;
            }
            finally { Reserved.Remove(sink.E); }
        }

        IEnumerable<int> BrewTea(Node n, int depth)
        {
            R = false;
            if (n.Item != -908710218 || n.Child == null || n.Child.Item != 707327422) yield break;
            Snapshot();
            var counter = BestStash(NodePositions(n));
            if (counter == Entity.Null) yield break;
            Reserved.Add(counter);
            try
            {
                foreach (var x in ExecHand(n.Child, depth + 1)) yield return x;
                if (!R || ItemId(MyHeld()) != 707327422 || HeldBy(counter) != Entity.Null) { R = false; yield break; }
                foreach (var x in PutOn(counter)) yield return x;
                if (!R) yield break;
                // Steeping is passive; countertop registration has zero work speed.
                foreach (var x in WaitFor(() => HeldIdOf(counter) == n.Item || HeldBy(counter) == Entity.Null, 14f)) yield return x;
                if (HeldIdOf(counter) != n.Item) { R = false; yield break; }
                foreach (var x in TakeFrom(counter, n.Item)) yield return x;
                R = R && ItemId(MyHeld()) == n.Item;
            }
            finally { Reserved.Remove(counter); }
        }

        IEnumerable<int> BrewCoffee(Node n, int depth)
        {
            R = false;
            if (n.Item != -1293050650 || MyHeld() != Entity.Null) yield break;
            Snapshot();
            var machine = Appls.Where(a => a.HasHolder && a.Def != null && !Reserved.Contains(a.E) && Reachable(a)
                && (a.Def.Processes != null && a.Def.Processes.Any(p => p.Process != null && p.Process.ID == -1316622579 && p.IsAutomatic))
                && (a.HeldId == n.Item || a.Held == Entity.Null || a.HeldId == 364023067))
                .OrderBy(a => a.HeldId == n.Item ? 0 : 1).ThenBy(CookPickupCost).FirstOrDefault();
            if (machine == null) yield break;
            Reserved.Add(machine.E);
            try
            {
                if (HeldIdOf(machine.E) == n.Item)
                { foreach (var x in TakeFrom(machine.E, n.Item)) yield return x; yield break; }
                if (HeldBy(machine.E) == Entity.Null)
                {
                    if (n.Child == null || n.Child.Item != 364023067) { R = false; yield break; }
                    foreach (var x in ExecHand(n.Child, depth + 1)) yield return x;
                    if (!R || ItemId(MyHeld()) != 364023067 || HeldBy(machine.E) != Entity.Null) { R = false; yield break; }
                    foreach (var x in PutOn(machine.E)) yield return x;
                    if (!R) yield break;
                }
                foreach (var x in WaitFor(() => HeldIdOf(machine.E) == n.Item || HeldBy(machine.E) == Entity.Null, 6f)) yield return x;
                if (HeldIdOf(machine.E) != n.Item) { R = false; yield break; }
                foreach (var x in TakeFrom(machine.E, n.Item)) yield return x;
                R = R && ItemId(MyHeld()) == n.Item;
            }
            finally { Reserved.Remove(machine.E); }
        }
    }
}
