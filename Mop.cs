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
    public partial class ChefBotSystem
    {
        HashSet<int> mopIds;
        float mopDisabledUntil;
        readonly Dictionary<Entity, float> messBadUntil = new Dictionary<Entity, float>();

        readonly Dictionary<Entity, int> messTries = new Dictionary<Entity, int>();   // a spot that keeps being interrupted is left alone longer
        readonly HashSet<int> dishwasherFloorTrips = new HashSet<int>();
        readonly Dictionary<int, int> dishwasherCycleWaits = new Dictionary<int, int>();
        readonly HashSet<int> kitchenFloorTrips = new HashSet<int>();   // cleaning trips that may enter the kitchen
        bool KitchenFloorTrip => cur != null && kitchenFloorTrips.Contains(cur.Index);
        bool DishwasherFloorNavigation => cur != null && dishwasherFloorTrips.Contains(cur.Index) && !KitchenFloorTrip;
        bool IsLearningDishwasher => cur != null && cur.Role == BotRole.Dishwasher && !IsFloorCleaner;
        float cycleFloorReasonAt;
        string cycleFloorSkipLast = "none";
        bool ManualWasherRunning() => Appls.Any(a => a.Id == -823922901 && EntityManager.Exists(a.E)
            && !EntityManager.HasComponent<CIsInactive>(a.E) && LiveProviderCount(a.E) > 0
            && dirtyIds.Contains(LiveProviderItem(a.E)));
        bool CycleDishWorkPending()
        {
            // Evaluate the dishwasher's normal work area, not the temporary dining-only floor route.
            bool floorRoute = cur != null && dishwasherFloorTrips.Remove(cur.Index);
            try
            {
                if (MyHeld() != Entity.Null || DishWorkReady()) return true;
                var clean = CleanIds();
                return Appls.Any(a => DishAvailable(a)
                    && ((BulkWasher(a) && LiveProviderCount(a.E) > 0 && clean.Contains(LiveProviderItem(a.E)))
                        || (!a.IsSink && !a.IsBin && !BulkWasher(a)
                            && (a.HeldId == 0 || dirtyIds.Contains(a.HeldId))
                            && LiveDishSource(a.E) && DishDestination(a))));
            }
            finally { if (floorRoute) dishwasherFloorTrips.Add(cur.Index); }
        }
        string CycleFloorStopReason() => !ManualWasherRunning() ? "machine-finished"
            : CycleDishWorkPending() ? "dish-work" : null;
        void CycleFloorReason(string reason)
        {
            if (cycleFloorSkipLast == reason && Now < cycleFloorReasonAt) return;
            cycleFloorSkipLast = reason;
            cycleFloorReasonAt = Now + 10f;
            Log("DISH cycle-floor skip reason=" + reason);
        }
        IEnumerable<int> DishwasherCycleFloor()
        {
            R = false;
            if (!IsLearningDishwasher || MyHeld() != Entity.Null || CurrentTool() != Entity.Null) yield break;
            Snapshot();
            if (!ManualWasherRunning()) { CycleFloorReason("machine-not-running"); yield break; }
            if (CycleDishWorkPending()) { CycleFloorReason("dish-work-pending"); yield break; }
            var mess = FindMess(true);
            int waits = dishwasherCycleWaits.TryGetValue(cur.Index, out var count) ? count : 0;
            var legal = DishPolicy.CycleActions(true, false, mess != Entity.Null, waits);
            if (legal.Length == 0) { CycleFloorReason("no-reachable-mess"); yield break; }
            string state = "cycle-floor:" + (FindMopStand() != null ? "mop" : "hand")
                + ":" + (waitingAtDoor > 0 ? "door" : "clear");
            string action = dishPolicy.Choose(state, legal, dutyRandom.NextDouble(), dutyRandom.NextDouble());
            Log("DISH cycle-floor action=" + action + " reason=machine-running mess=" + mess.Index);
            int agent = cur.Index;
            float started = Now, nextCheck = Now, deadline = Now + (action == "wait" ? .6f : 10f);
            bool interrupted = false, cleaned = false;
            string interruptReason = null;
            string key = "mess:" + mess.Index;
            dishwasherFloorTrips.Add(agent);
            try
            {
                if (action == "floor")
                {
                    if (ClaimedByOther(key)) { R = false; yield break; }
                    Claim(key);
                    try
                    {
                        foreach (var step in LiveCleanMess(mess))
                        {
                            if (Now >= nextCheck)
                            {
                                Snapshot(); nextCheck = Now + .3f;
                                interruptReason = CycleFloorStopReason();
                                // One plate cycle is shorter than a round: finish it, the plates are clean already.
                                interrupted = interruptReason != null && !(HoldsMop() && interruptReason == "machine-finished" && !PlatesUrgent());
                            }
                            if (interrupted || Now >= deadline + (HoldsMop() ? 20 : 0)) break;
                            yield return step;
                        }
                        cleaned = MessGone(mess);
                    }
                    finally
                    {
                        Release(key);
                        body.Act = false; body.Grab = false; body.MoveWorld = Vector2.zero;
                    }
                }
                else
                {
                    Status = "Waiting for dishwasher";
                    body.Act = false; body.MoveWorld = Vector2.zero;
                    while (Now < deadline)
                    {
                        if (Now >= nextCheck)
                        {
                            Snapshot(); nextCheck = Now + .3f;
                            interruptReason = CycleFloorStopReason();
                            interrupted = interruptReason != null;
                        }
                        if (interrupted) break;
                        yield return 0;
                    }
                }
                // Finish returning equipment before normal plate work can resume.
                if (HoldsMop()) foreach (var step in ReleaseMop()) yield return step;
                ObserveCycleFloor(state, action, cleaned, interrupted, !MessGone(mess), !HoldsMop(), Now - started, interruptReason);
                if (action == "wait" && !interrupted) dishwasherCycleWaits[agent] = waits + 1;
                else dishwasherCycleWaits.Remove(agent);
                if (cleaned) RecordServiceWork("cleared", mess, Entity.Null);
                R = true;
            }
            finally
            {
                dishwasherFloorTrips.Remove(agent);
                body.Act = false; body.Grab = false; body.MoveWorld = Vector2.zero;
            }
        }

        HashSet<int> MopIds()
        {
            if (mopIds != null) return mopIds;
            BuildIndexes();
            var set = new HashSet<int>();
            foreach (var it in allItems)
            {
                if (it.Properties == null) continue;
                bool clean = false, equip = false;
                foreach (var p in it.Properties)
                {
                    // Floor buffers also use CToolClean, but cannot remove a spill.
                    if (p is CToolClean tool && tool.CanReplace) clean = true;
                    else if (p is CEquippableTool) equip = true;
                }
                if (clean && equip) set.Add(it.ID);
            }
            mopIds = set;
            return set;
        }

        bool HoldsMop()
        {
            var t = CurrentTool();
            return t != Entity.Null && EntityManager.HasComponent<CItem>(t) && MopIds().Contains(EntityManager.GetComponentData<CItem>(t).ID);
        }

        int HoldsMopFn() { return HoldsMop() ? 1 : 0; }

        // Guests can close the way to the bucket for a long time. A counter in the kitchen will do, unless the cook needs them all.
        Entity MopCounter()
        {
            var free = InnerCounters(); if (free.Count < 3) return Entity.Null;
            return free.Select(a => new { a.E, Steps = CookWalkSteps(a) }).Where(a => a.Steps >= 0).OrderBy(a => a.Steps).Select(a => a.E).FirstOrDefault();
        }
        Appl FindMopStand()
        {
            var ids = MopIds();
            if (IsLearningDishwasher)
            {
                var left = Appls.FirstOrDefault(a => IsStash(a) && ids.Contains(a.HeldId) && !Reserved.Contains(a.E) && MopReachable(a));
                if (left != null) return left;
            }
            foreach (var a in Appls)
                if (a.IsProvider && ids.Contains(a.Prov.ProvidedItem != 0 ? a.Prov.ProvidedItem : a.Prov.DefaultProvidedItem) && (a.Prov.Available > 0 || ids.Contains(a.HeldId)) && MopReachable(a))
                    return a;
            return null;
        }

        bool WalkTo(HashSet<Vector2Int> goals, HashSet<Vector2Int> blocked, bool kitchen)
        {
            if (!kitchen) return nav.ServicePath(MyPos, goals, false, blocked) != null;
            goals.ExceptWith(blocked);
            return goals.Count > 0 && nav.Path(MyPos, goals, blocked) != null;
        }
        // A mop cleans the tile it stands on, a hand the tile in front. Dirt below an occupied chair can only be reached by hand.
        bool MopReaches(Entity mess, bool kitchen) => WalkTo(new HashSet<Vector2Int> { Nav.Cell(PosOf(mess)) }, MovementTraffic(), kitchen);
        bool HandReaches(Entity mess, bool kitchen) => WalkTo(new HashSet<Vector2Int>(nav.StandingCells(PosOf(mess))), ServerTraffic(), kitchen);
        bool TeammateNear(Vector3 pos, float distance) => agents.Any(a => a != cur && !a.RemoveMe && HasInteractionPosition(a.Me) && FlatDistance(PosOf(a.Me), pos) < distance * distance);
        float messReasonAt;
        // The game keeps the entity for a moment after the stain is gone; its place on the floor goes first.
        bool MessGone(Entity mess) => !HasInteractionPosition(mess) || !EntityManager.HasComponent<CMess>(mess);
        float MessWorth(Entity mess) => !MessGone(mess) ? Manners().DirtCost(SpotKey(PosOf(mess))) : 0;

        /// <summary>The mess that costs the team most for the walk it takes. The kitchen is only entered while nobody works right there.</summary>
        Entity FindMess(bool unclaimed = false)
        {
            var em = EntityManager;
            Entity best = Entity.Null; float top = float.NegativeInfinity; int water = 0, waiting = 0, outside = 0, busy = 0, far = 0;
            bool equipped = HoldsMop();
            bool mop = equipped || (Now >= mopDisabledUntil && CurrentTool() == Entity.Null && FindMopStand() != null);
            using (var q = em.CreateEntityQuery(typeof(CMess), typeof(CPosition)))
            using (var ents = q.ToEntityArray(Allocator.TempJob))
                foreach (var e in ents)
                {
                    if (DriesAlone(e)) { water++; continue; }
                    if ((unclaimed && ClaimedByOther("mess:" + e.Index)) || (messBadUntil.TryGetValue(e, out float until) && Now < until)) { waiting++; continue; }
                    var pos = em.GetComponentData<CPosition>(e).Position;
                    bool kitchen = nav.IsKitchen(pos);
                    if ((!kitchen && !nav.IsDining(pos)) || !nav.Walkable(Nav.Cell(pos)) || (kitchen && !IsLearningDishwasher)) { outside++; continue; }
                    if (kitchen && TeammateNear(pos, 1.3f)) { busy++; continue; }
                    float score = 4f * MessWorth(e) - Vector3.Distance(pos, MyPos) / 3f;
                    if (score <= top) continue;
                    if (!(mop && MopReaches(e, kitchen)) && !(!equipped && HandReaches(e, kitchen))) { far++; continue; }
                    top = score; best = e;
                }
            if (best == Entity.Null && water + waiting + outside + busy + far > 0 && Now >= messReasonAt)
            {
                messReasonAt = Now + 10f;
                Log("FLOOR nothing to clean now: drying=" + water + " tried-or-taken=" + waiting + " outside=" + outside + " teammate-there=" + busy + " no-way=" + far + " mop=" + mop);
            }
            return best;
        }

        bool MopReachable(Appl a)
        {
            if (a.IsTable) return false;
            var cells = new HashSet<Vector2Int>(nav.StandingCells(a.Pos));
            if (IsLearningDishwasher) return WalkTo(cells, ServerTraffic(), true);   // free to walk through both rooms
            return !nav.IsKitchen(a.Pos) && nav.ServicePath(MyPos, cells, false, ServerTraffic()) != null;
        }

        Entity CleanerStash() => Appls.Where(a => IsStash(a) && a.Held == Entity.Null
                && !ServerBuffet(a) && !IsReturnCounter(a) && !Reserved.Contains(a.E)
                && nav.ServicePath(MyPos, new HashSet<Vector2Int>(nav.StandingCells(a.Pos)), false, ServerTraffic()) != null)
            .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).Select(a => a.E).FirstOrDefault();

        IEnumerable<int> CleanFloorOnly()
        {
            R = false;
            if (MyHeld() != Entity.Null && ItemId(MyHeld()) == DisposableRubbish)
            {
                foreach (var _ in CleanerDiscardWaste()) yield return 0;
                yield break;
            }
            if (MyHeld() != Entity.Null)
            {
                var stash = CleanerStash();
                if (stash != Entity.Null) foreach (var _ in PutOn(stash)) yield return 0;
                Status = "Putting down held item";
                yield break;
            }
            if (CurrentTool() != Entity.Null && !HoldsMop())
            {
                // A tool inherited from another role must be parked without touching a table.
                var stash = CleanerStash();
                if (stash != Entity.Null)
                {
                    foreach (var _ in Go(stash)) yield return 0;
                    if (R) foreach (var _ in ActUntilChanged(stash, () => CurrentTool() == Entity.Null ? 0 : 1)) yield return 0;
                }
                Status = "Putting down equipment";
                yield break;
            }
            foreach (var _ in CleanerWasteCycle()) yield return 0;
            if (R || MyHeld() != Entity.Null) yield break;
            foreach (var _ in RecoverCleanerMop()) yield return 0;
            var mess = FindMess();
            if (mess == Entity.Null) { Status = "Waiting for floor mess"; yield break; }
            string key = "mess:" + mess.Index;
            if (ClaimedByOther(key)) yield break;
            Claim(key);
            try
            {
                foreach (var _ in DoMop(mess)) yield return 0;
                if (R) RecordServiceWork("cleared", mess, Entity.Null);
            }
            finally { Release(key); }
        }

        // Every stain a round with the mop would pass.
        List<(float x, float z)> RoundSpots(Entity first)
        {
            var spots = new List<(float x, float z)>();
            using (var q = EntityManager.CreateEntityQuery(typeof(CMess), typeof(CPosition)))
            using (var ents = q.ToEntityArray(Allocator.TempJob))
                foreach (var e in ents)
                {
                    var p = PosOf(e); bool inKitchen = nav.IsKitchen(p);
                    if (e != first && (DriesAlone(e) || ClaimedByOther("mess:" + e.Index) || !nav.Walkable(Nav.Cell(p)) || (inKitchen ? !IsLearningDishwasher : !nav.IsDining(p)))) continue;
                    spots.Add((p.x, p.z));
                }
            return spots;
        }

        /// <summary>Clean one mess, by hand or with the mop: whichever has cost less time in this part of the restaurant.</summary>
        IEnumerable<int> DoMop(Entity mess)
        {
            R = false;
            if (!HasInteractionPosition(mess)) yield break;
            int who = cur != null ? cur.Index : -1; var pos = PosOf(mess);
            bool kitchen = IsLearningDishwasher && nav.IsKitchen(pos), equipped = HoldsMop();
            if (kitchen) kitchenFloorTrips.Add(who);
            try
            {
                Snapshot();
                var stand = !equipped && Now >= mopDisabledUntil && MyHeld() == Entity.Null && CurrentTool() == Entity.Null ? FindMopStand() : null;
                bool mop = (equipped || stand != null) && MopReaches(mess, kitchen), hand = !equipped && HandReaches(mess, kitchen);
                var round = equipped ? new List<(float x, float z)>() : RoundSpots(mess);
                string context = "stain:" + (kitchen ? "kitchen" : "dining") + (round.Count >= 3 ? ":many" : ""); var ways = new[] { "hand", "round" };
                float back = 0;
                if (mop && hand)
                {
                    float direct = Vector3.Distance(MyPos, pos) / 3f; back = Vector3.Distance(stand.Pos, pos) / 3f;
                    float each = WayRules.PerSpot(WayRules.Round((MyPos.x, MyPos.z), (stand.Pos.x, stand.Pos.z), round), round.Count) + 1;
                    // Each way is measured on its own. Hands that keep being interrupted say nothing against the mop.
                    mop = ways[Methods().ChooseMeasured(context, ways, new List<double> { direct + 3, each }, .5)] == "round";
                    Log("FLOOR choice " + (mop ? "round of " + round.Count + " " : "hand ") + string.Join("; ", Methods().Lines(context)));
                }
                if (mop && IsLearningDishwasher) kitchenFloorTrips.Add(who);   // the bucket can be on the other side
                if (!mop && !hand) { messBadUntil[mess] = Now + 3f; yield break; }
                float began = Now, paused = pausedTotal, lost = dayDirt, worth = MessWorth(mess);
                foreach (var step in CleanMess(mess, mop, stand, kitchen)) yield return step;
                bool ok = R; float seconds = Now - began - (pausedTotal - paused);
                Log("FLOOR " + (mop ? "mop " : "hand ") + (kitchen ? "kitchen " : "dining ") + SpotKey(pos) + " worth=" + worth.ToString("F1") + "s/min seconds=" + seconds.ToString("F1") + " cleaned=" + ok);
                if (!equipped) floorTrials.Add(new FloorTrial { Context = context, Way = mop ? "round" : "hand", At = Now, Seconds = seconds + (mop ? back : 0), Lost = lost, Ok = ok, Owner = who, Spots = ok ? 1 : 0 });
                else
                {
                    // Another stain of the same round.
                    var t = floorTrials.LastOrDefault(x => x.Owner == who && x.Way == "round");
                    if (t != null) { t.Seconds += seconds; t.At = Now; if (ok) { t.Ok = true; t.Spots++; } }
                }
                R = ok;
            }
            finally { kitchenFloorTrips.Remove(who); }
        }
        IEnumerable<int> CleanMess(Entity mess, bool mop, Appl stand, bool kitchen)
        {
            R = false;
            string who = cur != null ? cur.Name : "bot";
            Status = "Yerleri temizliyor";
            if (mop && !HoldsMop())
            {
                foreach (var _ in Go(stand.E)) yield return 0;
                if (R)
                {
                    foreach (var _ in GrabUntilChanged(stand.E, HoldsMopFn)) yield return 0;
                    foreach (var _ in Pause(0.3f)) yield return 0;
                }
                if (!HoldsMop()) mopDisabledUntil = Now + 3f;
            }

            if (HoldsMop())
            {
                // Kitchen.Mop cleans the tool user's current tile without Act.
                body.Act = false;
                body.MoveWorld = Vector2.zero;
                float until = Now + 12f, held = 0;
                while (Now < until && HasInteractionPosition(mess) && HoldsMop())
                {
                    var pos = PosOf(mess);
                    var cell = Nav.Cell(pos);
                    if ((!kitchen && !nav.IsDining(pos)) || !nav.Walkable(cell)) break;
                    if (kitchen && PassingTeammate() != null) { if (held > 2.5f) break; float stop = Now; foreach (var _ in YieldServerTraffic()) yield return 0; held += Math.Max(.05f, Now - stop); continue; }
                    if (Nav.Cell(MyPos) == cell)
                    {
                        // The game's deferred entity removal can take another frame.
                        foreach (var step in WaitFor(() => MessGone(mess), 0.4f)) yield return step;
                        break;
                    }
                    var path = GoPath(new HashSet<Vector2Int> { cell });
                    if (path == null || path.Count == 0 || StepHasTraffic(MyPos, path[0]))
                    {
                        // Somebody is working there. The walk to the bucket is already paid, so give it a moment.
                        if (held > 2.5f) break;
                        float stop = Now; foreach (var _ in YieldServerTraffic()) yield return 0;
                        held += Math.Max(.05f, Now - stop); continue;
                    }
                    foreach (var step in WalkShortStep(path[0], 0.4f))
                    {
                        yield return step;
                        if (!HasInteractionPosition(mess) || !HoldsMop()) break;
                    }
                    body.MoveWorld = Vector2.zero;
                }
                R = MessGone(mess);
                if (R) Status = "Cleaned the floor";
                else messBadUntil[mess] = Now + 3f;
                yield break;
            }

            // Probe targets can change as customers cross the floor. Re-approach briefly
            // from another dining cell instead of abandoning this mess for a minute.
            var tried = new HashSet<Vector2Int>(); string stopped = "gone";
            for (int attempt = 0; attempt < 3 && HasInteractionPosition(mess); attempt++)
            {
                var pos = PosOf(mess);
                if (!kitchen && nav.IsKitchen(pos)) break;
                if (attempt > 0)
                {
                    body.Act = false;
                    foreach (var _ in YieldServerTraffic()) yield return 0;
                    var alternatives = nav.StandingCells(pos).Where(c => !tried.Contains(c)
                        && (kitchen || nav.IsDining(Nav.Center(c)))).OrderBy(c => (Nav.Center(c) - MyPos).sqrMagnitude);
                    foreach (var cell in alternatives)
                    {
                        var path = GoPath(new HashSet<Vector2Int> { cell });
                        if (path == null || path.Count == 0) continue;
                        float moveStart = Now;
                        foreach (var point in path)
                        {
                            if (Now - moveStart > 2f || !HasInteractionPosition(mess)) break;
                            foreach (var _ in WalkShortStep(point, 0.4f)) yield return 0;
                        }
                        break;
                    }
                }
                // The time to get there depends on how far it is: a fixed four seconds sent it off for nothing.
                var way = GoPath(new HashSet<Vector2Int>(nav.StandingCells(pos)));
                foreach (var _ in Go(mess, WayRules.WalkLimit(way?.Count ?? 0))) yield return 0;
                tried.Add(Nav.Cell(MyPos));
                if (!R) { stopped = "could not get there or face it"; continue; }
                float t0 = Now, aimed = Now;
                while (Now - t0 < 15f && HasInteractionPosition(mess))
                {
                    body.MoveWorld = Vector2.zero;
                    if (AttemptTarget() == mess) aimed = Now;
                    else if (Now - aimed < .5f && (kitchen || !nav.IsKitchen(MyPos)))
                    {
                        // Pushed a little off: turn back to the stain instead of giving the whole trip up.
                        body.Act = false; var back = TowardsDir(mess);
                        if (!StepHasTraffic(MyPos, MyPos + new Vector3(back.x, 0, back.y) * .04f)) body.MoveWorld = back * .28f;
                        yield return 0; continue;
                    }
                    if (AttemptTarget() != mess || (!kitchen && nav.IsKitchen(MyPos))) { stopped = "aims at " + ApplianceName(AttemptTarget()); break; }
                    // Someone sitting or working beside the spot is no reason to stop; someone who has to get through is.
                    if (CustomerPositions().Any(p => FlatDistance(p, MyPos) < .3f) || (kitchen && PassingTeammate() != null))
                    {
                        body.Act = false; stopped = "gave way";
                        foreach (var _ in YieldServerTraffic()) yield return 0;
                        break;
                    }
                    body.Act = true; stopped = "still dirty";
                    yield return 0;
                }
                body.Act = false;
                body.MoveWorld = Vector2.zero;
            }
            body.Act = false;
            body.MoveWorld = Vector2.zero;
            R = MessGone(mess);
            if (!R) { messTries.TryGetValue(mess, out int failed); messTries[mess] = failed + 1; messBadUntil[mess] = Now + Math.Min(30f, 4f * (1 << Math.Min(3, failed))); Log(who + ": floor mess will be retried, " + stopped + " at " + MyPos.ToString("F1") + " mess " + (HasInteractionPosition(mess) ? SpotKey(PosOf(mess)) : "?")); }
            else Status = "Cleaned the floor";
        }

        // A tool this bot did not want: a mop, extinguisher or anything else that keeps its hands from carrying.
        bool HoldsStrayTool()
        {
            var t = CurrentTool();
            if (t == Entity.Null || HoldsTray() || HoldsKnife()) return false;
            return HoldsMop() || (EntityManager.HasComponent<CEquippableTool>(t) && !EntityManager.GetComponentData<CEquippableTool>(t).CanHoldItems);
        }
        readonly HashSet<int> toolReturns = new HashSet<int>();   // a cook may leave the kitchen to bring a tool back

        /// <summary>Put the tool back where it came from (or on a free counter) so the hands can carry things again.</summary>
        IEnumerable<int> ReleaseMop()
        {
            R = true;
            int who = cur != null ? cur.Index : -1; bool dining = IsFloorCleaner || IsLearningDishwasher;
            Func<int> held = () => HoldsStrayTool() ? 1 : 0;
            toolReturns.Add(who);
            try
            {
                var tried = new HashSet<Entity>();
                for (int attempt = 0; attempt < 3 && HoldsStrayTool(); attempt++)
                {
                    Snapshot();
                    int tool = ItemId(CurrentTool()); Status = "Putting back " + Dump.Name(tool);
                    Entity spot = Entity.Null;
                    foreach (var a in Appls)
                        if (!tried.Contains(a.E) && a.IsProvider && (a.Prov.ProvidedItem != 0 ? a.Prov.ProvidedItem : a.Prov.DefaultProvidedItem) == tool
                            && (dining ? MopReachable(a) && (!IsLearningDishwasher || CookWalkSteps(a) >= 0) : Reachable(a))) { spot = a.E; break; }
                    if (spot == Entity.Null && IsLearningDishwasher) spot = MopCounter();
                    if (spot == Entity.Null) spot = dining ? CleanerStash() : FreeStash(MyPos);
                    if (spot == Entity.Null) break;
                    tried.Add(spot);
                    foreach (var _ in Go(spot)) yield return 0;
                    if (!R) continue;
                    foreach (var _ in ActUntilChanged(spot, held)) yield return 0;
                    if (HoldsStrayTool()) foreach (var _ in GrabUntilChanged(spot, held)) yield return 0;
                    if (IsFloorCleaner && !HoldsMop()) cleanerMopSpots[cur.Index] = spot;
                    if (!HoldsStrayTool()) Log((cur != null ? cur.Name : "bot") + " put back " + Dump.Name(tool) + " at " + ApplianceName(spot));
                }
            }
            finally { toolReturns.Remove(who); }
            if (HoldsStrayTool()) { Log((cur != null ? cur.Name : "bot") + ": could not put the tool down"); mopDisabledUntil = Now + 10f; }
            else mopDisabledUntil = 0;   // the bucket works again
            R = !HoldsStrayTool();
        }
    }
}
