using System;
using System.Collections.Generic;
using System.Linq;
using Kitchen;
using KitchenData;
using Unity.Entities;

namespace ChefBot
{
    // Waiting beside a pot is a choice, not a fixed step. Stock is prepared in the same pieces as orders:
    // put it on, walk away, come back. Whether a wait is worth filling is learned from what it cost the guests.
    public partial class ChefBotSystem
    {
        const float IdleWait = 2f, FillWatch = 45f;
        sealed class StockStep { internal PrepEntry Entry; internal string Key; internal Node Root, Start; internal Appl Station; internal float Hands; }
        sealed class WaitTrial { internal string Context, Way; internal float At; internal double Waited, Stood; internal int Owner; }
        readonly Dictionary<int, float> stoodStill = new Dictionary<int, float>();   // seconds each cook really stood beside a pot
        float Stood(int who) => stoodStill.TryGetValue(who, out float s) ? s : 0;
        readonly List<WaitTrial> waitTrials = new List<WaitTrial>();
        int filled; float standing;

        static string StockKey(PrepEntry e) => "prep:" + (e.Item * 31 + e.Extras.Aggregate(7, (h, x) => h * 17 + x));
        static int StockId(PrepEntry e) => e.Item * 31 + e.Extras.Aggregate(7, (h, x) => h * 17 + x);
        // Stock that can be made in pieces. Everything else keeps the old single run.
        bool InPieces(PrepEntry e)
        {
            if (e.Manual || e.MenuItem == 0 || e.Extras.Count != 0 || e.Item == TacoPrep.Tray) return false;
            var plan = Plan(e.Item, new HashSet<int>(), 0, noLoose: true);
            return CooksUnattended(plan) && !HasOwnScheduler(plan, Closure(plan).Contains(MushroomPolicy.CookedPot));
        }

        /// <summary>The next step of every missing stock item that needs no waiting now, in learned order.</summary>
        List<StockStep> StockSteps(List<PrepEntry> list)
        {
            var steps = new List<StockStep>(); TrackAhead();
            bool room = FreeStashCount() >= 2; var banned = banToppings;
            foreach (var e in list)
            {
                if (!InPieces(e) || !OwnsAutomaticMeal(e.MenuItem) || (failUntil.TryGetValue(StockId(e), out float until) && Now < until)) continue;
                string key = StockKey(e), meal = AutomaticMealClaim(e.MenuItem);
                if (ClaimedByOther(key) || (meal != null && ClaimedByOther(meal)) || aheadJobs.Any(j => j.Stock == e.Item && j.Owner != cur.Index)) continue;
                var hidden = new List<Entity>(); Node root;
                try
                {
                    banToppings = ToppingsOf(Plan(e.Item, new HashSet<int>(), 0, noLoose: true));
                    var ready = Appls.Where(a => !a.IsTable && a.HeldId == e.Item && AheadAt(a.E) == null && LooseOk(a)).ToList();
                    if (ready.Count >= e.Want) continue;
                    foreach (var a in ready) if (Reserved.Add(a.E)) hidden.Add(a.E);   // plan a new one, not the one on the counter
                    solved = false; root = Clone(Plan(e.Item, new HashSet<int>(), 0));
                }
                finally { foreach (var h in hidden) Reserved.Remove(h); banToppings = banned; solved = false; }
                if (root == null) continue;
                foreach (var node in StartNodes(root))
                {
                    if (jobRetry.TryGetValue(node.Item, out float again) && Now < again) continue;
                    var station = StartStation(node); if (station == null) continue;
                    float unused = 0;
                    steps.Add(new StockStep { Entry = e, Key = key, Root = root, Start = node, Station = station, Hands = JobHands(node.Child, ref unused) + JobWalk });
                    break;
                }
                if (steps.Count > 0 && steps[steps.Count - 1].Entry == e) continue;
                float wait = 0, hands = JobHands(root, ref wait);
                if (wait <= IdleWait && room) steps.Add(new StockStep { Entry = e, Key = key, Root = root, Hands = hands + JobWalk });
            }
            // Food that is done comes off first when it could burn.
            return steps.OrderBy(s => s.Start == null && aheadJobs.Any(j => j.Stock == s.Entry.Item && !j.Parked && j.Burn > 0) ? 0 : 1).ToList();
        }
        // The hob its own half-done pot stands on is free as soon as we lift that pot.
        Appl StartStation(Node node)
        {
            var free = FindWorkstation(node.Child.Item, node.Process, out bool auto, requireFree: true, requireAutomatic: true);
            if (free != null && auto && !free.IsProvider) return free;
            var used = new HashSet<Entity>(); CollectPickups(node, used);
            var own = aheadJobs.FirstOrDefault(j => j.Owner == cur.Index && !j.Parked && !j.Oven && used.Contains(j.Holder) && j.Made != null && j.Made.Process == node.Process);
            return own == null ? null : AppOf(own.Holder);
        }

