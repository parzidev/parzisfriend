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

        readonly HashSet<int> dishwasherFloorTrips = new HashSet<int>();
        readonly Dictionary<int, int> dishwasherCycleWaits = new Dictionary<int, int>();
        bool DishwasherFloorNavigation => cur != null && dishwasherFloorTrips.Contains(cur.Index);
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
                        foreach (var step in DoMop(mess))
                        {
                            if (Now >= nextCheck)
                            {
                                Snapshot(); nextCheck = Now + .3f;
                                interruptReason = CycleFloorStopReason();
                                interrupted = interruptReason != null;
                            }
                            if (interrupted || Now >= deadline) break;
                            yield return step;
                        }
                        cleaned = !EntityManager.Exists(mess);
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
                ObserveCycleFloor(state, action, cleaned, interrupted, EntityManager.Exists(mess), !HoldsMop(), Now - started, interruptReason);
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

        Appl FindMopStand()
        {
            var ids = MopIds();
            foreach (var a in Appls)
                if (a.IsProvider && ids.Contains(a.Prov.ProvidedItem != 0 ? a.Prov.ProvidedItem : a.Prov.DefaultProvidedItem) && (a.Prov.Available > 0 || ids.Contains(a.HeldId)) && MopReachable(a))
                    return a;
            return null;
        }

        /// <summary>The nearest mess on the floor that is not marked as a problem.</summary>
        Entity FindMess(bool unclaimed = false)
        {
            var em = EntityManager;
            Entity best = Entity.Null; float bd = 1e9f;
            bool equipped = HoldsMop();
            var blocked = equipped ? MovementTraffic() : ServerTraffic();
            using (var q = em.CreateEntityQuery(typeof(CMess), typeof(CPosition)))
            using (var ents = q.ToEntityArray(Allocator.TempJob))
                foreach (var e in ents)
                {
                    if (unclaimed && ClaimedByOther("mess:" + e.Index)) continue;
                    if (messBadUntil.TryGetValue(e, out float until) && Now < until) continue;
                    var pos = em.GetComponentData<CPosition>(e).Position;
                    if (!nav.IsDining(pos) || !nav.Walkable(Nav.Cell(pos))) continue;
                    var goals = equipped ? new HashSet<Vector2Int> { Nav.Cell(pos) }
                        : new HashSet<Vector2Int>(nav.StandingCells(pos));
                    if (nav.ServicePath(MyPos, goals, false, blocked) == null) continue;
                    float d = (pos - MyPos).sqrMagnitude;
                    if (d < bd) { bd = d; best = e; }
                }
            return best;
        }

        bool MopReachable(Appl a) => !a.IsTable && !nav.IsKitchen(a.Pos)
            && nav.ServicePath(MyPos, new HashSet<Vector2Int>(nav.StandingCells(a.Pos)), false, ServerTraffic()) != null;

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

        /// <summary>Prefer an accessible mop, then clean only the selected floor entity.</summary>
        IEnumerable<int> DoMop(Entity mess)
        {
            R = false;
            string who = cur != null ? cur.Name : "bot";
            Status = "Yerleri temizliyor";
            if (!HoldsMop() && Now >= mopDisabledUntil && MyHeld() == Entity.Null && CurrentTool() == Entity.Null)
            {
                Snapshot();
                var stand = FindMopStand();
                if (stand != null)
                {
                    foreach (var _ in Go(stand.E)) yield return 0;
                    if (R)
                    {
                        foreach (var _ in GrabUntilChanged(stand.E, HoldsMopFn)) yield return 0;
                        foreach (var _ in Pause(0.3f)) yield return 0;
                    }
                    if (!HoldsMop()) mopDisabledUntil = Now + 3f;
                }
            }

            if (HoldsMop())
            {
                // Kitchen.Mop cleans the tool user's current tile without Act.
                body.Act = false;
                body.MoveWorld = Vector2.zero;
                float until = Now + 12f;
                while (Now < until && HasInteractionPosition(mess) && HoldsMop())
                {
                    var pos = PosOf(mess);
                    var cell = Nav.Cell(pos);
                    if (!nav.IsDining(pos) || !nav.Walkable(cell)) break;
                    if (Nav.Cell(MyPos) == cell)
                    {
                        // The game's deferred entity removal can take another frame.
                        foreach (var step in WaitFor(() => !EntityManager.Exists(mess), 0.4f)) yield return step;
                        break;
                    }
                    var path = GoPath(new HashSet<Vector2Int> { cell });
                    if (path == null || path.Count == 0 || StepHasTraffic(MyPos, path[0])) break;
                    foreach (var step in WalkShortStep(path[0], 0.4f))
                    {
                        yield return step;
                        if (!HasInteractionPosition(mess) || !HoldsMop()) break;
                    }
                    body.MoveWorld = Vector2.zero;
                }
                R = !EntityManager.Exists(mess);
                if (R) Status = "Cleaned the floor";
                else messBadUntil[mess] = Now + 1f;
                yield break;
            }

            // Probe targets can change as customers cross the floor. Re-approach briefly
            // from another dining cell instead of abandoning this mess for a minute.
            var tried = new HashSet<Vector2Int>();
            for (int attempt = 0; attempt < 3 && HasInteractionPosition(mess); attempt++)
            {
                var pos = PosOf(mess);
                if (nav.IsKitchen(pos)) break;
                if (attempt > 0)
                {
                    body.Act = false;
                    foreach (var _ in YieldServerTraffic()) yield return 0;
                    var alternatives = nav.StandingCells(pos).Where(c => !tried.Contains(c)
                        && nav.IsDining(Nav.Center(c))).OrderBy(c => (Nav.Center(c) - MyPos).sqrMagnitude);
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
                foreach (var _ in Go(mess, 4f)) yield return 0;
                tried.Add(Nav.Cell(MyPos));
                if (!R) continue;
                float t0 = Now;
                while (Now - t0 < 15f && HasInteractionPosition(mess))
                {
                    body.MoveWorld = Vector2.zero;
                    if (AttemptTarget() != mess || nav.IsKitchen(MyPos)) break;
                    if (StepHasTraffic(MyPos, MyPos))
                    {
                        body.Act = false;
                        foreach (var _ in YieldServerTraffic()) yield return 0;
                        break;
                    }
                    body.Act = true;
                    yield return 0;
                }
                body.Act = false;
                body.MoveWorld = Vector2.zero;
            }
            body.Act = false;
            body.MoveWorld = Vector2.zero;
            R = !EntityManager.Exists(mess);
            if (!R) { messBadUntil[mess] = Now + 2f; Log(who + ": floor mess will be retried"); }
            else Status = "Cleaned the floor";
        }

        /// <summary>Put the mop back on its bucket (or a free counter) so the hands can carry things again.</summary>
        IEnumerable<int> ReleaseMop()
        {
            R = true;
            for (int attempt = 0; attempt < 3 && HoldsMop(); attempt++)
            {
                Snapshot();
                Entity spot = Entity.Null;
                foreach (var a in Appls)
                    if (a.IsProvider && MopIds().Contains(a.Prov.ProvidedItem != 0 ? a.Prov.ProvidedItem : a.Prov.DefaultProvidedItem) && ((IsFloorCleaner || IsLearningDishwasher) ? MopReachable(a) : Reachable(a))) { spot = a.E; break; }
                if (spot == Entity.Null) spot = (IsFloorCleaner || IsLearningDishwasher) ? CleanerStash() : FreeStash(MyPos);
                if (spot == Entity.Null) break;
                foreach (var _ in Go(spot)) yield return 0;
                if (!R) continue;
                foreach (var _ in ActUntilChanged(spot, HoldsMopFn)) yield return 0;
                if (IsFloorCleaner && !HoldsMop()) cleanerMopSpots[cur.Index] = spot;
            }
            if (HoldsMop()) { Log((cur != null ? cur.Name : "bot") + ": could not put the mop down"); mopDisabledUntil = Now + 300f; }
            R = !HoldsMop();
        }
    }
}
