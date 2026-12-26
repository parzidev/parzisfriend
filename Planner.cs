using System;
using System.Collections.Generic;
using System.Linq;
using Kitchen;
using KitchenData;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public enum NK { Fetch, Pickup, Process, Compose, Split, Depleted, Frozen, Drain, Await, Empty }

    /// <summary>One node of a recipe tree: "how do I get item X".</summary>
    public class Node
    {
        public NK Kind;
        public int Item;
        public Entity Provider;        // Fetch
        public Entity Holder;          // Pickup
        public Node Child;             // Process: source item / Split: parent item
        public int Process;            // Process
        public List<Node> Parts = new List<Node>();   // Compose (Parts[0] is the base/container)
        public int Cost;
        public int Aux;                // Depleted: the portion item that is taken off (corn husk)

        public string Describe(int indent = 0)
        {
            string pad = new string(' ', indent * 2);
            string s = pad + Kind + " " + Dump.Name(Item) + (Kind == NK.Process ? " via " + Dump.Name(Process) : "") + "\n";
            if (Child != null) s += Child.Describe(indent + 1);
            foreach (var p in Parts) s += p.Describe(indent + 1);
            return s;
        }
    }

    /// <summary>One appliance in the kitchen, with everything the planner needs.</summary>
    public class Appl
    {
        public Entity E;
        public int Id;
        public Vector3 Pos;
        public string Name;
        public Appliance Def;
        public bool HasHolder, IsProvider, IsTable, IsBin, IsSink, HasStorage, IsConveyor, NeedsActivation, IsDirtyStack, IsExternalBin;
        public Entity Held;
        public int HeldId;
        public CItemProvider Prov;
    }

    public partial class ChefBotSystem
    {
        // ---------- static recipe indexes (built once from GameData) ----------
        struct Deriv { public Item Src; public int Process; public bool Bad; public bool Wrap; }
        Dictionary<int, List<Deriv>> madeBy;
        Dictionary<int, List<Item>> splitOf;
        Dictionary<int, List<Item>> spentOf;      // empty vessel -> what is left in it once every portion is gone (pot -> used soup pot)
        Dictionary<int, List<Item>> depletedOf;   // item -> the bulk items that turn into it once their single portion is taken (corn -> husked corn)
        HashSet<int> dirtyIds;
        Dictionary<int, List<int>> wrapResults;
        List<Item> allItems;

        void BuildIndexes()
        {
            if (madeBy != null) return;
            madeBy = new Dictionary<int, List<Deriv>>();
            splitOf = new Dictionary<int, List<Item>>();
            depletedOf = new Dictionary<int, List<Item>>(); spentOf = new Dictionary<int, List<Item>>();
            dirtyIds = new HashSet<int>();
            wrapResults = new Dictionary<int, List<int>>();
            allItems = Data.Get<Item>().ToList();
            foreach (var it in allItems)
            {
                if ((it.ItemStorageFlags & ItemStorage.DirtyDish) != 0) dirtyIds.Add(it.ID);
                if (it.DerivedProcesses != null)
                    foreach (var p in it.DerivedProcesses)
                    {
                        if (p.Result == null || p.Process == null) continue;
                        if (!madeBy.TryGetValue(p.Result.ID, out var l)) madeBy[p.Result.ID] = l = new List<Deriv>();
                        l.Add(new Deriv { Src = it, Process = p.Process.ID, Bad = p.IsBad, Wrap = p.RequiresWrapper });
                        if (p.RequiresWrapper && !p.IsBad)
                        {
                            if (!wrapResults.TryGetValue(it.ID, out var wl)) wrapResults[it.ID] = wl = new List<int>();
                            wl.Add(p.Result.ID);
                        }
                    }
                if (it.SplitSubItem != null && it.SplitCount > 1 && it.SplitDepletedItems != null)
                    foreach (var dep in it.SplitDepletedItems)
                    {
                        if (dep == null || dep.DisposesTo == null || dep.SplitSubItem != null || dep.DisposesTo.ID == dep.ID) continue;
                        if (!spentOf.TryGetValue(dep.DisposesTo.ID, out var sl)) spentOf[dep.DisposesTo.ID] = sl = new List<Item>();
                        if (!sl.Contains(dep)) sl.Add(dep);
                    }
                if (it.SplitSubItem != null && it.SplitCount == 1 && it.SplitDepletedItems != null)
                    foreach (var dep in it.SplitDepletedItems)
                    {
                        if (dep == null || dep.ID == it.SplitSubItem.ID) continue;
                        if (!depletedOf.TryGetValue(dep.ID, out var dl)) depletedOf[dep.ID] = dl = new List<Item>();
                        dl.Add(it);
                    }
                if (it.SplitSubItem != null)
                {
                    if (!splitOf.TryGetValue(it.SplitSubItem.ID, out var l)) splitOf[it.SplitSubItem.ID] = l = new List<Item>();
                    l.Add(it);
                }
            }
            Log($"indexes built: {allItems.Count} items, {madeBy.Count} derivable, {dirtyIds.Count} dirty types");
        }

        // ---------- world snapshot ----------
        public List<Appl> Appls = new List<Appl>();

        public void Snapshot()
        {
            var em = EntityManager;
            solved = false;
            returnCounterKnown = false;
            Appls.Clear();
            foreach (var e in AllAppliances())
            {
                var a = new Appl { E = e, Pos = PosOf(e) };
                a.Id = em.GetComponentData<CAppliance>(e).ID;
                Data.TryGet<Appliance>(a.Id, out a.Def);
                a.Name = a.Def != null ? a.Def.name : "#" + a.Id;
                a.HasHolder = em.HasComponent<CItemHolder>(e);
                a.IsProvider = em.HasComponent<CItemProvider>(e);
                if (a.IsProvider) a.Prov = em.GetComponentData<CItemProvider>(e);
                // the Dirty Plate Stack: a provider (no item holder) that stores dirty dishes
                a.IsDirtyStack = a.IsProvider && em.HasComponent<CDynamicItemProvider>(e) && (em.GetComponentData<CDynamicItemProvider>(e).StorageFlags & ItemStorage.DirtyDish) != 0;
                a.IsExternalBin = em.HasComponent<CApplianceExternalBin>(e);
                a.IsTable = em.HasComponent<CApplianceTable>(e);
                a.IsBin = em.HasComponent<CApplianceBin>(e);
                a.IsSink = em.HasComponent<CApplianceSinkBin>(e);
                a.HasStorage = em.HasComponent<CItemStorage>(e);
                a.IsConveyor = em.HasComponent<CConveyPushItems>(e) || em.HasComponent<CAutomatedInteractor>(e);
                a.NeedsActivation = em.HasComponent<CRequiresActivation>(e);
                a.Held = HeldBy(e);
                a.HeldId = a.Held != Entity.Null && em.HasComponent<CItem>(a.Held) ? em.GetComponentData<CItem>(a.Held).ID : 0;
                Appls.Add(a);
            }
        }

        Appl AppOf(Entity e) => Appls.FirstOrDefault(a => a.E == e);

        bool IsStash(Appl a)
        {
            if (!a.HasHolder || a.IsProvider || a.IsTable || a.IsBin || a.IsSink || a.HasStorage || a.IsConveyor || a.Def == null) return false;
            foreach (var p in a.Def.Processes ?? new List<Appliance.ApplianceProcesses>())
                if (p.IsAutomatic) return false;
            return true;
        }

        /// <summary>Topping/extra ingredient ids that a stocked (loose) item must NOT contain, set per order.</summary>
        HashSet<int> banToppings = new HashSet<int>();

        // The game's own check also calls an emptied stack available. Maximum 0 is a crate that never runs out.
        static bool Stocked(CItemProvider p) => p.ProvidedItem != 0 && (p.Available > 0 || p.Maximum <= 0);

        // Always the same contents, whoever made it: a pot of it that is still standing around serves any order.
        bool SameEveryTime(Item it, int depth = 0)
        {
            if (it == null || depth > 8) return false;
            if (!(it is ItemGroup g)) return true;
            var sets = (g.DerivedSets ?? new List<ItemGroup.ItemSet>()).Where(s => !s.OrderingOnly).ToList();
            if (sets.Count > 0) return sets.All(s => s.Min >= s.Items.Count && s.Items.All(m => SameEveryTime(m, depth + 1)));
            return madeBy.TryGetValue(it.ID, out var made) && made.Any(d => !d.Bad) && made.Where(d => !d.Bad).All(d => d.Src.ID != it.ID && SameEveryTime(d.Src, depth + 1));
        }

        int Copies(int item) => Appls.Count(a => a.HeldId == item && a.HasHolder && !a.IsTable && !a.IsProvider && !a.IsBin && !a.IsSink);
        // A counter with a full pot that can be spared: a second one of the same food, or food no open order asks for.
        bool HoldsSpareVessel(Appl a, int vessel)
        {
            if (a.HeldId == 0 || a.HeldId == vessel || !a.HasHolder || a.IsTable || a.IsProvider || a.IsBin || a.IsSink || Reserved.Contains(a.E)
                || AheadCooking(a) || CookStockClaimed(a) || !Reachable(a) || !Data.TryGet<Item>(a.HeldId, out var food)
                || food.DisposesTo == null || food.DisposesTo.ID != vessel || food.SplitSubItem == null || food.SplitCount < 2) return false;
            int asked = OrdersFor(food.SplitSubItem.ID);
            return HelpRules.SparePot(Copies(a.HeldId), food.SplitCount, asked) || (!orderWanted.Contains(food.SplitSubItem.ID) && !orderWanted.Contains(a.HeldId) && !OrdersWant(food.SplitSubItem.ID));
        }

        int VesselOf(int item) => Data.TryGet<Item>(item, out var i) && i.DisposesTo != null && i.DisposesTo.ID != item
            && Appls.Any(a => a.IsProvider && a.Prov.Maximum > 0 && (a.Prov.ProvidedItem == i.DisposesTo.ID || a.Prov.DefaultProvidedItem == i.DisposesTo.ID)) ? i.DisposesTo.ID : 0;
        bool WholePot(int item) => Data.TryGet<ItemGroup>(item, out var g) && g.DerivedProcesses != null && SameEveryTime(g)
            && g.DerivedProcesses.Any(p => !p.IsBad && !p.RequiresWrapper && p.Result != null && VesselOf(p.Result.ID) != 0);
        // A filled pot that was put down because the hob was taken: everything is in it, it only has to be cooked.
        bool WholeUncookedPot(Appl a)
        {
            if (a.Held == Entity.Null || !WholePot(a.HeldId) || !Data.TryGet<ItemGroup>(a.HeldId, out var g)) return false;
            var inside = FrozenComponents(a.Held); var needed = Slots(g).SelectMany(s => s.Members).ToList();
            return needed.Count > 0 && needed.All(m => inside.Any(c => OrderMember(c, m)));
        }
        bool LooseOk(Appl a)
        {
            if (a.HeldId == MushroomPolicy.RawBroth && !MushroomPolicy.Complete(a.HeldId, FrozenComponents(a.Held))) return false;
            if (a.HeldId == BroccoliPolicy.RawPot && !BroccoliPolicy.Complete(a.HeldId, FrozenComponents(a.Held))) return false;
            if (orderWanted != null && !WholeUncookedPot(a) && Data.TryGet<ItemGroup>(a.HeldId, out var stockedGroup)
                && a.HeldId != -1293050650 && !(stockedGroup.SplitSubItem != null && stockedGroup.SplitCount > 1 && SameEveryTime(stockedGroup))
                && a.HeldId != BroccoliPolicy.CookedPot && a.HeldId != MushroomPolicy.CookedPot
                && ((stockedGroup.DerivedSets != null && stockedGroup.DerivedSets.Count > 0) || splitOf.ContainsKey(a.HeldId)
                    || madeBy.ContainsKey(a.HeldId))) return false;
            if (a.HeldId == TacoPrep.Tray && !TacoPrep.IsComplete(a.HeldId, TacoComponents(a.Held))) return false;
            if (banToppings.Count == 0 || a.Held == Entity.Null || !EntityManager.HasComponent<CItem>(a.Held)) return true;
            var il = EntityManager.GetComponentData<CItem>(a.Held).Items;
            for (int i = 0; i < il.Count; i++) if (banToppings.Contains(il[i])) return false;
            return true;
        }

        Entity FreeStash(Vector3 near, Entity avoid = default) => BestStash(new[] { near }, avoid);

        /// <summary>Free counter that minimises total walking distance to all the given points.</summary>
        Entity BestStash(IEnumerable<Vector3> pts, Entity avoid = default)
        {
            var list = pts.ToList();
            if (list.Count == 0) list.Add(MyPos);
            var outputCells = new HashSet<Vector2Int>(cfg.AllOutputCells);
            Appl best = null, bestMarked = null; float bd = 1e9f, bdm = 1e9f;
            foreach (var a in Appls)
            {
                if (!IsStash(a) || a.Held != Entity.Null || Reserved.Contains(a.E) || a.E == avoid || ServerBuffet(a) || IsReturnCounter(a)) continue;
                var cell = Nav.Cell(a.Pos);
                if (outputCells.Contains(cell)) continue;          // reserved for finished products
                if (!Reachable(a)) continue;
                float d = 0;
                foreach (var p in list) d += Mathf.Abs(a.Pos.x - p.x) + Mathf.Abs(a.Pos.z - p.z);
                if (d < bd) { bd = d; best = a; }
                if (cfg.Stash.Contains(cell) && d < bdm) { bdm = d; bestMarked = a; }
            }
            if (parkedPlates.Count > 0) CounterMissed(list, bd);
            var pick = bestMarked ?? best;                          // counters you marked as STASH win
            return pick != null ? pick.E : Entity.Null;
        }

        // A pot that is already on the hob is still such a piece: the rest of the work begins when it is done.
        bool CooksUnattended(Node n) => n != null && (n.Kind == NK.Await || (n.Kind == NK.Process && IsAutoProcess(n.Child.Item, n.Process)) || CooksUnattended(n.Child) || n.Parts.Any(CooksUnattended));
        // Broth belongs to the shared pots only while it becomes mushroom sauce; for a soup it is ordinary cooking.
        static bool OwnScheduler(int item, bool sauce) => item == MeatDecision.Raw || MeatDecision.Steak(item)
            || item == BroccoliPolicy.RawPot || item == BroccoliPolicy.CookedPot || (sauce && (item == MushroomPolicy.RawBroth || item == MushroomPolicy.CookedBroth))
            || item == MushroomPolicy.RawSauce || item == MushroomPolicy.CookedPot || item == TacoPrep.Tray || item == -1293050650 || item == -908710218;
        // An ingredient straight from its crate is nobody's job yet: meat for a soup is not a steak.
        bool HasOwnScheduler(Node n, bool sauce) => n != null && ((n.Kind != NK.Fetch && OwnScheduler(n.Item, sauce)) || HasOwnScheduler(n.Child, sauce) || n.Parts.Any(p => HasOwnScheduler(p, sauce)));
        // Food that is already cooking and gets something added before it cooks on. Read from the recipe, whatever the dish is.
        // A portion cut from a bigger item needs the pot in the hand, so it is left to the usual way.
        static List<Node> AddedToPot(Node node, out Node pot)
        {
            pot = null; var mix = node?.Child;
            if (node == null || node.Kind != NK.Process || mix == null || mix.Kind != NK.Compose || mix.Parts.Count < 2) return null;
            // The cooked food has to be the base itself. If it goes into another pot, that pot is what has to be carried.
            if (mix.Parts[0].Kind != NK.Await) return null;
            pot = mix.Parts[0]; var rest = mix.Parts.Skip(1).ToList();
            return rest.All(p => p.Kind == NK.Fetch || p.Kind == NK.Pickup || p.Kind == NK.Process) ? rest : null;
        }
        int FreeStashCount() { var oc = new HashSet<Vector2Int>(cfg.AllOutputCells); return Appls.Count(a => IsStash(a) && a.Held == Entity.Null && !ServerBuffet(a) && !IsReturnCounter(a) && !Reserved.Contains(a.E) && !oc.Contains(Nav.Cell(a.Pos)) && Reachable(a)); }

        /// <summary>Positions of the appliances a recipe node will walk to (for choosing where to work).</summary>
        List<Vector3> NodePositions(Node n)
        {
            var l = new List<Vector3>();
            void W(Node k)
            {
                if (k.Kind == NK.Fetch && k.Provider != Entity.Null && EntityManager.Exists(k.Provider)) l.Add(PosOf(k.Provider));
                if (k.Kind == NK.Pickup && k.Holder != Entity.Null && EntityManager.Exists(k.Holder)) l.Add(PosOf(k.Holder));
                if (k.Child != null) W(k.Child);
                foreach (var p in k.Parts) W(p);
            }
            W(n);
            return l;
        }

        bool Reachable(Appl a) => !OnFire(a.E) && nav.StandingCells(a.Pos).Count > 0;

        public static Node Clone(Node n)
        {
            if (n == null) return null;
            var c = new Node { Kind = n.Kind, Item = n.Item, Provider = n.Provider, Holder = n.Holder, Process = n.Process, Cost = n.Cost, Aux = n.Aux, Child = Clone(n.Child) };
            foreach (var p in n.Parts) c.Parts.Add(Clone(p));
            return c;
        }

        System.Text.StringBuilder explainSb;
        void ExLog(string t) { if (explainSb != null) explainSb.AppendLine(t); else Log(t); }

        public void Explain(int x, int depth, HashSet<int> seen)
        {
            if (depth > 4 || !seen.Add(x)) return;
            string pad = new string(' ', depth * 2);
            var n = Plan(x, new HashSet<int>(), 0);
            ExLog($"{pad}[{(n != null ? "ok" : "FAIL")}] {Dump.Name(x)}");
            if (n != null) return;
            if (Data.TryGet<Item>(x, out var it))
            {
                if (it is ItemGroup g)
                    foreach (var set in g.DerivedSets ?? new List<ItemGroup.ItemSet>())
                        foreach (var m in set.Items) { if (Plan(m.ID, new HashSet<int>(), 0) == null && (set.IsMandatory || set.Min > 0)) Explain(m.ID, depth + 1, seen); }
                if (madeBy.TryGetValue(x, out var ds))
                    foreach (var d in ds) { ExLog($"{pad}  made by {Dump.Name(d.Src.ID)} via {Dump.Name(d.Process)} bad={d.Bad} wrap={d.Wrap} ws={(FindWorkstation(d.Src.ID, d.Process, out _) != null)}"); }
                if (splitOf.TryGetValue(x, out var ps)) foreach (var pr in ps) ExLog($"{pad}  split of {Dump.Name(pr.ID)}");
            }
        }

        /// <summary>All optional (topping-like) ingredient ids in a recipe: optional set members and their cooked/wrapped forms.</summary>
        HashSet<int> ToppingsOf(Node n)
        {
            var res = new HashSet<int>();
            void Walk(Node k)
            {
                if (k.Kind == NK.Compose && Data.TryGet<ItemGroup>(k.Item, out var g))
                    foreach (var set in g.DerivedSets ?? new List<ItemGroup.ItemSet>())
                    {
                        if (set.OrderingOnly || set.IsMandatory || set.Min > 0) continue;
                        foreach (var m in set.Items)
                        {
                            res.Add(m.ID);
                            if (wrapResults.TryGetValue(m.ID, out var wr2)) foreach (var r2 in wr2) res.Add(r2);
                        }
                    }
                if (k.Child != null) Walk(k.Child);
                foreach (var p in k.Parts) Walk(p);
            }
            Walk(n);
            return res;
        }

        bool MatchesExtra(int member, int extra)
        {
            if (member == extra) return true;
            if (madeBy.TryGetValue(member, out var mdv)) foreach (var dd in mdv) if (!dd.Bad && !dd.Wrap && dd.Src.ID == extra) return true;
            if (madeBy.TryGetValue(extra, out var ds)) foreach (var d in ds) if (d.Wrap && d.Src.ID == member) return true;
            return false;
        }

        /// <summary>Add a requested extra ingredient to the right sub-recipe (e.g. mushroom goes onto the raw pizza before baking).</summary>
        bool AddExtra(Node n, int extra)
        {
            if (n.Kind == NK.Fetch || n.Kind == NK.Pickup) return false;
            if (n.Kind == NK.Compose && Data.TryGet<ItemGroup>(n.Item, out var g))
                foreach (var set in g.DerivedSets ?? new List<ItemGroup.ItemSet>())
                {
                    if (set.OrderingOnly) continue;
                    foreach (var m in set.Items)
                    {
                        if (!MatchesExtra(m.ID, extra)) continue;
                        var pn = Plan(m.ID, new HashSet<int>(), 0);
                        if (pn == null) continue;
                        n.Parts.Add(pn);
                        n.Cost += pn.Cost;
                        return true;
                    }
                }
            foreach (var part in n.Parts) if (AddExtra(part, extra)) return true;
            if (n.Child != null)
            {
                if (n.Child.Kind == NK.Pickup)
                {
                    var fresh = Plan(n.Child.Item, new HashSet<int>(), 0, noLoose: true);
                    if (fresh != null) n.Child = fresh;
                }
                if (AddExtra(n.Child, extra)) return true;
            }
            return false;
        }

        // Exact alternatives are distinct (rare must not match medium). Only wrapper
        // transformations preserve the customer's ingredient choice.
        HashSet<int> orderWanted;
        List<int> orderTokens;   // the same request with repeats kept
        bool OrderMember(int member, int wanted)
        {
            if (member == wanted) return true;
            return wrapResults.TryGetValue(member, out var wrapped) && wrapped.Contains(wanted)
                || wrapResults.TryGetValue(wanted, out wrapped) && wrapped.Contains(member);
        }

        public Node PlanOrder(Order o)
        {
            BuildIndexes();
            banToppings.Clear();
            solved = false;
            if (TryFrozenOrder(o, out var frozen)) return frozen;
            if (TryPartialSteakOrder(o, out var partial)) return partial;
            if (Data.TryGet<Item>(o.ItemId, out var asked) && asked.SatisfiedBy != null && asked.SatisfiedBy.Count > 0)
                return PlanFlavour(o, asked);
            orderTokens = new List<int>(o.Comps ?? new List<int>());
            if (o.ExtraId != 0 && !orderTokens.Contains(o.ExtraId)) orderTokens.Add(o.ExtraId);
            orderWanted = new HashSet<int>(orderTokens);
            try
            {
                var root = Clone(Plan(o.ItemId, new HashSet<int>(), 0));
                if (root == null) return null;
                var inside = Closure(root);
                foreach (var w in orderWanted)
                    if (!inside.Any(i => OrderMember(i, w))) return null;
                if (o.Sides != null && o.Sides.Count > 0)
                {
                    if (root.Kind != NK.Compose)
                        root = new Node { Kind = NK.Compose, Item = o.ItemId,
                            Parts = new List<Node> { root }, Cost = root.Cost };
                    foreach (int sid in o.Sides)
                    {
                        // Side recipes have their own ingredient choices. Do not carry the
                        // main's requested doneness/toppings or cached leaves into them.
                        var mainWanted = orderWanted; var mainTokens = orderTokens;
                        Node side;
                        try
                        {
                            orderWanted = null; orderTokens = null;
                            solved = false;
                            side = Plan(sid, new HashSet<int>(), 0);
                        }
                        finally { orderWanted = mainWanted; orderTokens = mainTokens; solved = false; }
                        if (side == null) return null;
                        root.Parts.Add(Clone(side));
                        root.Cost += side.Cost;
                    }
                }
                return root;
            }
            finally
            {
                orderWanted = null; orderTokens = null;
                banToppings.Clear();
                solved = false;
            }
        }

        // "Chocolate" is ordered as a flavour: any unlocked cake that contains it will do.
        Node PlanFlavour(Order o, Item asked)
        {
            Node best = null;
            var needs = (asked.NeedsIngredients ?? new List<Item>()).Select(i => i.ID).ToList();
            foreach (var cake in asked.SatisfiedBy)
            {
                var plan = PlanOrder(new Order { ItemId = cake.ID, TablePos = o.TablePos, Group = o.Group, Comps = needs, Sides = o.Sides });
                if (plan != null && (best == null || plan.Cost < best.Cost)) best = plan;
            }
            return best;
        }

        // A plain example of each dish for the cookbook, when it only exists as a customer's choice.
        Node PlanExample(Item item)
        {
            var comps = new List<int>();
            if (item is ItemGroup g)
                foreach (var set in g.DerivedSets ?? new List<ItemGroup.ItemSet>())
                    if (!set.OrderingOnly) comps.AddRange(set.Items.Take(Mathf.Max(set.Min, set.IsMandatory ? 1 : 0)).Select(i => i.ID));
            return PlanOrder(new Order { ItemId = item.ID, Comps = comps });
        }

        static List<RecipeOrder.Slot> Slots(ItemGroup g) => (g.DerivedSets ?? new List<ItemGroup.ItemSet>()).Where(x => !x.OrderingOnly)
            .Select(x => new RecipeOrder.Slot { Need = Mathf.Max(x.Min, x.IsMandatory ? 1 : 0), Max = x.Max, Members = x.Items.Select(m => m.ID).ToList() }).ToList();

        // Two trays can share an id and still hold different toppings or flavours.
        bool ContentsFit(Entity held, Node made)
        {
            while (made != null && made.Kind == NK.Process) made = made.Child;
            return made == null || made.Kind != NK.Compose || !Data.TryGet<ItemGroup>(made.Item, out var g)
                || RecipeOrder.ContentsFit(Slots(g), made.Parts.Select(p => p.Item).ToList(), FrozenComponents(held), OrderMember);
        }

        /// <summary>
        /// The game only lets two items merge if the result can still become a valid group (mandatory sets under their
        /// minimum are "impossible"), so e.g. pizza crust + cheese is refused but crust + sauce is fine. Find a valid order.
        /// </summary>
        void OrderParts(ItemGroup g, Node node)
        {
            if (node.Parts.Count < 3) return;
            ItemGroupData gd;
            try { gd = GameData.Main.ItemSetView.GetGroupData(g.ID); } catch { return; }
            bool Valid(List<Node> order) => GameData.Main.ItemSetView.IsGroupSatisfied(gd,
                new ItemList(order.Select(o => o.Item).ToList())) != Satisfaction.Impossible;
            List<Node> Arrange(List<Node> parts, List<Node> after)
            {
                var order = new List<Node>();
                var used = new bool[parts.Count];
                bool Search()
                {
                    if (order.Count == parts.Count)
                    {
                        // slices added at the end have to be accepted too
                        for (int n = 1; n <= after.Count; n++) if (!Valid(order.Concat(after.Take(n)).ToList())) return false;
                        return true;
                    }
                    for (int i = 0; i < parts.Count; i++)
                    {
                        if (used[i] || (order.Count == 0 && i != 0)) continue;
                        order.Add(parts[i]); used[i] = true;
                        if ((order.Count < 2 || Valid(order)) && Search()) return true;
                        order.RemoveAt(order.Count - 1); used[i] = false;
                    }
                    return false;
                }
                return Search() ? order.Concat(after).ToList() : null;
            }
            var plain = node.Parts.Where(p => p.Kind != NK.Split).ToList();
            var splits = node.Parts.Where(p => p.Kind == NK.Split).ToList();
            // Portions normally go on last. A plated roast needs its slice before the sauces.
            var arranged = Arrange(plain, splits) ?? (splits.Count > 0 ? Arrange(node.Parts.ToList(), new List<Node>()) : null);
            if (arranged != null)
            {
                node.Parts.Clear();
                node.Parts.AddRange(arranged);
            }
            else if (plain.Count >= 3) Log("warning: no valid merge order found for " + Dump.Name(g.ID));
        }

        /// <summary>Everything that ends up inside item X's recipe (including the wrapped/cooked variants).</summary>
        HashSet<int> Closure(Node n)
        {
            var set = new HashSet<int>();
            void Walk(Node k)
            {
                set.Add(k.Item);
                if (wrapResults != null && wrapResults.TryGetValue(k.Item, out var wr)) foreach (var r in wr) set.Add(r);
                if (k.Child != null) Walk(k.Child);
                foreach (var p in k.Parts) Walk(p);
            }
            Walk(n);
            return set;
        }

        /// <summary>Filter by the recipe step before ranking appliances. Meat can be chopped or cooked.</summary>
        Appl FindWorkstation(int src, int requiredProcess, out bool auto, bool requireFree = false, Vector3? near = null, bool explore = false, bool requireAutomatic = false)
        {
            auto = false;
            var choices = new List<Appl>();
            var scores = new List<float>();
            var automatic = new List<bool>();
            foreach (var a in Appls)
            {
                if (a.IsConveyor || !a.HasHolder || (a.IsProvider && a.Id != -1609758240) || a.IsTable || a.IsBin || a.Def == null) continue;
                if (!GameData.Main.ProcessesView.GetRelevantProcess(src, a.Id, out var pair) || pair.IsBad
                    || pair.Process != requiredProcess || (requireAutomatic && !pair.IsAutomatic)) continue;
                if (requireFree && (a.Held != Entity.Null || Reserved.Contains(a.E) || IsReturnCounter(a) || ServerBuffet(a) || ClaimedByOther(MealStockClaim(a.E)))) continue;
                if (!Reachable(a)) continue;
                float score = 0;
                if (a.Held == Entity.Null) score += 1;
                var np = near ?? MyPos;
                if (!abstractMode && requireFree && cur != null && (cur.Role == BotRole.Cook || Helping))
                {
                    int steps = CookWalkSteps(a);
                    if (steps < 0) continue;
                    score -= .15f * RouteCost(a, steps, 0);
                }
                else score -= 0.15f * (Mathf.Abs(a.Pos.x - np.x) + Mathf.Abs(a.Pos.z - np.z));
                choices.Add(a); scores.Add(score); automatic.Add(pair.IsAutomatic);
            }
            int selected = machines.Choose(src, requiredProcess, choices.Select(a => a.Id).ToArray(), scores.ToArray(), explore);
            if (selected < 0) return null;
            auto = automatic[selected];
            return choices[selected];
        }

        /// <summary>Analyse every dish once, ahead of time, and write the recipes to cookbook.txt.</summary>
        public void WriteCookbook()
        {
            BuildIndexes();
            abstractMode = true; solved = false;
            var sb = new System.Text.StringBuilder();
            int ok = 0, bad = 0;
            try
            {
                foreach (var d in Data.Get<Dish>().OrderBy(x => x.name))
                    foreach (var mi in d.UnlocksMenuItems)
                    {
                        if (mi.Item == null) continue;
                        var n = Plan(mi.Item.ID, new HashSet<int>(), 0) ?? PlanExample(mi.Item);
                        sb.AppendLine("=== " + d.name + " -> " + mi.Item.name + " (" + mi.Phase + ")");
                        if (n == null)
                        {
                            sb.AppendLine("  NO PLAN - why:");
                            explainSb = sb;
                            try { Explain(mi.Item.ID, 2, new HashSet<int>()); } finally { explainSb = null; }
                            bad++;
                        }
                        else { sb.Append(n.Describe(1)); ok++; }
                    }
            }
            finally { abstractMode = false; solved = false; }
            System.IO.File.WriteAllText(System.IO.Path.Combine(Dump.Dir, "cookbook.txt"), sb.ToString());
            Log($"cookbook written: {ok} dishes planned, {bad} without a plan");
        }

        // ---------- misc queries ----------
        public int HeldIdOf(Entity holder)
        {
            var h = HeldBy(holder);
            return h != Entity.Null && EntityManager.HasComponent<CItem>(h) ? EntityManager.GetComponentData<CItem>(h).ID : 0;
        }

        public List<int> MenuItems()
        {
            var res = new List<int>();
            using (var q = EntityManager.CreateEntityQuery(typeof(CMenuItem)))
            using (var cs = q.ToComponentDataArray<CMenuItem>(Allocator.TempJob))
                foreach (var c in cs) if (c.Item != 0 && !res.Contains(c.Item)) res.Add(c.Item);
            return res;
        }

        public struct Order { public int ItemId; public Vector3 TablePos; public Entity Group; public int ExtraId; public List<int> Comps; public List<int> Sides; public int Key => unchecked((ItemId * 31 + ExtraId) * 397 ^ TablePos.GetHashCode()
            ^ (Comps?.Aggregate(0, (key, id) => key * 31 + id) ?? 0)
            ^ (Sides?.Aggregate(0, (key, id) => key * 37 + id) ?? 0)); }

        /// <summary>Unserved orders with the table position they must be served to. Side orders are attached to the main at the same seat.</summary>
        public List<Order> PendingOrders()
        {
            var res = new List<Order>();
            var em = EntityManager;
            using (var q = em.CreateEntityQuery(typeof(CDisplayedItem)))
            using (var ents = q.ToEntityArray(Allocator.TempJob))
                foreach (var e in ents)
                {
                    var buf = em.GetBuffer<CDisplayedItem>(e);
                    var mains = new List<int>(); var sideIdx = new List<int>();
                    for (int i = 0; i < buf.Length; i++)
                    {
                        var d = buf[i];
                        if (d.IsComplete || d.ItemID == 0) continue;
                        if (d.IsSide) sideIdx.Add(i); else mains.Add(i);
                    }
                    var usedSides = new HashSet<int>();
                    foreach (int mi in mains)
                    {
                        var d = buf[mi];
                        var comps = new List<int>();
                        if (d.Item != Entity.Null && em.Exists(d.Item) && em.HasComponent<CItem>(d.Item))
                        {
                            var il = em.GetComponentData<CItem>(d.Item).Items;
                            for (int k = 0; k < il.Count; k++) if (il[k] != 0 && il[k] != d.ItemID) comps.Add(il[k]);
                        }
                        var sides = new List<int>();
                        // Required sides are part of the customer's meal identity even
                        // when automatic side preparation is disabled.
                        foreach (int si in sideIdx)
                            if (!usedSides.Contains(si) && (buf[si].SeatPosition - d.SeatPosition).magnitude < 0.6f) { sides.Add(buf[si].ItemID); usedSides.Add(si); }
                        res.Add(new Order { ItemId = d.ItemID, TablePos = d.TablePosition, Group = e, ExtraId = d.ExtraID, Comps = comps, Sides = sides });
                    }
                    if (cfg.ServeSides)
                        foreach (int si in sideIdx)
                            if (!usedSides.Contains(si))
                                res.Add(new Order { ItemId = buf[si].ItemID, TablePos = buf[si].TablePosition, Group = e, ExtraId = 0, Comps = new List<int>(), Sides = new List<int>() });   // a side on its own
                }
            return res;
        }

        public List<int> SideItems()
        {
            var res = new List<int>();
            using (var q = EntityManager.CreateEntityQuery(typeof(CMenuItem)))
            using (var cs = q.ToComponentDataArray<CMenuItem>(Allocator.TempJob))
                foreach (var c in cs) if (c.Item != 0 && c.Phase == MenuPhase.Side && !res.Contains(c.Item)) res.Add(c.Item);
            return res;
        }

        public int LastDirtyOutOfReach;

        /// <summary>The nearest reachable holder / table / stack that holds a dirty dish.</summary>
        public Entity FindDirty(out int id, bool includeRacks = true)
        {
            id = 0;
            BuildIndexes();
            Entity best = Entity.Null; float bd = 1e9f; int bestId = 0;
            LastDirtyOutOfReach = 0;
            foreach (var a in Appls)
            {
                if (a.IsSink || a.IsBin) continue;
                if (!a.HasHolder && !a.IsDirtyStack) continue;
                if (!includeRacks && IsRackAppl(a)) continue;

                int found = 0;
                if (a.IsProvider && a.Prov.ProvidedItem != 0 && a.Prov.Available > 0 && dirtyIds.Contains(a.Prov.ProvidedItem)) found = a.Prov.ProvidedItem;
                else if (a.HeldId != 0 && dirtyIds.Contains(a.HeldId)) found = a.HeldId;
                else if (a.HasStorage && EntityManager.HasComponent<CItemStored>(a.E))
                {
                    var buf = EntityManager.GetBuffer<CItemStored>(a.E);
                    for (int i = 0; i < buf.Length && found == 0; i++)
                    {
                        var it = buf[i].StoredItem;
                        if (it != Entity.Null && EntityManager.Exists(it) && EntityManager.HasComponent<CItem>(it))
                        {
                            int cid = EntityManager.GetComponentData<CItem>(it).ID;
                            if (dirtyIds.Contains(cid)) found = cid;
                        }
                    }
                }
                if (found == 0) continue;
                if (!Reachable(a)) { LastDirtyOutOfReach++; continue; }
                float d = (a.Pos - MyPos).sqrMagnitude;
                if (d < bd) { bd = d; best = a.E; bestId = found; }
            }
            id = bestId;
            return best;
        }
    }
}