        IEnumerable<int> DoStockStep(StockStep step)
        {
            var e = step.Entry; string meal = AutomaticMealClaim(e.MenuItem);
            PrepStarted(e.MenuItem);
            Claim(step.Key); if (meal != null) Claim(meal);
            try
            {
                Reserved.Clear();
                if (step.Start != null)
                {
                    Log("STOCK start " + Dump.Name(step.Start.Item) + " for " + e.Name);
                    foreach (var x in StartAhead(step.Start, step.Station, step.Hands, e.Item)) yield return x;
                    yield break;
                }
                Status = "Making " + e.Name; Log("STOCK finish " + e.Name);
                foreach (var x in ExecHand(step.Root, 1, stockPrep: true)) yield return x;
                if (!R || MyHeld() == Entity.Null) { failUntil[StockId(e)] = Now + 10f; R = MyHeld() == Entity.Null; yield break; }
                Snapshot();
                var made = MyHeld(); var spot = BestOutput(e.Name, NodePositions(step.Root).Concat(new[] { MyPos }), out bool configured);
                CookTurn placement = null;
                if (spot == Entity.Null) spot = BestStash(NodePositions(step.Root).Concat(new[] { MyPos }));
                if (spot == Entity.Null) { foreach (var x in DropHeld()) yield return x; yield break; }
                if (!configured) spot = ChooseCookStockPass(spot, out placement);
                bool placed = false; Reserved.Add(spot);
                try
                {
                    foreach (var x in PutOn(spot)) yield return x;
                    placed = R && HeldBy(spot) == made;
                    if (placed) RecordServiceWork("made", made, spot);
                }
                finally { FinishCookPass(placement, placed); }
                Log("stocked " + e.Name + " -> " + placed);
                R = true;
            }
            finally { Reserved.Clear(); Release(step.Key); if (meal != null) Release(meal); }
        }

        bool CanStartStock()
        {
            Snapshot(); var list = BuildPrepList();
            return !list.Any(e => e.MenuItem == TacoPrep.Individual) && StockSteps(LongestFirst(list)).Count > 0;
        }

        /// <summary>No order needs the cook: take the first stock step that needs no waiting.</summary>
        IEnumerable<int> StockInPieces(List<PrepEntry> list)
        {
            R = false;
            if (MyHeld() != Entity.Null) yield break;
            var step = StockSteps(list).FirstOrDefault(); if (step == null) yield break;
            foreach (var x in DoStockStep(step)) yield return x;
        }

