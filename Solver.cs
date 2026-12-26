using System;
using System.Collections.Generic;
using System.Linq;
using Kitchen;
using KitchenData;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    /// <summary>
    /// Bottom-up recipe solver. Instead of searching recursively (which can explode), it computes the cheapest way to
    /// obtain EVERY item in a few relaxation passes (Bellman-Ford style), then rebuilds a plan tree by following the
    /// chosen option of each item. Cost is bounded: passes x items x options.
    /// </summary>
    public partial class ChefBotSystem
    {
        const float INF = 1e9f;

        class Opt
        {
            public NK Kind;           // Fetch, Pickup, Process, Split, Compose; Slice is encoded as Compose + Parent
            public bool IsSlice;
            public float Cost;
            public Entity Ent;
            public Deriv D;
            public Item Parent;
            public ItemGroup G;
            public Item Container;
        }

        readonly Dictionary<int, float> cost = new Dictionary<int, float>(), costNL = new Dictionary<int, float>();
        readonly Dictionary<int, Opt> choice = new Dictionary<int, Opt>(), choiceNL = new Dictionary<int, Opt>();
        readonly Dictionary<(int src, int process), bool> wsCache = new Dictionary<(int, int), bool>();
        readonly Dictionary<(int src, int process), bool> absWs = new Dictionary<(int, int), bool>();
        bool solved;
        bool abstractMode;   // cookbook mode: pretend every needed appliance/provider exists
        int solvedBanKey = -1;

        float C(int id) => cost.TryGetValue(id, out var v) ? v : INF;
        float CNL(int id) => costNL.TryGetValue(id, out var v) ? v : INF;

        int BanKey()
        {
            int k = banToppings.Count * 7919;
            foreach (int i in banToppings) k ^= i;
            return k;
        }

        bool HasWorkstation(int src, int requiredProcess)
        {
            var key = (src, requiredProcess);
            if (src == 707327422 && requiredProcess == 1393363605 && (abstractMode || Appls.Any(a => IsStash(a) && Reachable(a)))) return true;
            if (abstractMode)
            {
                if (absWs.TryGetValue(key, out bool v)) return v;
                v = false;
                foreach (var ap in Data.Get<Appliance>())
                    if (GameData.Main.ProcessesView.GetRelevantProcess(src, ap.ID, out var pair) && !pair.IsBad
                        && pair.Process == requiredProcess && ap.Properties != null && ap.Properties.Any(pp => pp is CItemHolder)) { v = true; break; }
                absWs[key] = v;
                return v;
            }
            if (wsCache.TryGetValue(key, out bool r)) return r;
            r = FindWorkstation(src, requiredProcess, out _) != null;
            wsCache[key] = r;
            return r;
        }

        readonly PlateSourceOutcomes<Entity> plateSourceOutcomes = new PlateSourceOutcomes<Entity>();

        // Snapshots can outlive a wash/return or another chef's grab. Plate leaves
        // must be validated against the entity immediately before planning/taking.
        bool LivePlateSource(Appl a, bool chosen = false)
        {
            if (a == null || !EntityManager.Exists(a.E) || OnFire(a.E)
                || (!chosen && Reserved.Contains(a.E)) || CookStockClaimed(a)
                || !Reachable(a)) return false;
            int count;
            if (a.IsProvider)
            {
                if (!EntityManager.HasComponent<CItemProvider>(a.E)) return false;
                var p = EntityManager.GetComponentData<CItemProvider>(a.E);
                if (p.ProvidedItem != 793377380 || !p.ProvidedComponents.IsNonGroup
                    || p.DirectInsertionOnly || p.Available <= 0) return false;
                count = p.Available;
            }
            else
            {
                var held = HeldBy(a.E);
                if (!a.HasHolder || a.IsTable || a.IsBin || a.IsSink || !LooseOk(a)
                    || ItemId(held) != 793377380
                    || EntityManager.HasComponent<CItemUndergoingProcess>(held)) return false;
                count = 1;
            }
            return plateSourceOutcomes.Available(a.E, count, Now);
        }

        Appl AlternativePlateSource(Entity chosen, HashSet<Entity> attempted) => Appls
            .Where(a => !attempted.Contains(a.E) && LivePlateSource(a, a.E == chosen))
            .Select(a => new { Target = a, Cost = CookPickupCost(a) })
            .Where(a => !float.IsPositiveInfinity(a.Cost)).OrderBy(a => a.Cost)
            .Select(a => a.Target).FirstOrDefault();

        HashSet<int> providedItems;
        bool IsCleaning(int process) => Data.TryGet<Process>(process, out var p) && p.name.StartsWith("Clean", StringComparison.Ordinal);

        // Woks give their whole cooked contents to a held plate; there is no portion item to split off.
        static bool GivesContents(Item i) => i.SplitByComponents && i.AllowSplitMerging
            && i.SplitByComponentsHolder != null && i.SplitByComponentsWrapper == null && i.SplitSubItem == null;

        // A tray, bowl or glass names one dedicated source for every stage of its recipe.
        // Only food nothing else can produce is taken from a source as it is.
        bool AbstractSource(Item it)
        {
            if (providedItems == null)
                providedItems = new HashSet<int>(Data.Get<Appliance>().Where(x => x.Properties != null).SelectMany(x => x.Properties).SelectMany(x =>
                    x is CItemProvider p ? new[] { p.DefaultProvidedItem } : x is CVariableProvider v ? new[] { v.Provide1, v.Provide2, v.Provide3 } : new int[0]));
            if (providedItems.Contains(it.ID)) return true;
            // Bones are left behind once a turkey is carved; a running kitchen finds them lying around.
            if (it.DedicatedProvider == null && it.DisposesTo == null && allItems.Any(i => i.SplitCount > 1 && i.SplitDepletedItems != null
                && i.SplitDepletedItems.Contains(it) && i.SplitSubItem != it)) return true;
            if (it.DedicatedProvider == null && (it.DerivedProcesses == null || !it.DerivedProcesses.Any(p => !p.IsBad && p.Result != null))) return false;
            if (madeBy.TryGetValue(it.ID, out var made) && made.Any(d => !d.Bad && d.Src.ID != it.ID && !IsCleaning(d.Process))) return false;
            if (splitOf.ContainsKey(it.ID) || (depletedOf.ContainsKey(it.ID) && it.DedicatedProvider == null)) return false;
            return !(it is ItemGroup g) || g.DerivedSets == null || g.DerivedSets.All(x => x.OrderingOnly);
        }

        // Which items have to be looked at again when the price of one item falls. Comes from the recipes and never changes.
        readonly HashSet<int> vesselIds = new HashSet<int>();   // what is left when some food is thrown away: pots, plates, trays
        Dictionary<int, List<int>> readers; readonly Dictionary<int, Item> plateOf = new Dictionary<int, Item>();
        internal static bool SolveEveryItem, SolveChecked; internal static int SolveCount, SolveWrong; internal static double SolveMs, SolveOldMs;
        void BuildReaders()
        {
            if (readers != null) return;
            readers = new Dictionary<int, List<int>>();
            foreach (var i in allItems) if (i.DisposesTo != null && i.DisposesTo.ID != i.ID) vesselIds.Add(i.DisposesTo.ID);
            foreach (var item in allItems)
            {
                int id = item.ID; var from = new HashSet<int>();
                if (id == -748726515) from.Add(-1514413821);
                if (madeBy.TryGetValue(id, out var made)) foreach (var d in made) from.Add(d.Src.ID);
                if (splitOf.TryGetValue(id, out var parents)) foreach (var p in parents) from.Add(p.ID);
                if (depletedOf.TryGetValue(id, out var spent)) foreach (var p in spent) from.Add(p.ID);
                if (spentOf.TryGetValue(id, out var used)) foreach (var p in used) from.Add(p.ID);
                if (item is ItemGroup g)
                {
                    foreach (var set in g.DerivedSets ?? new List<ItemGroup.ItemSet>()) foreach (var m in set.Items) from.Add(m.ID);
                    var plate = PlateIn(g); if (plate != null) plateOf[id] = plate;
                }
                foreach (int x in from) { if (!readers.TryGetValue(x, out var list)) readers[x] = list = new List<int>(); list.Add(id); }
            }
        }
        static Item PlateIn(ItemGroup g)
        {
            var sets = g.DerivedSets ?? new List<ItemGroup.ItemSet>();
            foreach (var set in sets) if (!set.OrderingOnly && set.IsMandatory && set.Items.Count == 1) return set.Items[0];
            return sets.Where(x => !x.OrderingOnly && x.IsMandatory).SelectMany(x => x.Items).FirstOrDefault(m => m.ID == g.DisposesTo?.ID);
        }

        void Solve()
        {
            long began = System.Diagnostics.Stopwatch.GetTimestamp();
            SolveOnce();
            SolveCount++; SolveMs += (System.Diagnostics.Stopwatch.GetTimestamp() - began) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (!SolveChecked || SolveEveryItem) return;
            // Tests only: the short way has to give exactly what looking at every item gives.
            var c = new Dictionary<int, float>(cost); var n = new Dictionary<int, float>(costNL); var k = choice.ToDictionary(p => p.Key, p => p.Value.Kind); var kn = choiceNL.ToDictionary(p => p.Key, p => p.Value.Kind);
            long full = System.Diagnostics.Stopwatch.GetTimestamp();
            SolveEveryItem = true; try { SolveOnce(); } finally { SolveEveryItem = false; }
            SolveOldMs += (System.Diagnostics.Stopwatch.GetTimestamp() - full) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            bool same = c.Count == cost.Count && n.Count == costNL.Count && cost.All(p => c.TryGetValue(p.Key, out float v) && v == p.Value) && costNL.All(p => n.TryGetValue(p.Key, out float v) && v == p.Value)
                && choice.All(p => k[p.Key] == p.Value.Kind) && choiceNL.All(p => kn[p.Key] == p.Value.Kind);
            if (!same) SolveWrong++;
        }
        void SolveOnce()
        {
            BuildIndexes(); BuildReaders();
            cost.Clear(); costNL.Clear(); choice.Clear(); choiceNL.Clear(); wsCache.Clear();
            solved = true;
            solvedBanKey = BanKey();

            // ---- leaves: things we can simply take
            var fetch = new Dictionary<int, Opt>();
            var pickup = new Dictionary<int, Opt>();
            var awaited = new Dictionary<int, Opt>();
            AheadLeaves(awaited);
            if (abstractMode)
            {
                foreach (var it in allItems) if (AbstractSource(it)) fetch[it.ID] = new Opt { Kind = NK.Fetch, Cost = 2 };
            }
            else
            {
                // Rank leaves once per solve, outside recipe relaxation. Existing filters
                // below still decide availability and recipe compatibility.
                bool cookRoutes = cur != null && cur.Role == BotRole.Cook;
                var leaves = cookRoutes
                    ? Appls.Where(a => (a.IsProvider && a.Prov.ProvidedItem != 0 && a.Prov.ProvidedComponents.IsNonGroup && Stocked(a.Prov) && (a.Prov.ProvidedItem != 793377380 || LivePlateSource(a)))
                        || (a.HeldId != 0 && !a.IsTable && !a.IsBin && (!a.IsProvider || a.Id == -1609758240) && !a.IsSink && LooseOk(a)))
                        .Where(a => !Reserved.Contains(a.E) && Reachable(a))
                        .Select(a => new { Target = a, Walking = CookPickupCost(a) })
                        .Where(a => !float.IsPositiveInfinity(a.Walking)).OrderBy(a => a.Walking).Select(a => a.Target)
                    : Appls.AsEnumerable();
                foreach (var leaf in leaves)
                {
                    var a = leaf;
                    if (!CookStockClaimed(a) && a.IsProvider && a.Prov.ProvidedItem != 0 && a.Prov.ProvidedComponents.IsNonGroup && Stocked(a.Prov) && (a.Prov.ProvidedItem != 793377380 || LivePlateSource(a)) && !fetch.ContainsKey(a.Prov.ProvidedItem) && Reachable(a))
                        fetch[a.Prov.ProvidedItem] = new Opt { Kind = NK.Fetch, Cost = 2, Ent = a.E };
                    if (!AheadCooking(a) && !CookStockClaimed(a) && a.HeldId != 0 && !a.IsTable && !a.IsBin && (!a.IsProvider || a.Id == -1609758240) && !a.IsSink && !Reserved.Contains(a.E) && !pickup.ContainsKey(a.HeldId) && (a.HeldId != 793377380 || LivePlateSource(a)) && LooseOk(a) && Reachable(a))
                        pickup[a.HeldId] = new Opt { Kind = NK.Pickup, Cost = 1, Ent = a.E };
                }
            }

            var sliceParents = allItems.Where(i => (i.SplitSubItem != null && i.SplitByCopying) || GivesContents(i)).ToList();   // a slice must carry its toppings
            var closureCache = new Dictionary<int, HashSet<int>>();

            var look = new HashSet<int>(allItems.Select(i => i.ID));   // everything once, later only what a fallen price can change
            bool changed = true;
            for (int pass = 0; pass < 40 && changed; pass++)
            {
                changed = false;
                closureCache.Clear();

                void Try(int id, Opt o)
                {
                    if (o.Kind != NK.Fetch && o.Kind != NK.Pickup && o.Kind != NK.Await) o.Cost += StepTrouble(o.Kind, id);   // look for another route when this step keeps failing
                    if (o.Cost < C(id)) { cost[id] = o.Cost; choice[id] = o; Fell(id); }
                    if (o.Kind != NK.Pickup && o.Kind != NK.Await && o.Cost < CNL(id)) { costNL[id] = o.Cost; choiceNL[id] = o; Fell(id); }
                }
                void Fell(int id) { changed = true; if (readers.TryGetValue(id, out var list)) foreach (int x in list) look.Add(x); }

                foreach (var item in allItems)
                {
                    int id = item.ID; bool again = look.Remove(id) || SolveEveryItem;
                    if (!again && !plateOf.ContainsKey(id)) continue;
                    if (again) {
                    if (fetch.TryGetValue(id, out var fo)) Try(id, fo);
                    if (awaited.TryGetValue(id, out var ao)) Try(id, ao);
                    if (id != BroccoliPolicy.RawPot && id != MushroomPolicy.RawBroth && pickup.TryGetValue(id, out var po)) Try(id, po);

                    if (id == -748726515 && C(-1514413821) < INF
                        && (abstractMode || Appls.Any(a => a.IsSink && Reachable(a))))
                        Try(id, new Opt { Kind = NK.Drain, Cost = C(-1514413821) + 3 });

                    // Out of clean pots: a used one is a pot again once it is emptied into the bin.
                    if (!abstractMode && spentOf.TryGetValue(id, out var spent))
                        foreach (var used in spent)
                            if (pickup.ContainsKey(used.ID) && CanEmptyVessel()) Try(id, new Opt { Kind = NK.Empty, Cost = C(used.ID) + 5, Parent = used });
                    // Every pot is full while an order needs one: give up food that nobody waits for.
                    if (!abstractMode && orderWanted != null && vesselIds.Contains(id) && C(id) >= INF)
                    {
                        var spare = Appls.FirstOrDefault(a => HoldsSpareVessel(a, id) && !(pickup.TryGetValue(a.HeldId, out var kept) && kept.Ent == a.E && Copies(a.HeldId) > 1));
                        if (spare != null && CanEmptyVessel() && Data.TryGet<Item>(spare.HeldId, out var food))
                            Try(id, new Opt { Kind = NK.Empty, Cost = 18, Parent = food, Ent = spare.E });
                    }

                    // Every pot is in use for the moment: plan with the one that comes free, so the rest can begin.
                    if (vesselsReturn && !abstractMode && C(id) >= INF && VesselOnLoan(id)) Try(id, new Opt { Kind = NK.Await, Cost = 20 });

                    if (madeBy.TryGetValue(id, out var derivs))
                        foreach (var d in derivs)
                        {
                            if (d.Bad || d.Wrap) continue;
                            float cc = C(d.Src.ID);
                            if (cc >= INF || !HasWorkstation(d.Src.ID, d.Process)) continue;
                            Try(id, new Opt { Kind = NK.Process, Cost = cc + 3, D = d });
                        }

                    if (splitOf.TryGetValue(id, out var parents))
                        foreach (var par in parents)
                        {
                            float cc = C(par.ID);
                            if (cc < INF) Try(id, new Opt { Kind = NK.Split, Cost = cc + 2, Parent = par });
                        }

                    if (depletedOf.TryGetValue(id, out var dparents))
                        foreach (var dpar in dparents)
                        {
                            float cc = C(dpar.ID);
                            if (cc < INF) Try(id, new Opt { Kind = NK.Depleted, Cost = cc + 4, Parent = dpar });
                        }

                    }
                    if (item is ItemGroup g)
                    {
                        float total = 2; bool any = false, ok = again;
                        if (again)
                        foreach (var set in g.DerivedSets ?? new List<ItemGroup.ItemSet>())
                        {
                            if (set.OrderingOnly) continue;
                            int need = Mathf.Max(set.Min, set.IsMandatory ? 1 : 0);
                            if (need <= 0) continue;
                            any = true;
                            var cs = set.Items.Select(m => C(m.ID)).Where(v => v < INF).OrderBy(v => v).ToList();
                            if (cs.Count < need) { ok = false; break; }
                            for (int i = 0; i < need; i++) total += cs[i];
                        }
                        if (ok && any) Try(id, new Opt { Kind = NK.Compose, Cost = total, G = g });

                        // slice route: container (plate) + a slice cut from a bigger dish that already contains our components
                        plateOf.TryGetValue(id, out var container);
                        if (container != null && C(container.ID) < INF)
                            foreach (var parent in sliceParents)
                            {
                                if (parent.SplitSubItem?.ID == id || parent.ID == id || C(parent.ID) >= INF) continue;
                                if (!closureCache.TryGetValue(parent.ID, out var cl))
                                {
                                    var tree = Build(parent.ID, true, 0);   // canonical recipe, not a stocked item that hides its ingredients
                                    cl = tree != null ? Closure(tree) : new HashSet<int>();
                                    if (SolveEveryItem) { }   // the comparison in the tests works without memory
                                    else if (sliceInside.TryGetValue(parent.ID, out var was) && was.SetEquals(cl)) cl = was; else sliceInside[parent.ID] = cl;
                                    closureCache[parent.ID] = cl;
                                }
                                if (cl.Count == 0 || !SliceCovers(g, container, parent.ID, cl)) continue;
                                Try(id, new Opt { Kind = NK.Compose, IsSlice = true, Cost = C(container.ID) + C(parent.ID) + 4, G = g, Parent = parent, Container = container });
                            }
                    }
                }
            }
        }

        // What is inside a dish rarely changes from one plan to the next: compared again only when it did.
        readonly Dictionary<int, HashSet<int>> sliceInside = new Dictionary<int, HashSet<int>>();
        readonly Dictionary<(int, int), KeyValuePair<HashSet<int>, bool>> sliceCovers = new Dictionary<(int, int), KeyValuePair<HashSet<int>, bool>>();
        bool SliceCovers(ItemGroup g, Item container, int parent, HashSet<int> inside)
        {
            if (SolveEveryItem) return CoversMandatory(g, container, inside);
            var key = (g.ID, parent);
            if (sliceCovers.TryGetValue(key, out var known) && ReferenceEquals(known.Key, inside)) return known.Value;
            bool covers = CoversMandatory(g, container, inside); sliceCovers[key] = new KeyValuePair<HashSet<int>, bool>(inside, covers); return covers;
        }
        bool CoversMandatory(ItemGroup g, Item container, HashSet<int> cl)
        {
            foreach (var set in g.DerivedSets ?? new List<ItemGroup.ItemSet>())
            {
                if (set.OrderingOnly || !(set.IsMandatory || set.Min > 0)) continue;
                if (set.IsMandatory && set.Items.Count == 1 && set.Items[0].ID == container.ID) continue;
                int need = Mathf.Max(set.Min, 1), have = set.Items.Count(m => m.ID == container.ID || cl.Contains(m.ID));
                if (have < need) return false;
            }
            return true;
        }

        bool vesselsReturn;
        bool VesselOnLoan(int id) => vesselIds.Contains(id)
            && Appls.Any(a => a.IsProvider && a.Prov.Maximum > 0 && (a.Prov.ProvidedItem == id || a.Prov.DefaultProvidedItem == id));
        internal static bool LacksVessel(Node n) => n != null && ((n.Kind == NK.Await && n.Holder == Entity.Null) || LacksVessel(n.Child) || n.Parts.Any(LacksVessel));

        /// <summary>Public entry: plan to obtain item x (null when impossible in this kitchen).</summary>
        Node Plan(int x, HashSet<int> unused, int unused2, bool noLoose = false)
        {
            if (!solved || solvedBanKey != BanKey()) Solve();
            float c = noLoose ? CNL(x) : C(x);
            if (c >= INF) return null;
            return Build(x, noLoose, 0);
        }

        Node Build(int x, bool nl, int depth)
        {
            if (depth > 25) return null;
            var dict = nl ? choiceNL : choice;
            if (!dict.TryGetValue(x, out var o)) return null;
            switch (o.Kind)
            {
                case NK.Fetch: return new Node { Kind = NK.Fetch, Item = x, Provider = o.Ent, Cost = 2 };
                case NK.Pickup: return new Node { Kind = NK.Pickup, Item = x, Holder = o.Ent, Cost = 1 };
                case NK.Await: return new Node { Kind = NK.Await, Item = x, Holder = o.Ent, Cost = 1 };
                case NK.Drain:
                {
                    var child = Build(-1514413821, false, depth + 1);
                    return child == null ? null : new Node { Kind = NK.Drain, Item = x, Child = child, Cost = child.Cost + 3 };
                }
                case NK.Empty:
                {
                    var child = o.Ent != Entity.Null ? new Node { Kind = NK.Pickup, Item = o.Parent.ID, Holder = o.Ent, Cost = 1 } : Build(o.Parent.ID, false, depth + 1);
                    return child == null ? null : new Node { Kind = NK.Empty, Item = x, Child = child, Cost = child.Cost + 5 };
                }
                case NK.Process:
                {
                    var child = Build(o.D.Src.ID, false, depth + 1);
                    if (child == null) return null;
                    return new Node { Kind = NK.Process, Item = x, Child = child, Process = o.D.Process, Cost = child.Cost + 3 };
                }
                case NK.Split:
                {
                    var child = Build(o.Parent.ID, false, depth + 1);
                    if (child == null) return null;
                    return new Node { Kind = NK.Split, Item = x, Child = child, Cost = child.Cost + 2 };
                }
                case NK.Depleted:
                {
                    var child = Build(o.Parent.ID, false, depth + 1);
                    if (child == null) return null;
                    return new Node { Kind = NK.Depleted, Item = x, Child = child, Aux = o.Parent.SplitSubItem.ID, Cost = child.Cost + 4 };
                }
                case NK.Compose:
                    if (o.IsSlice)
                    {
                        var cn = Build(o.Container.ID, false, depth + 1);
                        var pn = Build(o.Parent.ID, false, depth + 1);
                        if (cn == null || pn == null) return null;
                        var split = new Node { Kind = NK.Split, Item = (o.Parent.SplitSubItem ?? o.Parent).ID, Child = pn, Cost = pn.Cost + 2 };
                        var node = new Node { Kind = NK.Compose, Item = x, Cost = cn.Cost + split.Cost + 2 };
                        node.Parts.Add(cn); node.Parts.Add(split);
                        return node;
                    }
                    return BuildCompose(o.G, depth);
            }
            return null;
        }

        // A tin accepts batter only together with its milk or flavouring. Mix those in the bowl
        // first, then pour the bowl over the tin; the bowl itself stays on the counter.
        void PourMixture(ItemGroup g, Node container, List<Node> parts, int depth)
        {
            if (parts.Count < 2 || GivesContents(g)) return;
            foreach (var bowl in allItems.OfType<ItemGroup>().Where(GivesContents))
            {
                var slots = Slots(bowl);
                if (slots.Count == 0 || slots.Sum(x => Math.Max(1, x.Need)) != parts.Count) continue;
                var chosen = RecipeOrder.Allocate(slots, parts.Select(p => p.Item).ToList(), (a, b) => a == b, C, INF);
                if (chosen == null) continue;
                var used = chosen.SelectMany(x => x).OrderBy(x => x).ToList();
                if (!used.SequenceEqual(parts.Select(p => p.Item).OrderBy(x => x))) continue;
                var mixed = new Node { Kind = NK.Compose, Item = bowl.ID, Cost = parts.Sum(p => p.Cost) + 2 };
                // The bowl returns to its own stand, so it carries the other ingredients.
                mixed.Parts.AddRange(parts.OrderBy(p => Data.TryGet<Item>(p.Item, out var it) && it.DisposesTo == bowl.SplitByComponentsHolder ? 0 : 1));
                parts.Clear();
                parts.Add(new Node { Kind = NK.Split, Item = bowl.ID, Child = mixed, Cost = mixed.Cost + 2 });
                return;
            }
        }

        Node BuildCompose(ItemGroup g, int depth)
        {
            var parts = new List<Node>();
            Node baseNode = null;
            var sets = (g.DerivedSets ?? new List<ItemGroup.ItemSet>()).Where(x => !x.OrderingOnly).ToList();
            var requested = RecipeOrder.Allocate(sets.Select(x => new RecipeOrder.Slot
            {
                Need = Mathf.Max(x.Min, x.IsMandatory ? 1 : 0), Max = x.Max, Members = x.Items.Select(m => m.ID).ToList()
            }).ToList(), orderTokens, OrderMember, C, INF);
            if (requested == null) return null;
            for (int si = 0; si < sets.Count; si++)
            {
                var set = sets[si];
                foreach (int id in requested[si])
                {
                    var n = Build(id, false, depth + 1);
                    if (n == null) return null;
                    // the single mandatory member (plate, board, tray...) is the container => base
                    if (baseNode == null && set.IsMandatory && set.Items.Count == 1) baseNode = n;
                    else parts.Add(n);
                }
            }
            // Whatever is left once the food is thrown away is the plate, tin or pot it was built in.
            int vessel = g.DisposesTo == null || (baseNode != null && baseNode.Item == g.DisposesTo.ID) ? -1
                : parts.FindIndex(p => p.Item == g.DisposesTo.ID && p.Kind != NK.Split);
            if (vessel >= 0)
            {
                if (baseNode != null) parts.Add(baseNode);
                baseNode = parts[vessel];
                parts.RemoveAt(vessel);
            }
            if (baseNode == null)
            {
                if (parts.Count == 0) return null;
                int gi = parts.FindIndex(pp => pp.Kind != NK.Split && pp.Item == 712770280);
                if (gi < 0) gi = parts.FindIndex(pp => pp.Kind != NK.Split && Data.TryGet<Item>(pp.Item, out var pit) && pit is ItemGroup);
                if (gi < 0) gi = parts.FindIndex(pp => pp.Kind != NK.Split);
                if (gi < 0 && parts.All(p => p.Item == 448483396)) gi = 0;
                if (gi < 0) return null;
                baseNode = parts[gi];
                parts.RemoveAt(gi);
            }
            if (baseNode.Kind == NK.Split && baseNode.Item != 448483396)
            {
                int bi = parts.FindIndex(pp => pp.Kind != NK.Split);
                if (bi < 0) return null;
                var tmpN = parts[bi]; parts[bi] = baseNode; baseNode = tmpN;
            }
            PourMixture(g, baseNode, parts, depth);
            var node = new Node { Kind = NK.Compose, Item = g.ID };
            node.Parts.Add(baseNode);
            node.Parts.AddRange(parts);
            OrderParts(g, node);
            node.Cost = node.Parts.Sum(p => p.Cost) + 2;
            return node;
        }
    }
}
