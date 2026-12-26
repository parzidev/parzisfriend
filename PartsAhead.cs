using System.Collections.Generic;
using System.Linq;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    // What a dish needs from the knife or the bowl alone can lie ready before anybody orders it. Free hands make it:
    // the cook while the pots cook, the dishwasher while the cook is busy. The recipes say which parts these are.
    public partial class ChefBotSystem
    {
        bool ByHand(Node n) => n != null && (n.Kind == NK.Fetch || (n.Kind == NK.Process && n.Child != null && !IsAutoProcess(n.Child.Item, n.Process) && ByHand(n.Child)));
        IEnumerable<Node> HandParts(Node n)
        {
            if (n == null) yield break;
            if (n.Kind == NK.Process && ByHand(n)) { yield return n; yield break; }   // the furthest it can be brought by hand
            foreach (var child in n.Parts.Concat(n.Child == null ? new Node[0] : new[] { n.Child }))
                foreach (var found in HandParts(child)) yield return found;
        }
        // Which parts a dish has does not change with what lies around or which pots are taken: remembered once seen.
        readonly Dictionary<int, HashSet<int>> handParts = new Dictionary<int, HashSet<int>>();
        HashSet<int> PartsOf(int dish)
        {
            if (!handParts.TryGetValue(dish, out var items)) handParts[dish] = items = new HashSet<int>();
            var root = RecipeOf(dish);
            if (root != null && root.Kind != NK.Process) foreach (var n in HandParts(root)) items.Add(n.Item);
            return items;
        }
        // One more, beside those that are ready; something begun earlier is finished first.
        bool Begun(Node n) => n != null && (n.Kind == NK.Fetch || n.Kind == NK.Pickup || (n.Kind == NK.Process && n.Child != null && !IsAutoProcess(n.Child.Item, n.Process) && Begun(n.Child)));
        Node PlanPart(int item)
        {
            var hidden = new List<Entity>();
            try
            {
                foreach (var a in Appls) if (a.HeldId == item && Reserved.Add(a.E)) hidden.Add(a.E);
                solved = false; var n = Clone(Plan(item, new HashSet<int>(), 0));
                return n != null && n.Kind == NK.Process && Begun(n) ? n : null;
            }
            finally { foreach (var h in hidden) Reserved.Remove(h); solved = false; }
        }
        List<Appl> InnerCounters() => Appls.Where(a => IsStash(a) && !a.IsTable && !IsServiceCounter(a) && !IsReturnCounter(a) && !ServerBuffet(a) && HeldBy(a.E) == Entity.Null
            && !Reserved.Contains(a.E) && !cfg.AllOutputCells.Contains(Nav.Cell(a.Pos)) && !ClaimedByOther(MealStockClaim(a.E)) && Reachable(a)).ToList();
        float partsLookAt; readonly Dictionary<int, float> partRetry = new Dictionary<int, float>();
        // The missing part that saves the most time for the guests to be expected.
        Node NextHandPart(float room)
        {
            if (cfg.Make.Count > 0 || (cur != null && cur.Spec.Make.Count > 0)) return null;
            int counters = InnerCounters().Count; if (counters < 2) { NoPart("counters=" + counters); return null; }   // one stays free for a pot
            var why = new List<string>();
            var menu = MenuItems().Where(m => m != TacoPrep.Individual && OwnsAutomaticMeal(m)).Distinct().ToList(); var open = OpenMeals();
            Node best = null; double top = 0;
            foreach (int dish in menu)
            {
                foreach (int item in PartsOf(dish))
                {
                    int have = Appls.Count(a => !a.IsTable && a.HeldId == item);
                    if (have >= HelpRules.PartsWanted(open.Count(o => o.ItemId == dish))) { why.Add(Dump.Name(item) + ":have " + have); continue; }
                    var part = PlanPart(item); if (part == null) { why.Add(Dump.Name(item) + ":no plan"); continue; }
                    if (ClaimedByOther(CookingClaim(part.Item)) || (partRetry.TryGetValue(part.Item, out float again) && Now < again)) { why.Add(Dump.Name(part.Item) + ":taken or retry"); continue; }
                    float seconds = StepSeconds(part); if (seconds > room) { why.Add(Dump.Name(part.Item) + ":" + seconds.ToString("F0") + "s>" + room.ToString("F0")); continue; }
                    double worth = seconds * (Demand().Chance(dish, menu.Count) + open.Count(o => o.ItemId == dish)) / (1 + have);
                    if (worth > top) { top = worth; best = part; }
                }
            }
            if (best == null) NoPart("menu=" + menu.Count + " " + string.Join(", ", why));
            return best;
        }
        readonly Dictionary<int, float> noPartAt = new Dictionary<int, float>();
        void NoPart(string why)
        {
            int who = cur?.Index ?? -1; if (noPartAt.TryGetValue(who, out float at) && Now - at < 6f && Now >= at) return;
            noPartAt[who] = Now; Log("PARTS none for " + (cur?.Name ?? "bot") + ": " + why);
        }
        IEnumerable<int> DoHandPart(Node part)
        {
            R = false; Claim(CookingClaim(part.Item)); bool placed = false; float began = Now;
            try
            {
                Reserved.Clear(); Status = "Getting " + Dump.Name(part.Item) + " ready"; Log("PARTS start " + Dump.Name(part.Item));
                foreach (var step in ExecHand(part, 1)) yield return step;
                if (!R || ItemId(MyHeld()) != part.Item) { R = false; yield break; }
                Snapshot(); var spot = InnerCounters().Select(a => new { At = a, Steps = CookWalkSteps(a) }).Where(a => a.Steps >= 0).OrderBy(a => a.Steps).FirstOrDefault()?.At; if (spot == null) { R = false; yield break; }
                foreach (var step in PutOn(spot.E)) yield return step;
                placed = R && MyHeld() == Entity.Null;
            }
            finally
            {
                Reserved.Clear(); Release(CookingClaim(part.Item)); if (!placed) partRetry[part.Item] = Now + 10f;
                Log("PARTS " + (placed ? "ready " : "failed ") + Dump.Name(part.Item) + " seconds=" + (Now - began).ToString("F1"));
            }
        }
        /// <summary>The cook has nothing else to do for so many seconds. R = the time went into a part.</summary>
        IEnumerable<int> CookParts(float room)
        {
            R = false; if (cur == null || cur.Role != BotRole.Cook || !historyDay || MyHeld() != Entity.Null || Now < partsLookAt) yield break;
            partsLookAt = Now + .5f; var part = NextHandPart(room); if (part == null) yield break;
            foreach (var step in SaveFood(StepSeconds(part))) yield return step;
            if (R) yield break;
            foreach (var step in DoHandPart(part)) yield return step;
        }
    }
}
