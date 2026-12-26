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
        // A second pot of something must not take the last vessel another dish on the menu still needs.
        // Cooked mince for a sauce is not the sauce yet: only a job that already stands in the vessel counts.
        bool HaveBulk(int item)
        {
            if (Copies(item) > 0 || aheadJobs.Any(j => j.Target == item)) return true;
            int vessel = VesselOf(item);
            return aheadJobs.Any(j => j.Stock == item && (vessel == 0 || FrozenComponents(HeldBy(j.Holder)).Contains(vessel)));
        }
        bool UsesOwnPot(Node root)
        {
            var used = new HashSet<Entity>(); CollectPickups(root, used);
            return aheadJobs.Any(j => j.Owner == WorksFor && used.Contains(j.Holder));
        }
        bool LeavesVessel(PrepEntry e, List<PrepEntry> list)
        {
            if (e.Manual) return true;
            int vessel = VesselOf(e.Item); if (vessel == 0) return true;
            int free = Appls.Where(a => a.IsProvider && a.Prov.ProvidedItem == vessel).Sum(a => Math.Max(0, a.Prov.Available)) + Copies(vessel);
            int twice = SecondPot(list);
            if (twice != 0 && twice != e.Item && VesselOf(twice) == vessel && free <= 1 && FullPots(twice).Count < 2) return false;   // the last one is for the dish everybody orders
            if (!HaveBulk(e.Item)) return true;
            return free > list.Where(x => x.Item != e.Item && VesselOf(x.Item) == vessel && !HaveBulk(x.Item)).Select(x => x.Item).Distinct().Count();
        }
        // One pot of everything, or two of the dish that is ordered most? Decided once a day and judged by how long
        // the guests of that day waited. Which dish that is comes from the orders seen so far.
        string potContext, potWay; int potDish; float potAt; double potWaited;
        List<Appl> FullPots(int item) => Appls.Where(a => !a.IsTable && a.HasHolder && (a.HeldId == item || AheadAt(a.E)?.Target == item)).ToList();
        int SecondPot(List<PrepEntry> list)
        {
            if (potWay != null) return potWay == "double" ? potDish : 0;
            if (!historyDay || list.Any(e => e.Manual)) return 0;
            int menu = MenuItems().Count();
            var pots = list.Where(e => e.MenuItem != 0 && VesselOf(e.Item) != 0 && Data.TryGet<Item>(e.Item, out var item) && item.SplitCount > 1 && InPieces(e)).ToList();
            if (pots.Select(e => e.Item).Distinct().Count() < 2) return 0;
            var top = pots.OrderByDescending(e => Demand().Chance(e.MenuItem, menu)).First(); double chance = Demand().Chance(top.MenuItem, menu);
            potContext = HelpRules.PotContext(chance);
            potWay = HelpRules.PotWays[Methods().Choose(potContext, HelpRules.PotWays, Methods().OnSameLevel(potContext, HelpRules.PotWays, HelpRules.PotPrior(chance)), .5)];
            potDish = top.Item; potAt = Now - pausedTotal; potWaited = orderWait;
            Log("POTS " + potWay + " " + top.Name + " chance=" + chance.ToString("F2") + " " + string.Join("; ", Methods().Lines(potContext)));
            return potWay == "double" ? potDish : 0;
        }
        void SettlePots(bool finished, bool lost)
        {
            float minutes = (Now - pausedTotal - potAt) / 60;
            if (potWay != null && finished && minutes > .75f)
            {
                double cost = (orderWait - potWaited) / minutes + (lost ? LossCost : 0);
                Methods().Observe(potContext, potWay, cost, true); Log("POTS result " + potWay + " cost=" + cost.ToString("F0") + " " + string.Join("; ", Methods().Lines(potContext)));
            }
            potWay = null;
        }
        // The recipe itself, without what happens to lie around, stays the same for a while. Asked for many times in one decision.
        readonly Dictionary<(int, int), KeyValuePair<float, Node>> recipeKnown = new Dictionary<(int, int), KeyValuePair<float, Node>>(); int recipeMenu;
        Node RecipeOf(int item)
        {
            if (orderWanted != null || banToppings.Count > 0 || vesselsReturn || cur == null) return Plan(item, new HashSet<int>(), 0, noLoose: true);
            int menu = MenuItems().Aggregate(17, (h, m) => h ^ (m * 31)); if (menu != recipeMenu) { recipeKnown.Clear(); recipeMenu = menu; }
            var key = (cur.Index, item);
            if (recipeKnown.TryGetValue(key, out var known) && Now >= known.Key && Now - known.Key < (known.Value == null ? 1f : 4f)) return Clone(known.Value);
            var plan = Clone(Plan(item, new HashSet<int>(), 0, noLoose: true));
            recipeKnown[key] = new KeyValuePair<float, Node>(Now, plan); return Clone(plan);
        }
        // Stock that can be made in pieces. Everything else keeps the old single run.
        bool InPieces(PrepEntry e)
        {
            if (e.Manual || e.MenuItem == 0 || e.Extras.Count != 0 || e.Item == TacoPrep.Tray) return false;
            var plan = RecipeOf(e.Item);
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
                var hidden = new List<Entity>(); Node root; bool second = false;
                try
                {
                    banToppings = ToppingsOf(RecipeOf(e.Item));
                    var ready = Appls.Where(a => !a.IsTable && a.HeldId == e.Item && AheadAt(a.E) == null && LooseOk(a)).ToList();
                    if (SecondPot(list) == e.Item)
                    {
                        var full = FullPots(e.Item); if (full.Count >= 2) continue;
                        // Begun but not complete: it is finished first when it is ready for that, else the next one starts beside it.
                        var begun = aheadJobs.Where(j => j.Stock == e.Item && j.Target != e.Item).ToList(); bool goOn = begun.Any(j => j.Left(Now) <= 3);
                        if (!goOn && full.Count + begun.Count >= 2) continue;
                        if (full.Count > 0 || (begun.Count > 0 && !goOn))
                        { second = true; ready = full.Concat(goOn ? new Appl[0] : begun.Select(j => AppOf(j.Holder)).Where(a => a != null)).ToList(); }
                    }
                    if (!second && ready.Count >= e.Want) continue;
                    foreach (var a in ready) if (Reserved.Add(a.E)) hidden.Add(a.E);   // plan a new one, not the one on the counter
                    solved = false; root = Clone(Plan(e.Item, new HashSet<int>(), 0));
                }
                finally { foreach (var h in hidden) Reserved.Remove(h); banToppings = banned; solved = false; }
                // Finishing the pot that is already on the hob sets that hob free; only a new pot can take the last vessel.
                if (root == null || (!second && !UsesOwnPot(root) && !LeavesVessel(e, list))) continue;
                foreach (var node in StartNodes(root))
                {
                    if (ClaimedByOther(CookingClaim(node.Item)) || (jobRetry.TryGetValue(node.Item, out float again) && Now < again)) continue;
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
            var own = aheadJobs.FirstOrDefault(j => j.Owner == WorksFor && !j.Parked && !j.Oven && used.Contains(j.Holder) && j.Made != null && j.Made.Process == node.Process);
            return own == null ? null : AppOf(own.Holder);
        }

        IEnumerable<int> DoStockStep(StockStep step)
        {
            var e = step.Entry; string meal = AutomaticMealClaim(e.MenuItem);
            foreach (var x in SaveFood(step.Hands, step.Start != null ? step.Start.Child : step.Root)) yield return x;
            if (R) yield break;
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
                var self = !configured && ServesItself(e.Item) ? PortionPass(e.Item) : null;
                if (self != null) { spot = self.E; configured = true; }   // the waiter helps itself from there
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

        // Something else the same plate still needs could cook now, but every hob is taken. Either a pot that is done
        // moves off its hob, or that part is put together by hand and waits beside it. Stock for later comes after this.
        sealed class PartStep { internal Node Node; internal AheadJob Off; internal float Hands; }
        PartStep NextPart(LiveJob next)
        {
            if (next.Root == null || next.View.Kind != JobKind.Finish || FreeStashCount() < 2) return null;
            foreach (var node in StartNodes(next.Root))
            {
                if (ClaimedByOther(CookingClaim(node.Item)) || (jobRetry.TryGetValue(node.Item, out float again) && Now < again) || aheadJobs.Any(j => j.Target == node.Item) || StartStation(node) != null) continue;
                // Food that is only poured away for its pot is not needed on the hob: there it would block this very part.
                var used = new HashSet<Entity>(); var needs = new HashSet<int>(); Eaten(next.Root, needs, used);
                var off = aheadJobs.FirstOrDefault(j => j.Owner == cur.Index && !j.Parked && !j.Oven && j.Left(Now) <= 0 && !needs.Contains(j.Target) && !used.Contains(j.Holder));
                if (off != null) return new PartStep { Node = node, Off = off, Hands = 2 * JobWalk };
                if (node.Child.Kind == NK.Pickup || !WholePot(node.Child.Item)) continue;   // only what is taken up again from the counter
                float wait = 0, hands = JobHands(node.Child, ref wait);
                if (wait <= IdleWait) return new PartStep { Node = node, Hands = hands + JobWalk };
            }
            return null;
        }
        static void Eaten(Node n, HashSet<int> items, HashSet<Entity> holders)
        {
            if (n == null) return;
            items.Add(n.Item); if (n.Kind == NK.Empty) return;
            if (n.Holder != Entity.Null) holders.Add(n.Holder);
            Eaten(n.Child, items, holders); foreach (var p in n.Parts) Eaten(p, items, holders);
        }
        IEnumerable<int> DoPart(PartStep part)
        {
            foreach (var x in SaveFood(part.Hands, part.Node.Child)) yield return x;
            if (R) yield break;
            if (part.Off != null)
            {
                Log("PART hob needed for " + Dump.Name(part.Node.Item) + ", taking off " + Dump.Name(part.Off.Target));
                foreach (var x in ParkAhead(part.Off)) yield return x;
                if (!R) jobRetry[part.Node.Item] = Now + 8f;
                yield break;
            }
            Reserved.Clear(); bool placed = false; Claim(CookingClaim(part.Node.Item));
            try
            {
                var pickups = new HashSet<Entity>(); CollectPickups(part.Node.Child, pickups); foreach (var e in pickups) Reserved.Add(e);
                Status = "Getting " + Dump.Name(part.Node.Child.Item) + " ready"; Log("PART by hand " + Dump.Name(part.Node.Child.Item));
                foreach (var x in ExecHand(part.Node.Child, 1)) yield return x;
                if (!R || MyHeld() == Entity.Null) yield break;
                Snapshot(); var spot = BestStash(new[] { MyPos }); if (spot == Entity.Null) yield break;
                foreach (var x in PutOn(spot)) yield return x;
                placed = R; Log("PART ready " + placed);
            }
            finally { Reserved.Clear(); Release(CookingClaim(part.Node.Item)); if (!placed) jobRetry[part.Node.Item] = Now + 8f; }
        }

        /// <summary>The next order would leave us standing. R = the time went into something else.</summary>
        IEnumerable<int> FillWait(List<LiveJob> jobs, LiveJob next)
        {
            R = false; float wait = next.View.Wait; if (wait <= IdleWait) yield break;
            // Another table's plate comes before stock.
            var plate = jobs.Where(j => j != next && j.View.Kind == JobKind.Finish && j.View.Wait <= IdleWait).OrderBy(j => j.View.Hands).FirstOrDefault();
            StockStep stock = null; var part = plate == null ? NextPart(next) : null;
            if (plate == null)
            {
                var list = BuildPrepList();
                if (!list.Any(e => e.MenuItem == TacoPrep.Individual)) stock = StockSteps(LongestFirst(list)).OrderBy(s => s.Hands > wait ? 1 : 0).FirstOrDefault();
            }
            if (plate == null && part == null && stock == null)
            {
                yield return 0;   // the search goes on in the next picture, so that the game does not stop for it
                foreach (var x in MealReserve(wait)) yield return x;
                if (R || MyHeld() != Entity.Null) { R = true; yield break; }
                yield return 0; Snapshot();
                foreach (var x in CookParts(wait + 1)) yield return x;
                if (R || MyHeld() != Entity.Null) { R = true; yield break; }
            }
            if (plate == null && part == null && stock == null) { foreach (var x in HoldBack(next, null)) yield return x; yield break; }
            // Another part of this plate, or stock for the guests to come: both are measured, the first guess is the plate.
            if (part != null && stock != null)
            {
                string which = "part:" + (wait < 6 ? "short" : "long") + ":" + (next.View.PatienceShare < .35f ? "urgent" : "calm"); var kinds = new[] { "part", "stock" };
                if (kinds[Methods().Choose(which, kinds, new List<double> { 0, 20 }, next.View.PatienceShare < .5f ? 0 : .5)] == "part") stock = null; else part = null;
                string kind = part != null ? "part" : "stock"; Remember(which, kind);
                waitTrials.Add(new WaitTrial { Context = which, Way = kind, At = Now, Waited = orderWait, Stood = Stood(cur.Index), Owner = cur.Index });
            }
            float hands = plate != null ? plate.View.Hands : part != null ? part.Hands : stock.Hands, share = next.View.PatienceShare;
            string context = WaitChoice.Context(wait, hands, share, plate != null);
            var ways = new[] { "work", "wait" };
            var prior = Methods().OnSameLevel(context, ways, WaitChoice.Prior(wait, hands, share));
            bool unjudged = waitTrials.Any(t => t.Owner == cur.Index && t.Way == "wait" && t.Context == context) && Methods().Tries(context, "wait") < .5;
            string way = unjudged || part != null ? "work" : ways[Methods().Choose(context, ways, prior, share < .5f ? 0 : .5)];   // one try of standing still is judged before the next
            waitTrials.Add(new WaitTrial { Context = context, Way = way, At = Now, Waited = orderWait, Stood = Stood(cur.Index), Owner = cur.Index });
            Remember(context, way);
            Log("IDLE " + way + " wait=" + wait.ToString("F0") + "s job=" + hands.ToString("F0") + "s " + (plate != null ? "plate" : part != null ? "part of this order" : stock.Entry.Name) + " " + string.Join("; ", Methods().Lines(context)));
            if (way == "wait") { foreach (var x in HoldBack(next, "chosen")) yield return x; yield break; }
            filled++;
            if (plate != null) { jobFirst = plate.Order; yield break; }
            if (part != null) foreach (var x in DoPart(part)) yield return x;
            else foreach (var x in DoStockStep(stock)) yield return x;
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
            : !LeavesVessel(e, BuildPrepList()) ? "=pot kept free" : !InPieces(e) ? "=one run" : failUntil.TryGetValue(StockId(e), out float f) && Now < f ? "=failed lately" : "=no hob or counter")));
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
