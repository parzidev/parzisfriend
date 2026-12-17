using System.Collections.Generic;
using System.Linq;
using Kitchen;
using KitchenData;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        List<int> TacoComponents(Entity item)
        {
            var result = new List<int>();
            if (item == Entity.Null || !EntityManager.Exists(item) || !EntityManager.HasComponent<CItem>(item)) return result;
            var components = EntityManager.GetComponentData<CItem>(item).Items;
            for (int i = 0; i < components.Count; i++) result.Add(components[i]);
            return result;
        }

        List<Order> TacoServiceOrders()
        {
            var em = EntityManager;
            var visible = PendingOrders().Where(o => o.ItemId == TacoPrep.Individual).ToList();
            var result = new List<Order>();
            using (var q = em.CreateEntityQuery(typeof(CWaitingForItem), typeof(CAssignedTable), typeof(CHasItemCollectionIndicator)))
            using (var groups = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach (var group in groups)
                {
                    var indicator = em.GetComponentData<CHasItemCollectionIndicator>(group).Indicator;
                    foreach (var order in visible.Where(o => o.Group == indicator || o.Group == group))
                    {
                        if (!HasWaitingTaco(group, TacoPrep.WantsCheese(order.Comps, order.ExtraId))) continue;
                        var mapped = order;
                        mapped.Group = group;
                        result.Add(mapped);
                    }
                }
            return result.OrderBy(o => em.HasComponent<CPatience>(o.Group) ? em.GetComponentData<CPatience>(o.Group).StartTime : float.MaxValue)
                .ThenBy(o => o.Group.Index).ToList();
        }

        bool HasWaitingTaco(Entity group, bool cheese)
        {
            var buf = EntityManager.GetBuffer<CWaitingForItem>(group);
            for (int i = 0; i < buf.Length; i++)
                if (!buf[i].Satisfied && !buf[i].IsSide && buf[i].ItemID == TacoPrep.Individual
                    && TacoPrep.WantsCheese(TacoComponents(buf[i].Item), buf[i].Extra) == cheese) return true;
            return false;
        }

        bool TacoTableFor(Appl table, Entity group)
        {
            if (!table.IsTable || !EntityManager.HasComponent<CAssignedTable>(group)) return false;
            var assigned = EntityManager.GetComponentData<CAssignedTable>(group).Table;
            if (table.E == assigned) return true;
            if (EntityManager.HasComponent<CPartOfTableSet>(assigned))
                assigned = EntityManager.GetComponentData<CPartOfTableSet>(assigned).TableSet;
            return EntityManager.HasComponent<CPartOfTableSet>(table.E)
                && EntityManager.GetComponentData<CPartOfTableSet>(table.E).TableSet == assigned;
        }

        bool TacoTableNeeded(Appl table, bool cheese)
        {
            // Protect food even when the order indicator is temporarily hidden.
            using (var q = EntityManager.CreateEntityQuery(typeof(CAssignedTable), typeof(CWaitingForItem)))
            using (var groups = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach (var group in groups)
                    if (TacoTableFor(table, group) && HasWaitingTaco(group, cheese)) return true;
            return false;
        }

        Entity TacoDestination(string name, bool cheese, out bool configured)
        {
            var marked = BestOutput(name, new[] { MyPos }, out configured);
            if (configured) return marked;
            var orders = TacoServiceOrders().Where(o => TacoPrep.WantsCheese(o.Comps, o.ExtraId) == cheese).ToList();
            var buffet = EmptyTacoBuffet();
            int groups = orders.Select(o => o.Group).Distinct().Count();
            if (TacoPrep.PreferBuffet(groups, buffet != Entity.Null)) return buffet;
            foreach (var order in orders)
            {
                // Resolve the table set, rather than comparing its centre to a seat on a large table.
                if (Appls.Any(a => TacoTableFor(a, order.Group) && TacoPrep.MatchesVariant(a.HeldId, TacoComponents(a.Held), cheese))) continue;
                var table = Appls.Where(a => TacoTableFor(a, order.Group) && a.HasHolder && a.Held == Entity.Null
                    && !Reserved.Contains(a.E) && Reachable(a)).OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
                if (table != null) return table.E;
            }
            return groups == 0 ? buffet : Entity.Null;
        }

        Entity EmptyTacoBuffet()
        {
            var buffet = Appls.Where(a => a.Id == TacoPrep.Buffet && a.HasHolder && a.Held == Entity.Null && !Reserved.Contains(a.E) && Reachable(a))
                .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
            return buffet != null ? buffet.E : Entity.Null;
        }

        Entity FreeTacoCounter()
        {
            var counter = Appls.Where(a => IsStash(a) && !EntityManager.HasComponent<CProvidesBuffet>(a.E)
                && a.Held == Entity.Null && !Reserved.Contains(a.E) && !cfg.AllOutputCells.Contains(Nav.Cell(a.Pos)) && Reachable(a))
                .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
            return counter != null ? counter.E : Entity.Null;
        }

        Appl ReusableTacoCounter(Node recipe)
        {
            var wanted = new HashSet<int>(recipe.Parts.Select(p => p.Item));
            return Appls.FirstOrDefault(a => (a.HeldId == TacoPrep.EmptyTray || a.HeldId == TacoPrep.Tray)
                && IsStash(a) && !EntityManager.HasComponent<CProvidesBuffet>(a.E) && !Reserved.Contains(a.E) && Reachable(a)
                && !TacoPrep.IsComplete(a.HeldId, TacoComponents(a.Held))
                && TacoComponents(a.Held).All(x => x == 0 || wanted.Contains(x)));
        }

        IEnumerable<int> ReclaimTacoBuffet(bool? wantedCheese, string itemName)
        {
            R = false;
            if (Now < tacoMoveRetry) yield break;
            var empty = Appls.FirstOrDefault(a => (EntityManager.HasComponent<CProvidesBuffet>(a.E) || a.IsTable)
                && a.HeldId == TacoPrep.EmptyTray && !Reserved.Contains(a.E) && Reachable(a));
            bool relocating = false;
            if (empty == null && wantedCheese.HasValue
                && cfg.OutputCellsFor(itemName).Count + cfg.AnyOutputCells().Count == 0)
            {
                var buffets = Appls.Where(a => a.Id == TacoPrep.Buffet).ToList();
                if (buffets.Count > 0 && buffets.All(a => a.Held != Entity.Null)
                    && !buffets.Any(a => a.HeldId == TacoPrep.Tray && TacoPrep.MatchesVariant(a.HeldId, TacoComponents(a.Held), wantedCheese.Value)))
                {
                    empty = buffets.FirstOrDefault(a => a.HeldId == TacoPrep.Tray && !Reserved.Contains(a.E) && Reachable(a)
                        && TacoPrep.MatchesVariant(a.HeldId, TacoComponents(a.Held), !wantedCheese.Value));
                    relocating = empty != null;
                }
            }
            if (empty == null) yield break;
            var counter = Appls.FirstOrDefault(a => IsStash(a) && !EntityManager.HasComponent<CProvidesBuffet>(a.E)
                && a.Held == Entity.Null && !Reserved.Contains(a.E) && !cfg.AllOutputCells.Contains(Nav.Cell(a.Pos)) && Reachable(a));
            if (counter == null) yield break;
            Log(relocating ? "TACO clear unrequested buffet tray" : "TACO reclaim empty buffet tray");
            foreach (var step in TakeFrom(empty.E, relocating ? TacoPrep.Tray : TacoPrep.EmptyTray)) yield return step;
            if (R)
                foreach (var step in PutOn(counter.E)) yield return step;
            if (!R) { tacoMoveRetry = Now + 20f; Log("TACO failed: reclaim empty buffet tray"); }
        }

        float tacoMoveRetry;

        IEnumerable<int> PresentTacoTray(string name, bool cheese)
        {
            R = false;
            if (Now < tacoMoveRetry) yield break;
            var target = TacoDestination(name, cheese, out bool configured);
            if (target == Entity.Null) yield break;
            var marked = new HashSet<UnityEngine.Vector2Int>(cfg.AllOutputCells);
            var source = Appls.Where(a => a.HeldId == TacoPrep.Tray && a.Id != TacoPrep.Buffet && !EntityManager.HasComponent<CProvidesBuffet>(a.E) && a.E != target && (IsStash(a) || (a.IsTable && !TacoTableNeeded(a, cheese))) && !marked.Contains(Nav.Cell(a.Pos))
                && !Reserved.Contains(a.E) && Reachable(a) && TacoPrep.MatchesVariant(a.HeldId, TacoComponents(a.Held), cheese))
                .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
            if (source == null) yield break;
            bool presented = false;
            Reserved.Add(target);
            Reserved.Add(source.E);
            try
            {
                Log("TACO present " + (cheese ? "cheese" : "plain") + " from " + source.Name);
                if (source.IsTable && TacoTableNeeded(source, cheese)) yield break;
                foreach (var step in TakeFrom(source.E, TacoPrep.Tray)) yield return step;
                if (!R) { Log("TACO failed: take ready tray"); yield break; }
                if (!TacoPrep.MatchesVariant(ItemId(MyHeld()), TacoComponents(MyHeld()), cheese))
                { Log("TACO failed: ready tray changed"); R = false; yield break; }
                // A customer/player may fill the destination while the bot walks.
                if ((!configured && Appls.Any(a => a.E == target && a.IsTable) && !TacoServiceOrders().Any(o => TacoPrep.WantsCheese(o.Comps, o.ExtraId) == cheese && TacoTableFor(Appls.First(a => a.E == target), o.Group))) || HeldBy(target) != Entity.Null) { Log("TACO failed: presentation target occupied"); R = false; yield break; }
                foreach (var step in PutOn(target)) yield return step;
                presented = R;
                if (!R) Log("TACO failed: present tray");
            }
            finally
            {
                if (!presented) tacoMoveRetry = Now + 20f;
                Reserved.Remove(target);
                Reserved.Remove(source.E);
            }
        }

        IEnumerable<int> PrepareTacoIngredient(int raw, int result)
        {
            // Never take input from a running machine or its feeder belt.
            var source = Appls.FirstOrDefault(a => a.IsProvider && a.Prov.ProvidedItem == raw && a.Prov.HasAvailableItems() && Reachable(a));
            Appl station = null;
            bool automatic = false;
            foreach (var a in Appls.Where(a => a.HasHolder && !a.IsProvider && !a.IsTable && !a.IsBin && !a.IsConveyor && a.Def != null
                && a.Held == Entity.Null && !Reserved.Contains(a.E) && Reachable(a)).OrderBy(a => (a.Pos - MyPos).sqrMagnitude))
            {
                if (!GameData.Main.ProcessesView.GetRelevantProcess(raw, a.Id, out var process) || process.IsBad || a.NeedsActivation) continue;
                station = a;
                automatic = process.IsAutomatic;
                break;
            }
            if (source == null || station == null) { Log("TACO failed: manual source/workstation for " + Dump.Name(result)); R = false; yield break; }
            Log("TACO manual " + Dump.Name(result) + ": " + source.Name + " -> " + station.Name);
            Reserved.Add(station.E);
            try
            {
                foreach (var step in TakeFrom(source.E, raw)) yield return step;
                if (!R) yield break;
                foreach (var step in PutOn(station.E)) yield return step;
                if (!R) yield break;
                if (automatic)
                    foreach (var step in WaitFor(() => HeldIdOf(station.E) == result, 60f)) yield return step;
                else
                    foreach (var step in Work(station.E, () => HeldIdOf(station.E) != raw, 60f)) yield return step;
                if (!R || HeldIdOf(station.E) != result) { Log("TACO failed: manual process " + Dump.Name(result)); R = false; yield break; }
                foreach (var step in TakeFrom(station.E, result)) yield return step;
            }
            finally { Reserved.Remove(station.E); }
        }

        IEnumerable<int> MakeTacoTray(Node recipe, int depth)
        {
            // Stage the tortilla first: cooking meat on a normal hob must be followed immediately by pickup/merge.
            var parts = recipe.Parts.OrderBy(p => p.Item == TacoPrep.EmptyTray ? 0 : p.Item == TacoPrep.Tortilla ? 1 : p.Item == TacoPrep.Meat ? 2 : 3).ToList();
            Snapshot();
            var partial = ReusableTacoCounter(recipe);
            Entity counter = partial != null ? partial.E : FreeTacoCounter();
            if (counter == Entity.Null) { Log("TACO failed: no assembly counter"); R = false; yield break; }
            Reserved.Add(counter);
            try
            {
                bool staged = partial != null;
                foreach (var part in parts)
                {
                    if (staged && (HeldIdOf(counter) == part.Item || TacoComponents(HeldBy(counter)).Contains(part.Item))) continue;
                    // Replan after each merge to use current automation outputs, not stale provider/holder references.
                    Snapshot();
                    R = false;
                    float outputWait = Now;
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        Snapshot();
                        var ready = Appls.Where(a => a.HeldId == part.Item && !a.IsProvider && !a.IsTable && !a.IsBin && !Reserved.Contains(a.E) && Reachable(a))
                            .OrderByDescending(a => a.IsConveyor).ThenBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
                        var next = ready != null ? new Node { Kind = NK.Pickup, Item = part.Item, Holder = ready.E } : Plan(part.Item, new HashSet<int>(), 0);
                        if (next == null) { Log("TACO failed: no source for " + Dump.Name(part.Item)); R = false; yield break; }
                        if (ready == null && next.Kind == NK.Process && (part.Item == TacoPrep.Meat || part.Item == TacoPrep.Cheese))
                        {
                            int raw = part.Item == TacoPrep.Meat ? -2047874552 : -755280170;
                            bool automated = Appls.Any(a => a.HeldId == raw && (a.IsConveyor || (a.Def != null && a.Def.Processes != null && a.Def.Processes.Any(p => p.IsAutomatic))));
                            if (automated && Now - outputWait < 25f)
                            {
                                foreach (var step in Pause(0.4f)) yield return step;
                                attempt--;
                                continue;
                            }
                            foreach (var step in PrepareTacoIngredient(raw, part.Item)) yield return step;
                            break;
                        }
                        Log("TACO source " + Dump.Name(part.Item) + ": " + (ready != null ? ready.Name : next.Kind.ToString()));
                        foreach (var step in ExecHand(next, depth + 1)) yield return step;
                        if (R || MyHeld() != Entity.Null) break;
                    }
                    if (!R) { Log("TACO failed: obtain " + Dump.Name(part.Item)); yield break; }
                    foreach (var step in PutOn(counter)) yield return step;
                    if (!R) { Log("TACO failed: merge " + Dump.Name(part.Item)); yield break; }
                    staged = true;
                    if (HeldIdOf(counter) != part.Item && !TacoComponents(HeldBy(counter)).Contains(part.Item)) { Log("TACO failed: missing merged " + Dump.Name(part.Item)); R = false; yield break; }
                }
                if (!TacoPrep.IsComplete(HeldIdOf(counter), TacoComponents(HeldBy(counter)))) { Log("TACO failed: incomplete tray"); R = false; yield break; }
                foreach (var step in TakeFrom(counter, TacoPrep.Tray)) yield return step;
            }
            finally { Reserved.Remove(counter); }
        }
    }
}
