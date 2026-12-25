// Runs the production solver over every menu item and every orderable variant in a gamedata.txt dump.
// usage: RecipeTests.exe gamedata.txt [cookbook output folder] [item to explain] [workload.tsv to append]
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KitchenData;
using UnityEngine;
namespace ChefBot
{
    public partial class ChefBotSystem
    {
        internal Node TestOrder(int item, List<int> comps)
        {
            abstractMode = true; solved = false;
            try { return PlanOrder(new Order { ItemId = item, Comps = comps }); }
            finally { abstractMode = false; solved = false; }
        }
        // Components a finished plan really puts together, following pots/woks and portions to their contents.
        internal List<int> TestContents(Node n)
        {
            if (n.Kind == NK.Compose || n.Kind == NK.Frozen) return n.Parts.SelectMany(TestContents).Concat(new[] { n.Item }).ToList();
            return new List<int> { n.Item }.Concat(n.Child == null ? new List<int>() : TestContents(n.Child)).ToList();
        }
        // step rows: id, hands, cook, burn, portions, needs. The last row (cook = 0, portions = 1) is the plate itself.
        // Hands are split into walks (scaled per kitchen) and fixed work.
        internal string TestWork(Node root)
        {
            var steps = new List<(string key, int walks, float work, float cook, float burn, int portions, List<int> needs)>();
            float Duration(int from, int process, int to, bool bad) => Data.TryGet<Item>(from, out var i)
                ? i.DerivedProcesses.Where(p => p.Process.ID == process && p.IsBad == bad && (bad || p.Result?.ID == to)).Select(p => p.Duration).FirstOrDefault() : 0;
            bool Auto(int process) => new[] { 1972879238, -1316622579, 1393363605, -1853370850 }.Contains(process);
            string Key(Node n) => n.Kind + ":" + n.Item + "(" + (n.Child == null ? "" : Key(n.Child)) + string.Join(",", n.Parts.Select(Key).OrderBy(x => x)) + ")";
            void Walk(Node n, ref int walks, ref float work, List<int> needs)
            {
                switch (n.Kind)
                {
                    case NK.Fetch: case NK.Pickup: walks++; return;
                    case NK.Compose: case NK.Frozen: foreach (var p in n.Parts) Walk(p, ref walks, ref work, needs); walks += Math.Max(0, n.Parts.Count - 1); return;
                    case NK.Split: needs.Add(Stock(n.Child, Data.TryGet<Item>(n.Child.Item, out var it) && it.SplitSubItem != null ? Math.Min(8, it.SplitCount) : 1)); walks++; return;
                    case NK.Process when Auto(n.Process): needs.Add(Stock(n, 1)); walks++; return;
                    default: Walk(n.Child, ref walks, ref work, needs); walks++; work += Duration(n.Child.Item, n.Process, n.Item, false) / .75f; return;
                }
            }
            int Stock(Node n, int portions)
            {
                string key = Key(n); int at = steps.FindIndex(s => s.key == key); if (at >= 0) return at;
                int walks = 1; float work = 0, cook = 0, burn = 0; var needs = new List<int>();
                if (n.Kind == NK.Process && Auto(n.Process))
                {
                    // rare -> medium -> well done is one stay on the hob
                    var from = n; while (from.Kind == NK.Process && from.Process == n.Process) { cook += Duration(from.Child.Item, from.Process, from.Item, false); from = from.Child; }
                    burn = Duration(n.Item, n.Process, 0, true); if (burn == 0) burn = Data.TryGet<Item>(n.Item, out var i) ? i.DerivedProcesses.Where(p => p.Process.ID == n.Process && !p.RequiresWrapper).Select(p => p.Duration).FirstOrDefault() : 0;
                    Walk(from, ref walks, ref work, needs);
                }
                else Walk(n, ref walks, ref work, needs);
                steps.Add((key, walks, work, cook, burn, portions, needs)); return steps.Count - 1;
            }
            int w = 1; float f = 0; var last = new List<int>(); Walk(root, ref w, ref f, last); steps.Add(("plate", w, f, 0, 0, 1, last));
            var c = System.Globalization.CultureInfo.InvariantCulture;
            return string.Join("|", steps.Select(s => string.Format(c, "{0};{1:0.##};{2:0.##};{3:0.##};{4};{5};{6}", s.walks, s.work, s.cook, s.burn, s.portions, string.Join(",", s.needs), Hash(s.key))));
        }
        static uint Hash(string s) { uint h = 2166136261; foreach (char ch in s) h = unchecked((h ^ ch) * 16777619); return h; }
        internal bool TestSame(int a, int b) => OrderMember(a, b);
    }
    static class RecipeTests
    {
        static IEnumerable<List<int>> Pick(List<int> items, int min, int max)
        {
            var seen = new HashSet<string>();
            for (int bits = 0; bits < 1 << items.Count; bits++)
            {
                var l = items.Where((x, i) => (bits & (1 << i)) != 0).ToList();
                if (l.Count >= min && l.Count <= max && seen.Add(string.Join(",", l.OrderBy(x => x)))) yield return l;
            }
        }
        // Customers order plated forms; a set listing raw and cooked forms of one food accepts a single one of them.
        static IEnumerable<List<int>> Orders(ItemGroup g)
        {
            IEnumerable<List<int>> all = new[] { new List<int>() };
            foreach (var set in g.DerivedSets.Where(s => !s.OrderingOnly))
            {
                int min = Math.Max(set.Min, set.IsMandatory ? 1 : 0);
                var options = Pick(set.Items.Select(i => i.ID).ToList(), min, set.Max).ToList();
                all = all.SelectMany(a => options.Select(o => a.Concat(o).ToList())).Take(400).ToList();
            }
            return all;
        }
        static int Main(string[] a)
        {
            GameData.Load(a[0]);
            var bot = new ChefBotSystem();
            if (a.Length > 1) { Dump.Dir = a[1]; bot.WriteCookbook(); Console.WriteLine(ChefBotSystem.LastLog); }
            int ok = 0, bad = 0; var failed = new SortedDictionary<string, string>();
            foreach (var item in GameData.Main.Get<Dish>().SelectMany(d => d.UnlocksMenuItems).Select(m => m.Item).Distinct().OrderBy(i => i.name))
            {
                var orders = item is ItemGroup g ? Orders(g).ToList() : new List<List<int>> { new List<int>() };
                if (FrozenRecipe.IsFrozen(item.ID)) continue;   // covered by FrozenRecipeTests
                if (a.Length > 3)
                {
                    var some = orders.Select(o => bot.TestOrder(item.ID, o)).Where(p => p != null).ToList();
                    foreach (var p in some.Where((x, i) => i % Math.Max(1, some.Count / 8) == 0).Take(8))
                        File.AppendAllText(a[3], item.name + "\t" + bot.TestWork(p) + "\n");
                }
                int good = 0; string first = null;
                foreach (var order in orders)
                {
                    var plan = bot.TestOrder(item.ID, order);
                    string why = plan == null ? "no plan" : null;
                    if (plan != null)
                    {
                        var have = bot.TestContents(plan);
                        foreach (var want in order.GroupBy(x => x))
                            if (have.Count(h => bot.TestSame(h, want.Key)) < want.Count()) { why = "misses " + Dump.Name(want.Key); break; }
                        // an unordered optional ingredient would make the plate wrong
                        if (why == null && item is ItemGroup grp)
                        {
                            var parts = plan.Kind == NK.Compose ? plan.Parts.Select(p => p.Item).ToList() : new List<int>();
                            if (order.Count > 0 && plan.Kind == NK.Compose && plan.Item == item.ID && parts.Count > order.Count) why = "extra parts " + string.Join("+", parts.Select(Dump.Name));
                        }
                    }
                    if (why != null && a.Length > 2 && item.name == a[2] && first == null) Console.WriteLine(plan?.Describe());
                    if (why == null) good++; else if (first == null) first = why + " for [" + string.Join(", ", order.Select(Dump.Name)) + "]";
                }
                ok += good; bad += orders.Count - good;
                if (first != null) failed[item.name] = good + "/" + orders.Count + "  " + first;
            }
            foreach (var f in failed) Console.WriteLine("FAIL " + f.Key + " " + f.Value);
            foreach (var w in ChefBotSystem.Warnings) Console.WriteLine(w);
            Console.WriteLine("orders ok=" + ok + " failed=" + bad + " items failed=" + failed.Count);
            return bad == 0 ? 0 : 1;
        }
    }
}
