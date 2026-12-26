using System.Collections.Generic;
using System.Linq;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    // A dishwasher without dishes puts on the next pot or adds what goes into it, for any recipe: the step comes from
    // the same plan the cook uses. The pot then belongs to the cook, and both know what the other one is doing.
    public partial class ChefBotSystem
    {
        readonly Dictionary<int, int> helpFor = new Dictionary<int, int>();   // helper -> cook whose pots it may touch
        readonly Dictionary<int, float> helpAgain = new Dictionary<int, float>();
        int WorksFor => cur == null ? -1 : helpFor.TryGetValue(cur.Index, out int cook) ? cook : cur.Index;
        bool Helping => cur != null && helpFor.ContainsKey(cur.Index);
        static string CookingClaim(int item) => "cooking:" + item;
        // The cook's claim on a pot is no obstacle for its helper; a plate or a pass the cook claimed still is.
        bool SharedPot(string key, int owner) => helpFor.TryGetValue(cur.Index, out int cook) && cook == owner && aheadJobs.Any(j => j.Owner == cook && MealStockClaim(j.Holder) == key);
        void ClaimPot(Entity holder) { if (cur != null) claims[MealStockClaim(holder)] = (WorksFor, Now); }
        void ReleasePot(Entity holder, int owner)
        {
            string key = MealStockClaim(holder);
            if (claims.TryGetValue(key, out var c) && c.agent == owner) claims.Remove(key);
        }
        bool CarriesHelp(BotAgent a) => helpFor.ContainsKey(a.Index) && HeldBy(a.Me) != Entity.Null;

        // The cook stands in the aisle for a moment: that is no reason to give the errand up. The walk itself counts too, so not too short.
        bool HelpWaits(float since) => cur != null && helpFor.ContainsKey(cur.Index) && Now - since < 18f;

        // The cook with empty hands makes room for a helper that carries something.
        void HelperAsks(List<Vector3> path, int wp)
        {
            if (cur == null || !CarriesHelp(cur)) return;
            AskCook(path.Skip(wp).ToList(), 3);
        }
        // No way at all: a cook that stands in the aisle with empty hands is asked to move, unless it is asking itself.
        void HelperBlocked(HashSet<Vector2Int> goals)
        {
            if (cur == null || (wayAsks.TryGetValue(cur.Index, out var asked) && Now < asked.Until)) return;
            var path = nav.Path(MyPos, goals, occupiedSeats); if (path == null) return;
            AskCook(path, path.Count);
        }
        // Standing beside a narrow way blocks it as well, so the cook goes clear of the tiles next to it too.
        void AskCook(List<Vector3> path, int look)
        {
            var near = path.Take(look).ToList();
            var other = agents.FirstOrDefault(a => a != cur && !a.RemoveMe && a.Role == BotRole.Cook && HasInteractionPosition(a.Me) && near.Any(p => FlatDistance(PosOf(a.Me), p) < .95f));
            if (other == null || !CanLeave(other, cur)) return;
            var at = PosOf(other.Me); var wide = new List<Vector3>(path);
            foreach (var p in near.Where(p => FlatDistance(at, p) < 1.5f))
                foreach (var d in new[] { Vector3.left, Vector3.right, Vector3.forward, Vector3.back }) wide.Add(p + d);
            Ask(other, wide, new WayTrial());
        }
        bool CookBusy(BotAgent cook) => HeldBy(cook.Me) != Entity.Null || cook.Body.Act
            || claims.Any(c => c.Value.agent == cook.Index && (c.Key.StartsWith("cooking:") || c.Key.StartsWith("meal-production:") || c.Key.StartsWith("prep:")));
        // A cook without work who stands nearer does it sooner itself.
        bool WorthHelping(LiveJob job, BotAgent cook)
        {
            var stops = new HashSet<Entity>(); Stops(job.Start, stops); stops.Remove(job.Station.E); if (stops.Count == 0) stops.Add(job.Station.E);
            int Steps(Vector3 from) => stops.Select(AppOf).Where(a => a != null).Select(a => nav.Path(from, new HashSet<Vector2Int>(nav.StandingCells(a.Pos)), occupiedSeats)?.Count ?? 99).DefaultIfEmpty(99).Max();
            int mine = Steps(MyPos); return HelpRules.Near(mine) && (CookBusy(cook) || HelpRules.Sooner(mine, Steps(PosOf(cook.Me))));
        }
        // Throwing food away for its pot is the cook's decision.
        static bool PoursAway(Node n) => n != null && (n.Kind == NK.Empty || PoursAway(n.Child) || n.Parts.Any(PoursAway));
        static void Stops(Node n, HashSet<Entity> into)
        {
            if (n == null) return;
            if (n.Holder != Entity.Null) into.Add(n.Holder);
            if (n.Kind == NK.Fetch && n.Provider != Entity.Null) into.Add(n.Provider);
            Stops(n.Child, into); foreach (var p in n.Parts) Stops(p, into);
        }
        // Every stop has to be reachable without passing the cook or standing where it works.
        bool ClearOfCook(LiveJob job, BotAgent cook)
        {
            var stops = new HashSet<Entity> { job.Station.E }; Stops(job.Start, stops); return ClearOfCook(stops, cook);
        }
        bool ClearOfCook(HashSet<Entity> stops, BotAgent cook)
        {
            var at = Nav.Cell(PosOf(cook.Me)); var blocked = new HashSet<Vector2Int>(occupiedSeats) { at };
            foreach (var stop in stops)
            {
                if (cook.Reserved.Contains(stop)) return false;
                var place = AppOf(stop); if (place == null) return false;
                var cells = new HashSet<Vector2Int>(nav.StandingCells(place.Pos)); cells.Remove(at);
                if (cells.Count == 0 || nav.Path(MyPos, cells, blocked) == null) return false;
            }
            return true;
        }
        LiveJob HelpJob(BotAgent cook, out Order order)
        {
            order = default; TrackAhead();
            var orders = ServiceMeals(); if (orders.Count == 0) return null;
            var allocated = ReadyMeals(orders); var promised = new HashSet<Entity>(allocated.Values);
            var kept = Appls.Where(a => a.HasHolder && promised.Contains(HeldBy(a.E)) && Reserved.Add(a.E)).Select(a => a.E).ToList();
            try
            {
                var job = JobOptions(orders, allocated, new List<AheadJob>(), out _)
                    .Where(j => j.View.Kind == JobKind.Start && HelpRules.Safe(j.View.Burn) && !PoursAway(j.Start) && ClearOfCook(j, cook) && WorthHelping(j, cook))
                    .OrderBy(j => j.View.Patience).ThenBy(j => j.View.Hands).FirstOrDefault();
                if (job != null) order = orders[job.Order];
                return job;
            }
            finally { foreach (var holder in kept) Reserved.Remove(holder); }
        }

        /// <summary>Only after the dish cycle found no work. R = the time went into helping.</summary>
        IEnumerable<int> HelpCook()
        {
            R = false;
            if (!IsLearningDishwasher || !historyDay || MyHeld() != Entity.Null || CurrentTool() != Entity.Null || HasDeferredDishCollection
                || (helpAgain.TryGetValue(cur.Index, out float again) && Now < again)) yield break;
            helpAgain[cur.Index] = Now + .7f;
            var cook = agents.FirstOrDefault(a => !a.RemoveMe && a.Role == BotRole.Cook && HasInteractionPosition(a.Me));
            if (cook == null || hobBatches.ContainsKey(cook.Index)) yield break;
            Snapshot(); if (CycleDishWorkPending()) yield break;
            int me = cur.Index; helpFor[me] = cook.Index;
            string meal = null, all = null, food = null;
            try
            {
                Reserved.Clear();
                var job = HelpJob(cook, out var order);
                if (job == null)
                {
                    // No pot to put on: something from the knife, as long as the cook has its hands full.
                    bool cooks = CookBusy(cook); if (!cooks) NoPart("cook is free");
                    var part = cooks ? NextHandPart(HelpRules.LongestPart) : null; if (part == null) yield break;
                    var stops = new HashSet<Entity>(); Stops(part, stops); if (!ClearOfCook(stops, cook)) { NoPart("cook in the way of " + Dump.Name(part.Item)); yield break; }
                    string about = HelpRules.PartsContext(OpenMeals().Count);
                    string pick = HelpRules.Ways[Methods().Choose(about, HelpRules.Ways, Methods().OnSameLevel(about, HelpRules.Ways, HelpRules.Prior(true)), .5)];
                    waitTrials.Add(new WaitTrial { Context = about, Way = pick, At = Now, Waited = orderWait, Stood = Stood(cook.Index), Owner = cook.Index }); Remember(about, pick);
                    Log("HELP " + pick + " part " + Dump.Name(part.Item) + " " + string.Join("; ", Methods().Lines(about)));
                    if (pick == "leave") { helpAgain[me] = Now + 6f; yield break; }
                    float from = Now;
                    foreach (var step in DoHandPart(part)) { if (Now - from > HelpRules.LongestPart) { body.Grab = body.Act = false; body.MoveWorld = Vector2.zero; break; } yield return step; }
                    if (MyHeld() != Entity.Null) foreach (var step in DropHeld()) yield return step;
                    R = true; yield break;
                }
                bool busy = CookBusy(cook); float share = job.View.PatienceShare;
                string context = HelpRules.Context(share, busy);
                string way = HelpRules.Ways[Methods().Choose(context, HelpRules.Ways, Methods().OnSameLevel(context, HelpRules.Ways, HelpRules.Prior(busy)), share < .5f ? 0 : .5)];
                // Standing time is the cook's: help that holds the cook up is paid for here.
                waitTrials.Add(new WaitTrial { Context = context, Way = way, At = Now, Waited = orderWait, Stood = Stood(cook.Index), Owner = cook.Index });
                Remember(context, way);
                Log("HELP " + way + " " + Dump.Name(job.Start.Item) + " table=" + order.Group.Index + " patience=" + share.ToString("F2") + " " + string.Join("; ", Methods().Lines(context)));
                if (way == "leave") { helpAgain[me] = Now + 6f; yield break; }
                meal = MealClaim(order); all = AutomaticMealClaim(order.ItemId); food = CookingClaim(job.Start.Item);
                Claim(meal); Claim(all); Claim(food);
                float began = Now, paused = pausedTotal;
                foreach (var step in StartAhead(job.Start, job.Station, 0, 0))
                {
                    // The cook must not wait for help that is stuck.
                    if (Now - began - (pausedTotal - paused) > HelpRules.Longest) { Log("HELP given up, the cook takes over"); body.Grab = body.Act = false; body.MoveWorld = Vector2.zero; break; }
                    yield return step;
                }
                bool ok = aheadJobs.Any(j => j.Target == job.Start.Item && j.Started >= began);
                Log("HELP result ok=" + ok + " seconds=" + (Now - began - (pausedTotal - paused)).ToString("F1"));
                // What went wrong for the helper says nothing about the cook.
                if (!ok) { jobRetry.Remove(job.Start.Item); helpAgain[me] = Now + 10f; }
                if (MyHeld() != Entity.Null) foreach (var step in DropHeld()) yield return step;
                R = true;
            }
            finally
            {
                helpFor.Remove(me); Reserved.Clear();
                if (meal != null) { Release(meal); Release(all); Release(food); }
            }
        }
    }
}
