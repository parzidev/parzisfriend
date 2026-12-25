using System.Collections.Generic;
using System.Linq;
namespace ChefBot
{
    // Only what a test puts on the hob is cooking while recipes are being planned.
    public partial class ChefBotSystem
    {
        internal readonly HashSet<int> TestCooking = new HashSet<int>();
        void AheadLeaves(Dictionary<int, Opt> awaited) { foreach (int id in TestCooking) awaited[id] = new Opt { Kind = NK.Await, Cost = 1 }; }
        // Every food that cooks alone in a plan, and whether the plan still counts as work in pieces once it is on the hob.
        internal IEnumerable<string> TestOnHob(int item, List<int> comps)
        {
            TestCooking.Clear(); var pots = new HashSet<int>();
            void Look(Node n) { if (n == null) return; if (n.Kind == NK.Process && IsAutoProcess(n.Child.Item, n.Process)) pots.Add(n.Item); Look(n.Child); foreach (var p in n.Parts) Look(p); }
            Look(TestOrder(item, comps));
            foreach (int pot in pots)
            {
                TestCooking.Clear(); TestCooking.Add(pot); var plan = TestOrder(item, comps); TestHobs++;
                void Find(Node n)
                {
                    if (n == null) return;
                    var add = AddedToPot(n, out var p); bool mix = n.Kind == NK.Process && IsAutoProcess(n.Child.Item, n.Process) && n.Child.Kind == NK.Compose && n.Child.Parts.Any(x => x.Kind == NK.Await);
                    if (mix) TestFills.Add((add != null ? "fill " : "carry ") + Dump.Name(n.Child.Item) + " = " + string.Join(" + ", n.Child.Parts.Select(x => x.Kind + " " + Dump.Name(x.Item))));
                    Find(n.Child); foreach (var x in n.Parts) Find(x);
                }
                Find(plan);
                if (plan != null && !CooksUnattended(plan)) yield return Dump.Name(pot) + " on the hob makes the cook wait for " + Dump.Name(item);
            }
            TestCooking.Clear();
        }
        // Can this dish be started ahead and left alone? Steaks have their own scheduler, a soup with meat in it does not.
        internal bool TestPieces(int item) { TestCooking.Clear(); var plan = TestOrder(item, new List<int>()); return plan != null && CooksUnattended(plan) && !HasOwnScheduler(plan, false); }
        bool IsAutoProcess(int src, int process) => process == 1972879238 || process == -1316622579 || process == 1393363605 || process == -1853370850;   // hob, oven and the like
        internal int TestHobs; internal readonly SortedSet<string> TestFills = new SortedSet<string>();
        bool AheadCooking(Appl a) => false;
    }
}