        /// <summary>The next order would leave us standing. R = the time went into something else.</summary>
        IEnumerable<int> FillWait(List<LiveJob> jobs, LiveJob next)
        {
            R = false; float wait = next.View.Wait; if (wait <= IdleWait) yield break;
            // Another table's plate comes before stock.
            var plate = jobs.Where(j => j != next && j.View.Kind == JobKind.Finish && j.View.Wait <= IdleWait).OrderBy(j => j.View.Hands).FirstOrDefault();
            StockStep stock = null;
            if (plate == null)
            {
                var list = BuildPrepList();
                if (!list.Any(e => e.MenuItem == TacoPrep.Individual)) stock = StockSteps(LongestFirst(list)).OrderBy(s => s.Hands > wait ? 1 : 0).FirstOrDefault();
            }
            if (plate == null && stock == null) { foreach (var x in HoldBack(next, null)) yield return x; yield break; }
            float hands = plate != null ? plate.View.Hands : stock.Hands, share = next.View.PatienceShare;
            string context = WaitChoice.Context(wait, hands, share, plate != null);
            var ways = new[] { "work", "wait" };
            var prior = Methods().OnSameLevel(context, ways, WaitChoice.Prior(wait, hands, share));
            bool unjudged = waitTrials.Any(t => t.Owner == cur.Index && t.Way == "wait" && t.Context == context) && Methods().Tries(context, "wait") < .5;
            string way = unjudged ? "work" : ways[Methods().Choose(context, ways, prior, share < .5f ? 0 : .5)];   // one try of standing still is judged before the next
            waitTrials.Add(new WaitTrial { Context = context, Way = way, At = Now, Waited = orderWait, Stood = Stood(cur.Index), Owner = cur.Index });
            Log("IDLE " + way + " wait=" + wait.ToString("F0") + "s job=" + hands.ToString("F0") + "s " + (plate != null ? "plate" : stock.Entry.Name) + " " + string.Join("; ", Methods().Lines(context)));
            if (way == "wait") { foreach (var x in HoldBack(next, "chosen")) yield return x; yield break; }
            filled++;
            if (plate != null) { jobFirst = plate.Order; yield break; }
            foreach (var x in DoStockStep(stock)) yield return x;
            R = true;
        }
        // Nothing useful fits. Keep the hands empty and look again soon, instead of picking up an ingredient and
        // standing at the pot with it: a new guest or a finished pot then finds a free cook. R = ask again.
        IEnumerable<int> HoldBack(LiveJob next, string why)
        {
            const float Early = 3.5f;   // enough to fetch what goes in when the pot is done
            float wait = next.View.Wait, began = Now;
            if (wait <= Early) { R = false; yield break; }
            // A finished plate that still has to reach the pass goes before any waiting.
            foreach (var plate in jobPlates ?? new Dictionary<int, Entity>())
                if (Appls.Any(a => a.HasHolder && !a.IsTable && a.Held == plate.Value && Reachable(a) && (!IsServiceCounter(a) || (ServerOnDuty() && !WaiterCanReach(a)))))
                { jobFirst = plate.Key; R = false; yield break; }
            if (why == null && Now - idleLogAt > 5f) { idleLogAt = Now; Log("IDLE nothing else to do wait=" + wait.ToString("F0") + "s " + IdleReasons()); }
            Status = "Waiting for the pot"; int open = OpenMeals().Count;
            float until = Now + Math.Min(wait - Early, why == null ? .7f : wait);
            var pots = aheadJobs.Where(j => j.Owner == cur.Index && !j.Parked).ToDictionary(j => j, j => j.Left(Now));
            while (Now < until && OpenMeals().Count == open && !pots.Any(p => WaitChoice.Due(p.Value, p.Key.Left(Now)))) yield return 0;
            AddStanding(Now - began); R = true;
        }
        float idleLogAt;
        void AddStanding(float seconds)
        {
            if (cur == null || seconds <= 0) return;
            standing += seconds; stoodStill[cur.Index] = Stood(cur.Index) + seconds;
        }
        string IdleReasons() => string.Join(", ", BuildPrepList().Select(e => e.Name + (Appls.Count(a => !a.IsTable && a.HeldId == e.Item) >= e.Want ? "=stocked"
            : !InPieces(e) ? "=one run" : failUntil.TryGetValue(StockId(e), out float f) && Now < f ? "=failed lately" : "=no hob or counter")));
        void SettleWaits()
        {
            for (int i = waitTrials.Count - 1; i >= 0; i--)
            {
                var t = waitTrials[i]; if (Now - t.At < FillWatch) continue;
                // Standing around is a cost of its own, also when no guest was late because of it.
                double stood = Stood(t.Owner) - t.Stood, guests = orderWait - t.Waited;
                Methods().Observe(t.Context, t.Way, guests + stood, true);
                Log("IDLE result " + t.Way + " guests=" + guests.ToString("F0") + "s stood=" + stood.ToString("F0") + "s " + string.Join("; ", Methods().Lines(t.Context))); waitTrials.RemoveAt(i);
            }
        }
        string IdleDump() => "IDLE filled=" + filled + " stood=" + standing.ToString("F0") + "s\n";
    }
}
