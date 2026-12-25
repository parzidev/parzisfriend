using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        /// <summary>Take one portion from the bulk item on source, into an empty hand or onto what we hold. Works for every dish.</summary>
        IEnumerable<int> TakePortion(Entity source, int parent, int portion)
        {
            R = false;
            if (HeldIdOf(source) != parent || OnFire(source)) yield break;
            // A teammate at the same pot is done in a moment.
            foreach (var step in WaitFor(() => !agents.Any(a => a != cur && a.Reserved.Contains(source)), 3f)) yield return step;
            if (!R || HeldIdOf(source) != parent) { R = false; yield break; }
            var hand = MyHeld(); int before = ItemId(hand);
            string contents = Dump.DescribeItem(EntityManager, hand);
            bool Taken() => PortionRule.Taken(before, ItemId(MyHeld()), Dump.DescribeItem(EntityManager, MyHeld()) != contents, parent, portion);
            bool merges = false, blocked = false; var pot = HeldBy(source);
            if (EntityManager.HasComponent<CSplittableItem>(pot))
            {
                var split = EntityManager.GetComponentData<CSplittableItem>(pot);
                merges = split.AllowMergeSplit; blocked = split.PreventExplicitSplit;
            }
            // The game's own data gives the first guess; what really works, and how fast, is learned.
            bool actFirst = PortionRule.UseAct(before == 0, merges, blocked);
            var ways = new List<string>();
            if (!blocked) ways.Add("act");
            if (before != 0 || blocked) ways.Add("grab");      // with an empty hand Grab would carry the whole pot away
            string context = "portion:" + parent + ":" + (before == 0 ? "hand" : "plate");
            int first = Methods().Choose(context, ways, ways.Select(w => (w == "act") == actFirst ? 3.0 : 6.0).ToList());
            string used = "";
            bool added = Reserved.Add(source);
            try
            {
                foreach (var way in new[] { ways[first] }.Concat(ways.Where((w, i) => i != first)))
                {
                    if (ItemId(MyHeld()) != before || HeldIdOf(source) != parent || OnFire(source)) break;
                    foreach (var step in CookGo(source)) yield return step;
                    if (!R) break;
                    float began = Now; used = way;
                    if (way == "act")
                        foreach (var step in Work(source, () => Taken() || HeldIdOf(source) != parent, 10f)) yield return step;
                    else
                        for (int i = 0; i < 3 && !Taken() && !OnFire(source) && HeldIdOf(source) == parent; i++)
                        {
                            foreach (var step in Grab(source)) yield return step;
                            if (!Taken()) foreach (var step in Pause(.8f)) yield return step;
                        }
                    Methods().Observe(context, way, Now - began, Taken());
                    if (Taken()) break;
                }
                if (before == 0 && ItemId(MyHeld()) == parent && HeldBy(source) == Entity.Null)
                    foreach (var step in PutOn(source)) yield return step;
                R = Taken();
                Log("portion " + Dump.Name(portion) + " by " + used + ": holding " + Dump.DescribeItem(EntityManager, MyHeld()) + " ok=" + R);
            }
            finally { if (added) Reserved.Remove(source); }
        }
    }
}
