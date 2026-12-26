using System;
using System.Collections.Generic;
using System.Linq;
using Kitchen;
using KitchenData;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        bool R;   // result of the last primitive (iterators cannot return values)
        readonly Dictionary<int, float> failUntil = new Dictionary<int, float>();
        readonly HashSet<int> loggedPlans = new HashSet<int>();

        // ====================================================== primitives

        /// <summary>Walk to a cell next to the target and face it until the game's interaction probe points at it.</summary>
        bool HasInteractionPosition(Entity target) => target != Entity.Null && EntityManager.Exists(target)
            && EntityManager.HasComponent<CPosition>(target);

        bool OnFire(Entity e) => e != Entity.Null && EntityManager.Exists(e)
            && EntityManager.HasComponent<CIsOnFire>(e);

        bool IsServer => cur != null && cur.Role == BotRole.Server;
        bool IsFloorCleaner => cur != null && cur.Role == BotRole.Dishwasher && cur.Spec.CleanFloorsOnly;
        bool DedicatedWasherOnDuty() => agents.Any(a => a != cur && !a.RemoveMe
            && a.Role == BotRole.Dishwasher && !a.Spec.CleanFloorsOnly && HasInteractionPosition(a.Me));
        bool UsesServiceNavigation => IsServer || ReliefServing || IsFloorCleaner || DishwasherFloorNavigation;

        HashSet<Vector2Int> ServerTraffic()
        {
            var cells = new HashSet<Vector2Int>();
            foreach (var other in agents)
                if (other != cur && !other.RemoveMe && HasInteractionPosition(other.Me))
                    cells.Add(Nav.Cell(PosOf(other.Me)));
            return cells;
        }

        IEnumerable<int> Go(Entity target, float timeout = 30f, bool takingOrder = false)
        {
            List<Vector3> WalkPath(HashSet<Vector2Int> cells) => takingOrder ? OrderPath(cells) : GoPath(cells);
            var walkingAgent = cur;
            try
            {
            R = false;
            float t0 = Now;
            var banned = new HashSet<Vector2Int>();
            float lastTel = Now;
            while (true)
            {
                if (!HasInteractionPosition(target) || OnFire(target)) { R = false; yield break; }
                if (Now - t0 > timeout) { Log("Go: timeout"); yield break; }
                var tpos = PosOf(target);
                var goals = ServiceCells(target, tpos, banned);
                bool washerTable = IsLearningDishwasher && !ReliefServing && EntityManager.HasComponent<CApplianceTable>(target);
                if (!washerTable && !takingOrder && !UsesServiceNavigation && goals.Count == 0) goals = new HashSet<Vector2Int>(nav.StandingCells(tpos, filtered: false).Where(c => !banned.Contains(c)));
                if (goals.Count == 0)
                {
                    if (takingOrder || UsesServiceNavigation) yield break;
                    if (banned.Count > 0) { banned.Clear(); continue; }
                    Log("Go: no standing cell for " + ApplianceName(target) + " " + nav.Describe(Nav.Cell(tpos)));
                    yield break;
                }
                var path = WalkPath(goals);
                if (!washerTable && !takingOrder && !UsesServiceNavigation && path == null)
                {
                    // the strict 'game can reach' filter may have hidden the only walkable side: retry with every adjacent cell
                    var all = new HashSet<Vector2Int>(nav.StandingCells(tpos, filtered: false));
                    path = GoPath(all);
                    if (path != null) goals = all;
                }
                if (path == null && (UsesServiceNavigation || IsLearningDishwasher))
                {
                    foreach (var _ in YieldServerTraffic()) yield return 0;
                    path = WalkPath(goals);
                    if (path == null && HelpWaits(t0)) { HelperBlocked(goals); foreach (var _ in Pause(.25f)) yield return 0; continue; }
                    if (path == null) yield break;
                }
                if (path == null) { Log("Go: no path to " + ApplianceName(target) + " from " + MyPos.ToString("F1")); yield break; }

                var walkTrial = ChooseWalk(goals, takingOrder, path);
                path = walkTrial.Path;
                int wp = 0; bool again = false;
                float bestDistance = float.PositiveInfinity, lastProgress = Now;
                while (wp < path.Count)
                {
                    if (!HasInteractionPosition(target) || OnFire(target)) { R = false; yield break; }
                    if (Now - t0 > timeout) { FinishWalk(walkTrial, false); Log("Go: timeout walking"); yield break; }
                    var me = MyPos;
                    var d = new Vector2(path[wp].x - me.x, path[wp].z - me.z);
                    if (Now - lastTel > 4f) { lastTel = Now; Log($"walking to {ApplianceName(target)}: at {me.ToString("F1")} waypoint {wp}/{path.Count} {path[wp].ToString("F0")}"); }
                    // An agent can orbit a waypoint without moving any closer. Track actual
                    // approach and accept the intermediate tile even if a frame skips its centre.
                    float distance = d.magnitude;
                    if (distance < .2f || (wp + 1 < path.Count && distance < .37f && Nav.Cell(me) == Nav.Cell(path[wp])))
                    {
                        WalkEdgeResult(walkTrial, wp, true);
                        wp++; bestDistance = float.PositiveInfinity; lastProgress = Now;
                        continue;
                    }
                    if (UsesServiceNavigation && occupiedSeats.Contains(Nav.Cell(path[wp])))
                    {
                        FinishWalk(walkTrial, false);
                        // A new path may still contain the same occupied tile this frame.
                        body.MoveWorld = Vector2.zero;
                        yield return 0;
                        path = WalkPath(goals);
                        walkTrial = ChooseWalk(goals, takingOrder, path); path = walkTrial.Path;
                        wp = 0; bestDistance = float.PositiveInfinity; lastProgress = Now;
                        if (path == null) { if (!HelpWaits(t0)) yield break; again = true; break; }
                        continue;
                    }
                    HelperAsks(path, wp);
                    if (CookMeets(path, wp, Now - lastProgress > .2f))
                    {
                        // The clock of this walk starts again once the tile is free.
                        while (CookMeets(path, wp, true)) yield return 0;
                        body.MoveWorld = Vector2.zero; bestDistance = float.PositiveInfinity; lastProgress = Now;
                        continue;
                    }
                    if (StepHasTraffic(me, path[wp]))
                    {
                        if (IsServer || ReliefServing)
                        {
                            body.MoveWorld = Vector2.zero;
                            float until = Now + .18f;
                            while (Now < until && StepHasTraffic(MyPos, path[wp])) yield return 0;
                            if (!StepHasTraffic(MyPos, path[wp])) continue;
                        }
                        WalkEdgeResult(walkTrial, wp, false);
                        FinishWalk(walkTrial, false);
                        foreach (var _ in YieldServerTraffic()) yield return 0;
                        path = WalkPath(goals);
                        walkTrial = ChooseWalk(goals, takingOrder, path); path = walkTrial.Path;
                        wp = 0; bestDistance = float.PositiveInfinity; lastProgress = Now;
                        if (path == null) { if (!HelpWaits(t0)) yield break; again = true; break; }
                        continue;
                    }
                    body.MoveWorld = d.normalized;
                    if (distance < bestDistance - .045f) { bestDistance = distance; lastProgress = Now; }
                    else if (Now - lastProgress > 1.5f)
                    {
                        // something (customer, player, a corner) is in the way: avoid that cell for a while, sidestep and re-plan
                        WalkEdgeResult(walkTrial, wp, false);
                        FinishWalk(walkTrial, false);
                        nav.BlockTemp(Nav.Cell(path[wp]), 3f);
                        foreach (var _ in YieldServerTraffic()) yield return 0;
                        if (!HasInteractionPosition(target) || OnFire(target)) { R = false; yield break; }
                        path = WalkPath(goals);
                        walkTrial = ChooseWalk(goals, takingOrder, path); path = walkTrial.Path;
                        wp = 0; bestDistance = float.PositiveInfinity; lastProgress = Now;
                        if (path == null) { if (!HelpWaits(t0)) yield break; again = true; break; }
                        continue;
                    }
                    yield return 0;
                }

                if (again) { HelperBlocked(goals); foreach (var _ in Pause(.25f)) yield return 0; continue; }
                FinishWalk(walkTrial);

                // face the target
                var cell = Nav.Cell(MyPos);
                float f0 = Now; int hits = 0;
                while (Now - f0 < 1.3f)
                {
                    if (!HasInteractionPosition(target) || OnFire(target)) { R = false; yield break; }
                    var me = MyPos; var t = PosOf(target);
                    var flank = FlankSeat(target);
                    if (flank != Entity.Null)
                    {
                        // A single small turn from the free side, then stand still.
                        // The engine's probe must resolve this table before any action.
                        body.MoveWorld = Vector2.zero;
                        if (FaceMatches(target)) { R = true; yield break; }
                        if (Now - f0 > .22f) break;
                        if (hits++ == 0 && !StepHasTraffic(me, me + (PosOf(flank)-me).normalized * .04f))
                        {
                            var face = TowardsDir(flank);
                            body.MoveWorld = new Vector2(face.x * .28f, face.y * .28f);
                        }
                        yield return 0;
                        continue;
                    }
                    bool floor = EntityManager.HasComponent<CMess>(target);   // guests beside a stain do not hide it
                    if (!floor && (takingOrder || UsesServiceNavigation) && !ServiceSideClear(t)) break;
                    if (!floor && StepHasTraffic(me, me + (PosOf(target) - me).normalized * 0.15f))
                    {
                        foreach (var _ in YieldServerTraffic()) yield return 0;
                        break;
                    }
                    var dir = new Vector2(t.x - me.x, t.z - me.z);
                    body.MoveWorld = dir.sqrMagnitude < 1e-4f ? Vector2.zero : dir.normalized;
                    yield return 0;
                    if (!HasInteractionPosition(target) || OnFire(target)) { R = false; yield break; }
                    if (AttemptTarget() == target) { if (++hits >= 3) { R = true; yield break; } }
                    else hits = 0;
                }
                banned.Add(cell);
            }
            }
            finally { body.MoveWorld = Vector2.zero; CookWalkEnds(R); if (walkingAgent != null) activeRoutes.Remove(walkingAgent); }
        }

        /// <summary>Press grab once while aimed at target. R = something changed hands.</summary>
        IEnumerable<int> Grab(Entity target)
        {
            R = false;
            if (!HasInteractionPosition(target) || OnFire(target)) yield break;
            var heldBefore = MyHeld(); var targetBefore = HeldBy(target);
            if (heldBefore == Entity.Null) NoteNeighbours();
            int idBefore = heldBefore != Entity.Null ? ItemId(heldBefore) : 0;
            for (int i = 0; i < 3; i++)
            {
                if (!HasInteractionPosition(target) || OnFire(target) || (UsesServiceNavigation && !ServiceContact(target)))
                { body.MoveWorld = Vector2.zero; body.Grab = false; R = false; yield break; }
                body.MoveWorld = ContactDirection(target);
                body.Grab = !UsesServiceNavigation || FaceMatches(target); yield return 0;
            }
            for (int i = 0; i < 12; i++)
            {
                if (!HasInteractionPosition(target) || OnFire(target) || (UsesServiceNavigation && !ServiceContact(target)))
                { body.MoveWorld = Vector2.zero; body.Grab = false; R = false; yield break; }
                body.MoveWorld = ContactDirection(target);
                yield return 0;
                if (!HasInteractionPosition(target) || OnFire(target) || (UsesServiceNavigation && !ServiceContact(target)))
                { body.MoveWorld = Vector2.zero; body.Grab = false; R = false; yield break; }
                if (MyHeld() != heldBefore || HeldBy(target) != targetBefore) break;
            }
            for (int i = 0; i < 3; i++)
            {
                if (!HasInteractionPosition(target) || OnFire(target) || (UsesServiceNavigation && !ServiceContact(target)))
                { body.MoveWorld = Vector2.zero; body.Grab = false; R = false; yield break; }
                body.MoveWorld = ContactDirection(target); yield return 0;
            }
            if (!HasInteractionPosition(target) || OnFire(target) || (UsesServiceNavigation && !ServiceContact(target)))
                { body.MoveWorld = Vector2.zero; body.Grab = false; R = false; yield break; }
            int idAfter = MyHeld() != Entity.Null ? ItemId(MyHeld()) : 0;
            R = MyHeld() != heldBefore || HeldBy(target) != targetBefore || idAfter != idBefore;
        }

        int ItemId(Entity item) => item != Entity.Null && EntityManager.Exists(item) && EntityManager.HasComponent<CItem>(item) ? EntityManager.GetComponentData<CItem>(item).ID : 0;

        /// <summary>Go to a holder and take what it holds. expect = required item id (0 = anything). R = holding it.</summary>
        IEnumerable<int> TakeFrom(Entity holder, int expect, bool exact = false)
        {
            // exact = this very plate, for instance the one just washed; otherwise any clean plate will do.
            if (!exact && expect == 793377380 && MyHeld() == Entity.Null)
            {
                bool hotBatch = cur != null && hobBatches.TryGetValue(cur.Index, out var batch)
                    && batch.Started.Where((started, i) => started && !batch.Done[i]).Any();
                var attempted = new HashSet<Entity>();
                float waitUntil = Now + 1f;
                while (MyHeld() == Entity.Null)
                {
                    var source = AppOf(holder);
                    if (source == null || attempted.Contains(holder) || !LivePlateSource(source, true))
                    {
                        if (hotBatch)
                        {
                            Log($"PLATE source-unavailable e={holder.Index} count={LiveProviderCount(holder)} hot=True");
                            solved = false; R = false; yield break;
                        }
                        source = AlternativePlateSource(holder, attempted);
                    }
                    if (source == null)
                    {
                        solved = false;
                        if (Now >= waitUntil)
                        {
                            Log("PLATE no usable clean source; re-evaluate " + string.Join(";", Appls
                                .Where(a => a.IsProvider && (a.Prov.ProvidedItem == expect || a.Prov.DefaultProvidedItem == expect))
                                .Select(a => $"e={a.E.Index}:count={LiveProviderCount(a.E)}:item={LiveProviderItem(a.E)}")));
                            R = false; yield break;
                        }
                        yield return 0;
                        continue;
                    }
                    attempted.Add(source.E);
                    if (source.E != holder) Log($"PLATE alternative from={holder.Index} to={source.E.Index} count={LiveProviderCount(source.E)}");
                    foreach (var _ in CookGo(source.E)) yield return 0;
                    if (!R || !LivePlateSource(source, true))
                    {
                        if (!R) plateSourceOutcomes.Observe(source.E, source.IsProvider ? LiveProviderCount(source.E) : 1, false, Now);
                        Log($"PLATE source-changed e={source.E.Index} count={LiveProviderCount(source.E)} hot={hotBatch}");
                        solved = false; R = false;
                        if (hotBatch) yield break;
                        continue;
                    }
                    int before = source.IsProvider ? LiveProviderCount(source.E) : 1;
                    foreach (var _ in Grab(source.E)) yield return 0;
                    R = ItemId(MyHeld()) == expect;
                    plateSourceOutcomes.Observe(source.E, before, R, Now);
                    solved = false;
                    if (R) yield break;
                    Log($"TakeFrom {ApplianceName(source.E)} failed: holding {Dump.DescribeItem(EntityManager, MyHeld())} expected {Dump.Name(expect)}");
                    if (MyHeld() != Entity.Null || hotBatch) yield break;
                }
                R = ItemId(MyHeld()) == expect;
                yield break;
            }
            if (OnFire(holder)) { R = false; yield break; }
            foreach (var _ in CookGo(holder)) yield return 0;
            if (!R || OnFire(holder)) { R = false; yield break; }
            // A waiter may have returned a tray while we walked to the ingredient.
            if ((expect == TacoPrep.Meat || expect == TacoPrep.Cheese || expect == TacoPrep.Tortilla)
                && ServerTray(HeldBy(holder)))
            {
                R = false;
                yield break;
            }
            var wanted = HeldBy(holder);
            foreach (var _ in Grab(holder)) yield return 0;
            foreach (var step in PutBackMistake(holder, wanted)) yield return step;
            var h = MyHeld();
            R = h != Entity.Null && (expect == 0 || ItemId(h) == expect);
            if (!R) Log($"TakeFrom {ApplianceName(holder)} failed: holding {Dump.DescribeItem(EntityManager, h)} expected {Dump.Name(expect)}");
        }

        /// <summary>Go to a holder and put the held item on it. R = hands empty afterwards.</summary>
        IEnumerable<int> PutOn(Entity holder)
        {
            if (OnFire(holder)) { R = false; yield break; }
            foreach (var _ in CookGo(holder)) yield return 0;
            if (!R || OnFire(holder)) { R = false; yield break; }
            foreach (var _ in Grab(holder)) yield return 0;
            R = MyHeld() == Entity.Null;
            if (!R) Log($"PutOn {ApplianceName(holder)} failed: still holding {Dump.DescribeItem(EntityManager, MyHeld())}; holder has {Dump.DescribeItem(EntityManager, HeldBy(holder))}");
        }

        /// <summary>Hold the act button on a holder (chop / knead / wash ...) until done() or timeout.</summary>
        IEnumerable<int> Work(Entity target, Func<bool> done, float timeout, Action acted = null)
        {
            foreach (var _ in CookGo(target)) yield return 0;
            if (!R) yield break;
            float t0 = Now;
            while (Now - t0 < timeout)
            {
                if (OnFire(target)) { R = false; yield break; }
                if (done()) { R = true; yield break; }
                body.MoveWorld = TowardsDir(target);
                body.Act = true;
                acted?.Invoke();
                yield return 0;
            }
            R = done();
        }

        IEnumerable<int> WaitFor(Func<bool> done, float timeout)
        {
            float t0 = Now, stopped = pausedTotal;
            while (Now - t0 - (pausedTotal - stopped) < timeout) { if (done()) { R = true; yield break; } yield return 0; }
            R = done();
        }

        IEnumerable<int> Pause(float s)
        {
            float t0 = Now;
            while (Now - t0 < s) yield return 0;
        }

        // ====================================================== recipe execution

        /// <summary>Build node's item and end with it IN HAND. R = success. Nothing is stashed unless it has to be.</summary>
        IEnumerable<int> ExecStep(Node n, int depth, bool stockPrep)
        {
            R = false;
            Snapshot();
            Log(new string(' ', depth * 2) + "make " + n.Kind + " " + Dump.Name(n.Item));
            switch (n.Kind)
            {
                case NK.Fetch:
                    foreach (var _ in TakeFrom(n.Provider, n.Item)) yield return 0;
                    yield break;

                case NK.Pickup:
                    foreach (var _ in TakeFrom(n.Holder, n.Item)) yield return 0;
                    yield break;

                case NK.Frozen:
                    foreach (var step in MakeFrozenOrder(n, depth)) yield return step;
                    yield break;
                case NK.Drain:
                    foreach (var step in DrainPasta(n, depth)) yield return step;
                    yield break;
                case NK.Empty:
                    foreach (var step in ExecHand(n.Child, depth + 1)) yield return step;
                    if (!R || ItemId(MyHeld()) != n.Child.Item) { R = false; yield break; }
                    foreach (var step in DiscardHeld(n.Item)) yield return step;
                    R = R && ItemId(MyHeld()) == n.Item;
                    yield break;
                case NK.Await:
                    foreach (var step in AwaitAhead(n)) yield return step;
                    yield break;
                case NK.Split:
                {
                    foreach (var step in EnsureParent(n, depth)) yield return step;
                    if (!R) yield break;
                    Snapshot();
                    var source = FindHolderOf(n.Child.Item, n.Child);
                    if (source == Entity.Null) { R = false; yield break; }
                    if (n.Item != n.Child.Item)
                    {
                        foreach (var step in TakePortion(source, n.Child.Item, n.Item)) yield return step;
                        yield break;
                    }
                    foreach (var step in TakeFrom(source, n.Item)) yield return step;
                    yield break;
                }
                case NK.Process:
                {
                    if (n.Item == -1293050650)
                    {
                        foreach (var step in BrewCoffee(n, depth)) yield return step;
                        yield break;
                    }
                    if (n.Item == -908710218)
                    {
                        foreach (var step in BrewTea(n, depth)) yield return step;
                        yield break;
                    }
                    var freshAssemblyProcess = n;
                    // a chain of the same automatic process (cook -> cook -> cook) is one placement: start from the deepest source
                    var srcNode = n.Child;
                    while (srcNode.Kind == NK.Process && srcNode.Process == n.Process && IsAutoProcess(srcNode.Child.Item, n.Process)) srcNode = srcNode.Child;
                    bool collapsedProcess = srcNode != n.Child;
                    if (collapsedProcess) n = new Node { Kind = NK.Process, Item = n.Item, Child = srcNode, Process = n.Process, Cost = n.Cost };
                    bool requireAutomatic = collapsedProcess;
                    int srcId = n.Child.Item;
                    var near = NodePositions(n.Child);
                    var centre = near.Count > 0 ? new Vector3(near.Average(v => v.x), 0, near.Average(v => v.z)) : MyPos;
                    // is there a suitable workstation at all? (it may be busy with another bot right now - that is fine)
                    var wsAny = FindWorkstation(srcId, n.Process, out bool auto, requireFree: false, near: centre, requireAutomatic: requireAutomatic);
                    if (wsAny == null) { Log("no workstation for processing " + Dump.Name(srcId)); yield break; }
                    // build the input first, so a second cook can assemble while the first one's food is in the only oven
                    foreach (var _ in ExecHand(n.Child, depth + 1)) yield return 0;
                    if (!R) yield break;
                    // now wait for a free one
                    Appl ws = null;
                    float waitStart = Now, lastLook = -10f;
                    while (true)
                    {
                        if (Now - lastLook > 0.4f)
                        {
                            lastLook = Now;
                            Snapshot();
                            ws = FindWorkstation(srcId, n.Process, out auto, requireFree: true, near: MyPos, explore: true, requireAutomatic: requireAutomatic);
                            if (ws != null) break;
                        }
                        if (Now - waitStart > 180f) break;
                        Status = "Waiting for the " + wsAny.Name;
                        yield return 0;
                    }
                    if (ws == null) { Log("no free " + wsAny.Name + " after waiting"); R = false; yield break; }
                    var raw = MyHeld();
                    var decision = ChooseMeatProcess(n, stockPrep, ref ws, ref auto);
                    if (decision != null && decision.Action == MeatDecision.Chop && MeatDecision.Steak(n.Item))
                    {
                        foreach (var _ in ProcessStockMeat(ws, raw, decision)) yield return 0;
                        R = false;
                        yield break;
                    }
                    bool correctMachineInput = raw != Entity.Null && ItemId(raw) == srcId;
                    var wsE = ws.E;
                    Reserved.Add(wsE);
                    foreach (var _ in PutOn(wsE)) yield return 0;
                    if (!R)
                    {
                        // something else is sitting on it: try another free workstation once
                        Reserved.Remove(wsE);
                        Snapshot();
                        var ws2 = FindWorkstation(srcId, n.Process, out bool auto2, requireFree: true, near: centre, explore: true, requireAutomatic: requireAutomatic);
                        if (ws2 == null || ws2.E == wsE) yield break;
                        ws = ws2; wsE = ws2.E; auto = auto2; Reserved.Add(wsE);
                        Log("first workstation was blocked, trying " + ws2.Name);
                        foreach (var _ in PutOn(wsE)) yield return 0;
                        if (!R) { Reserved.Remove(wsE); yield break; }
                    }
                    // A swapped item is not evidence for training.
                    if (decision != null && HeldBy(wsE) != raw) decision = null;
                    float machineStarted = Now;
                    bool machineOwned = correctMachineInput && (HeldBy(wsE) == raw || !EntityManager.Exists(raw));
                    bool machineActed = auto && !ws.NeedsActivation;
                    if (auto)
                    {
                        if (ws.NeedsActivation)
                            for (int tries = 0; tries < 3 && EntityManager.HasComponent<CIsInactive>(wsE); tries++)
                                foreach (var _ in Work(wsE, () => !EntityManager.HasComponent<CIsInactive>(wsE), 0.6f, () => machineActed = true)) yield return 0;
                        bool freshCooking = !ws.NeedsActivation && HobSpeed(ws) > 0 && FreshAssembly(freshAssemblyProcess) != null;
                        if (freshCooking)
                            foreach (var _ in FetchFreshPlate(freshAssemblyProcess, ws)) yield return 0;
                        if (srcId == MushroomPolicy.RawBroth && n.Item == MushroomPolicy.CookedBroth
                            && !ws.NeedsActivation && HobSpeed(ws) > 0 && MyHeld() == Entity.Null)
                        {
                            foreach (var _ in WaitBrothWithBroccoli(ws, n.Item)) yield return 0;
                            if (MyHeld() != Entity.Null) { Reserved.Remove(wsE); R = false; yield break; }
                        }
                        else
                            foreach (var _ in WaitFor(() => HeldIdOf(wsE) == n.Item
                                || (freshCooking && HobRemaining(ws, n.Item) < 0), 120f)) yield return 0;
                        // an oven only lets you take food out while it is switched OFF: stop it first
                        if (ws.NeedsActivation)
                        {
                            for (int tries = 0; tries < 5 && !EntityManager.HasComponent<CIsInactive>(wsE); tries++)
                            {
                                foreach (var _ in Work(wsE, () => EntityManager.HasComponent<CIsInactive>(wsE), 1.0f)) yield return 0;
                                foreach (var _ in Pause(0.15f)) yield return 0;
                            }
                            Log("oven stopped: " + EntityManager.HasComponent<CIsInactive>(wsE));
                        }
                    }
                    else
                        foreach (var _ in Work(wsE, () => HeldIdOf(wsE) != srcId, 60f, () => machineActed = true)) yield return 0;
                    int now = HeldIdOf(wsE);
                    if (machineOwned && machineActed && now != 0 && (HeldBy(wsE) == raw || !EntityManager.Exists(raw)))
                        ObserveMachine(srcId, n.Process, ws.Id, now == n.Item, Now - machineStarted);
                    if (decision != null && now == n.Item && (HeldBy(wsE) == raw || !EntityManager.Exists(raw)))
                        FinishMeatDecision(decision, now);
                    if (now != n.Item) { Log($"process produced {Dump.Name(now)} instead of {Dump.Name(n.Item)}"); Reserved.Remove(wsE); R = false; yield break; }
                    foreach (var _ in MergeFreshPlate(freshAssemblyProcess, ws)) yield return 0;
                    var freshJob = FreshAssembly(freshAssemblyProcess);
                    if (freshJob != null && AssemblyExact(freshJob, MyHeld()))
                    { Reserved.Remove(wsE); R = true; yield break; }
                    foreach (var _ in TakeFrom(wsE, n.Item)) yield return 0;
                    Reserved.Remove(wsE);
                    yield break;
                }

                case NK.Compose:
                {
                    if (n.Item == MushroomPolicy.RawBroth)
                    {
                        foreach (var step in MakeMushroomBroth(n, depth)) yield return step;
                        yield break;
                    }
                    if (n.Item == BroccoliPolicy.RawPot)
                    {
                        foreach (var step in MakeBroccoliPot(n, depth)) yield return step;
                        yield break;
                    }
                    if (n.Item == TacoPrep.Tray)
                    {
                        foreach (var step in MakeTacoTray(n, depth)) yield return step;
                        yield break;
                    }
                    foreach (var step in TryDirectAssembly(n, depth)) yield return step;
                    if (AssemblyHandled(n)) yield break;
                    // 1) make sure the bulk items we will slice from exist (they take longest, so start them first)
                    for (int i = 1; i < n.Parts.Count; i++)
                        if (n.Parts[i].Kind == NK.Split)
                        {
                            foreach (var _ in EnsureParent(n.Parts[i], depth)) yield return 0;
                            if (!R) yield break;
                        }
                    // 2) base in hand
                    foreach (var _ in ExecHand(n.Parts[0], depth + 1)) yield return 0;
                    if (!R) yield break;
                    bool handHasBase = true;
                    Entity d = Entity.Null;
                    for (int i = 1; i < n.Parts.Count; i++)
                    {
                        var comp = n.Parts[i];
                        if (comp.Kind == NK.Split || DirectIngredient(comp))
                        {
                            if (!handHasBase)
                            {
                                foreach (var _ in TakeFrom(d, 0)) yield return 0;
                                if (!R) { Reserved.Remove(d); yield break; }
                                handHasBase = true;
                            }
                            var merge = comp.Kind == NK.Split ? MergeSliceHeld(comp) : AddDirectIngredient(comp);
                            foreach (var step in merge) yield return step;
                            if (!R) { if (d != Entity.Null) Reserved.Remove(d); yield break; }
                        }
                        else
                        {
                            if (handHasBase)
                            {
                                Snapshot();
                                if (d == Entity.Null)
                                {
                                    var pts = NodePositions(n); pts.Add(MyPos);
                                    d = ChoosePlating(n, i, out bool platingSupported);
                                    if (d == Entity.Null && !platingSupported) d = BestStash(pts);
                                    // The last ingredient can be merged in place: e.g.
                                    // plate in hand + cooked steak on a full pass.
                                    if (d == Entity.Null && !platingSupported && i == n.Parts.Count - 1 && comp.Kind == NK.Pickup
                                        && HasInteractionPosition(comp.Holder) && HeldIdOf(comp.Holder) == comp.Item)
                                    {
                                        foreach (var step in PutOn(comp.Holder)) yield return step;
                                        if (!R || HeldIdOf(comp.Holder) != n.Item) { R = false; yield break; }
                                        foreach (var step in TakeFrom(comp.Holder, n.Item)) yield return step;
                                        yield break;
                                    }
                                    if (d == Entity.Null) { Log("no free stash counter"); R = false; yield break; }
                                    Reserved.Add(d);
                                }
                                if (DirectPlating(n, d))
                                {
                                    foreach (var step in CookGo(d)) yield return step;
                                    if (!R || !DirectPlating(n, d) || HeldIdOf(d) != comp.Item)
                                    { R = false; yield break; }
                                    foreach (var step in Grab(d)) yield return step;
                                    if (!R || MyHeld() != Entity.Null || HeldIdOf(d) != n.Item) { R = false; yield break; }
                                    if (!PlatingInPlace(n, d))
                                        foreach (var step in TakeFrom(d, n.Item)) yield return step;
                                    yield break;
                                }
                                foreach (var _ in PutOn(d)) yield return 0;
                                // Somebody else filled the counter on the way: use another one instead of dropping the job.
                                if (!R && MyHeld() != Entity.Null && HeldBy(d) != Entity.Null && !DirectPlating(n, d))
                                {
                                    Reserved.Remove(d); Snapshot();
                                    var other = BestStash(new[] { MyPos }, d);
                                    if (other == Entity.Null) yield break;
                                    Log("counter taken on the way, using another");
                                    d = other; Reserved.Add(d);
                                    foreach (var _ in PutOn(d)) yield return 0;
                                }
                                if (!R) { Reserved.Remove(d); yield break; }
                                handHasBase = false;
                            }
                            foreach (var _ in ExecHand(comp, depth + 1)) yield return 0;
                            if (!R) { if (d != Entity.Null) Reserved.Remove(d); yield break; }
                            int added = ItemId(MyHeld());
                            foreach (var _ in PutOn(d)) yield return 0;
                            if (!R) foreach (var _ in ReturnEmptied(added)) yield return 0;
                            if (!R) { Reserved.Remove(d); yield break; }
                        }
                    }
                    if (!handHasBase && !PlatingInPlace(n, d)) { foreach (var _ in TakeFrom(d, 0)) yield return 0; }
                    else R = true;
                    if (d != Entity.Null) Reserved.Remove(d);
                    yield break;
                }

                case NK.Depleted:
                {
                    // e.g. corn on the cob: put the raw cob on a counter, hold act until the husk comes off, take the husk
                    // away (bin) and what is left on the counter is the husked cob.
                    foreach (var _ in ExecHand(n.Child, depth + 1)) yield return 0;
                    if (!R) yield break;
                    Snapshot();
                    var dpts = NodePositions(n); dpts.Add(MyPos);
                    var dspot = BestStash(dpts);
                    if (dspot == Entity.Null) { Log("no free counter for " + Dump.Name(n.Child.Item)); R = false; yield break; }
                    Reserved.Add(dspot);
                    foreach (var _ in PutOn(dspot)) yield return 0;
                    if (!R) { Log("husking: could not put " + Dump.Name(n.Child.Item) + " on the counter"); Reserved.Remove(dspot); yield break; }
                    Log("husking: " + Dump.DescribeItem(EntityManager, HeldBy(dspot)) + " is on the counter, holding act");
                    foreach (var _ in Work(dspot, () => SplitReady(HeldBy(dspot)), 25f)) yield return 0;
                    Log("husking: split ready=" + SplitReady(HeldBy(dspot)) + ", counter has " + Dump.DescribeItem(EntityManager, HeldBy(dspot)));

                    // take the portion (the husk) into the hand; try twice, the game needs a moment after the split completes
                    for (int tryTake = 0; tryTake < 2 && MyHeld() == Entity.Null; tryTake++)
                    {
                        if (tryTake > 0) foreach (var _ in Pause(0.5f)) yield return 0;
                        foreach (var _ in Grab(dspot)) yield return 0;
                    }
                    var portion = MyHeld();
                    int portionId = ItemId(portion);
                    Log("husking: took " + (portion != Entity.Null ? Dump.DescribeItem(EntityManager, portion) : "nothing") + "; counter now has " + Dump.DescribeItem(EntityManager, HeldBy(dspot)));

                    if (portion != Entity.Null && portionId == n.Item)
                    {
                        // we ended up holding the husked cob itself: that is what we wanted
                        Reserved.Remove(dspot);
                        R = true;
                        yield break;
                    }
                    if (portion != Entity.Null)
                    {
                        // the husk (or whatever came off): throw it away
                        foreach (var _ in DropJunk()) yield return 0;
                        Log("husking: after throwing away, hand=" + (MyHeld() != Entity.Null ? Dump.DescribeItem(EntityManager, MyHeld()) : "empty"));
                        if (MyHeld() != Entity.Null) { Status = "Cannot get rid of " + Dump.Name(ItemId(MyHeld())); Reserved.Remove(dspot); R = false; yield break; }
                    }
                    int leftOver = HeldIdOf(dspot);
                    if (leftOver != n.Item) { Log("husking: expected " + Dump.Name(n.Item) + " on the counter but found " + (leftOver != 0 ? Dump.Name(leftOver) : "nothing")); Reserved.Remove(dspot); R = false; yield break; }
                    foreach (var _ in TakeFrom(dspot, n.Item)) yield return 0;
                    Reserved.Remove(dspot);
                    yield break;
                }

                default:
                    Log("unsupported node " + n.Kind);
                    R = false;
                    yield break;
            }
        }

        // Pouring a bowl or pot leaves the empty vessel in hand: the ingredient did go in.
        IEnumerable<int> ReturnEmptied(int added)
        {
            R = false;
            int left = ItemId(MyHeld());
            if (left == 0 || left == added || !Data.TryGet<Item>(added, out var item) || item.DisposesTo == null || item.DisposesTo.ID != left) yield break;
            foreach (var step in DropHeld(preferProvider: true)) yield return step;
            R = MyHeld() == Entity.Null;
        }

        bool IsAutoProcess(int src, int requiredProcess)
        {
            FindWorkstation(src, requiredProcess, out bool auto);
            return auto;
        }

        bool SplitReady(Entity item)
        {
            if (item == Entity.Null || !EntityManager.Exists(item) || !EntityManager.HasComponent<CItemUndergoingProcess>(item)) return false;
            var p = EntityManager.GetComponentData<CItemUndergoingProcess>(item);
            return p.IsBeingSplit && p.Progress >= 1f;
        }

        /// <summary>Make sure the bulk item a slice comes from is lying on some holder (builds + stashes it if not).</summary>
        IEnumerable<int> EnsureParent(Node split, int depth)
        {
            R = true;
            Snapshot();
            int parentId = split.Child.Item;
            if (FindHolderOf(parentId, split.Child) != Entity.Null) yield break;
            foreach (var _ in ExecHand(split.Child, depth + 1)) yield return 0;
            if (!R) yield break;
            Snapshot();
            var spot = BestStash(NodePositions(split.Child).Concat(new[] { MyPos }));
            if (spot == Entity.Null) { Log("no stash for " + Dump.Name(parentId)); R = false; yield break; }
            foreach (var _ in PutOn(spot)) yield return 0;
        }

        // made tells apart two trays with the same id but different toppings or flavours.
        Entity FindHolderOf(int itemId, Node made = null)
        {
            Entity best = Entity.Null; float bd = 1e9f;
            foreach (var a in Appls)
                if (a.HeldId == itemId && !a.IsTable && !a.IsBin && Reachable(a) && !AheadCooking(a) && ContentsFit(a.Held, made))
                {
                    float d = CookPickupCost(a);
                    if (d < bd) { bd = d; best = a.E; }
                }
            return best;
        }

        /// <summary>We hold a base (plate, dough ...): take a slice/portion from the bulk item directly into it.</summary>
        IEnumerable<int> MergeSliceHeld(Node split)
        {
            R = false;
            Snapshot();
            var holder = FindHolderOf(split.Child.Item, split.Child);
            if (holder == Entity.Null) { Log("slice parent vanished: " + Dump.Name(split.Child.Item)); yield break; }
            foreach (var step in TakePortion(holder, split.Child.Item, split.Item)) yield return step;
        }

        // ====================================================== jobs

        IEnumerable<int> DoOrder(Order order)
        {
            Snapshot();
            Reserved.Clear();
            R = false;
            if (cur != null && cur.Role == BotRole.Server && order.ItemId != TacoPrep.Individual)
            {
                foreach (var step in ServeOpenMeal(order)) yield return step;
                if (R || MyHeld() != Entity.Null) yield break;
            }
            var root = PlanOrder(order);
            if (root == null)
            {
                if (loggedPlans.Add(-order.ItemId)) { Log("no recipe plan possible for " + Dump.Name(order.ItemId)); Explain(order.ItemId, 0, new HashSet<int>()); }
                failUntil[order.Key] = Now + 8f;
                yield break;
            }
            if (cur != null && cur.Role == BotRole.Server && NeedsCooking(root))
            {
                Status = "Waiting for the cook: " + Dump.Name(order.ItemId);
                failUntil[order.Key] = Now + 3f;
                yield break;
            }
            { var pk = new HashSet<Entity>(); CollectPickups(root, pk); foreach (var e in pk) Reserved.Add(e); }
            Log(cur?.Name + " ORDER " + Dump.Name(order.ItemId) + " extra=" + Dump.Name(order.ExtraId) + " comps=[" + string.Join(",", (order.Comps ?? new List<int>()).Select(Dump.Name)) + "] plan:\n" + root.Describe());
            foreach (var _ in ExecHand(root, 0)) yield return 0;
            Reserved.Clear();
            if (!R) { Log("order build failed: " + Dump.Name(order.ItemId)); failUntil[order.Key] = Now + 10f; yield break; }
            if (order.ItemId != TacoPrep.Individual)
            {
                foreach (var step in DeliverHeldMeal(order)) yield return step;
                if (!R) failUntil[order.Key] = Now + 2f;
                yield break;
            }
            Log("built " + Dump.DescribeItem(EntityManager, MyHeld()) + ", serving to " + order.TablePos.ToString("F1"));
            Snapshot();
            var table = ChooseTable(order.TablePos);
            if (table == Entity.Null) { Log("no table found"); yield break; }
            var serving = MyHeld();
            foreach (var _ in PutOn(table)) yield return 0;
            if (R && serving != Entity.Null && MyHeld() == Entity.Null) RecordServiceWork("served", serving, table);
            Log("served -> " + R);
            if (!R) failUntil[order.Key] = Now + 6f;
        }

        Entity ChooseTable(Vector3 pos)
        {
            var occ = TileManager.GetOccupant(pos);
            if (occ != Entity.Null && EntityManager.HasComponent<CItemHolder>(occ)) return occ;
            Appl best = null; float bd = 1e9f;
            foreach (var a in Appls)
            {
                if (!a.IsTable || !a.HasHolder) continue;
                float d = (a.Pos - pos).sqrMagnitude;
                if (d < bd) { bd = d; best = a; }
            }
            return best != null ? best.E : Entity.Null;
        }

        /// <summary>Ingredients currently unlocked for a menu item (toppings/sauces the customers may ask for).</summary>
        HashSet<int> AvailableIngredientsFor(int menuItem)
        {
            var res = new HashSet<int>();
            using (var q = EntityManager.CreateEntityQuery(typeof(CAvailableIngredient)))
            using (var cs = q.ToComponentDataArray<CAvailableIngredient>(Unity.Collections.Allocator.TempJob))
                foreach (var c in cs) if (c.MenuItem == menuItem) res.Add(c.Ingredient);
            return res;
        }

        bool AvailMatches(HashSet<int> av, int member)
        {
            if (av.Contains(member)) return true;
            if (madeBy.TryGetValue(member, out var ds)) foreach (var d in ds) if (!d.Bad && !d.Wrap && av.Contains(d.Src.ID)) return true;
            return false;
        }

        public struct PrepT { public int item; public int want; public string why; public List<int> extras; }

        /// <summary>Optional (topping-like) ingredient members that can be added to a recipe, and are makeable in this kitchen.</summary>
        List<Item> OptionalMembers(Node canon)
        {
            var res = new List<Item>();
            var seen = new HashSet<int>();
            void Walk(Node k)
            {
                if (k.Kind == NK.Compose && Data.TryGet<ItemGroup>(k.Item, out var g))
                    foreach (var set in g.DerivedSets ?? new List<ItemGroup.ItemSet>())
                    {
                        if (set.OrderingOnly || set.IsMandatory || set.Min > 0) continue;
                        foreach (var m in set.Items) if (C(m.ID) < INF && seen.Add(m.ID)) res.Add(m);
                    }
                if (k.Child != null) Walk(k.Child);
                foreach (var p in k.Parts) Walk(p);
            }
            if (canon != null) Walk(canon);
            return res;
        }

        bool AvailMatches2(HashSet<int> av, int member)
        {
            if (av.Contains(member)) return true;
            foreach (int f in ToppingForms(member)) if (av.Contains(f)) return true;
            if (madeBy.TryGetValue(member, out var ds)) foreach (var d in ds) if (!d.Bad && !d.Wrap && av.Contains(d.Src.ID)) return true;
            return false;
        }

        /// <summary>
        /// What should be kept ready for a dish: (item, how many, why, toppings). Alternatives (steak doneness) get one of each,
        /// and dishes cut from a bulk item (pizza) get one bulk item per topping variant that is unlocked.
        /// all=true lists every makeable variant (used by the "add to list" panel), false only unlocked ones.
        /// </summary>
        List<PrepT> PrepTargets(int menuItem, bool all = false)
        {
            var res = new List<PrepT>();
            var root = Plan(menuItem, new HashSet<int>(), 0, noLoose: true);
            if (root != null && root.Kind == NK.Process && menuItem == -1293050650)
            {
                res.Add(new PrepT { item = menuItem, want = 1, why = "coffee", extras = new List<int>() });
                return res;
            }
            if (root != null && root.Kind == NK.Split && menuItem == TacoPrep.Individual && root.Child.Item == TacoPrep.Tray)
            {
                res.Add(new PrepT { item = TacoPrep.Tray, want = 1, why = "taco tray", extras = new List<int>() });
                var tacoAvail = AvailableIngredientsFor(menuItem);
                if ((all || AvailMatches2(tacoAvail, TacoPrep.Cheese) || Appls.Any(a => a.HeldId == TacoPrep.Cheese && Reachable(a))) && Plan(TacoPrep.Cheese, new HashSet<int>(), 0) != null)
                    res.Add(new PrepT { item = TacoPrep.Tray, want = 1, why = "cheese taco tray", extras = new List<int> { TacoPrep.Cheese } });
                return res;
            }
            // A dish that is itself a portion (soup, cake) is prepared as its whole pot or tray.
            bool whole = root != null && root.Kind == NK.Split && root.Item != root.Child.Item && root.Child.Kind != NK.Fetch;
            ItemGroup g = null;
            if (root == null || (!whole && (root.Kind != NK.Compose || !Data.TryGet<ItemGroup>(menuItem, out g)))) return res;

            var containers = new HashSet<int>();
            foreach (var set in g?.DerivedSets ?? new List<ItemGroup.ItemSet>())
                if (!set.OrderingOnly && set.IsMandatory && set.Items.Count == 1) containers.Add(set.Items[0].ID);

            var avail = AvailableIngredientsFor(menuItem);

            // dishes cut from a bigger item (pizza): keep the cooked bulk item stocked, plain and with each unlocked topping
            // A plate can take portions from more than one pot (pasta and its sauce).
            var splits = whole ? new List<Node> { root } : root.Parts.Where(p => p.Kind == NK.Split).ToList();
            foreach (var split in splits)
            {
                int bulk = split.Child.Item;
                if (res.Any(r => r.item == bulk)) continue;
                res.Add(new PrepT { item = bulk, want = whole ? 1 : 2, why = "bulk item to slice", extras = new List<int>() });
                var bulkCanon = Plan(bulk, new HashSet<int>(), 0, noLoose: true);
                foreach (var m in OptionalMembers(bulkCanon))
                    if (all || AvailMatches2(avail, m.ID))
                        res.Add(new PrepT { item = bulk, want = 1, why = "with " + m.name, extras = new List<int> { m.ID } });
            }
            if (splits.Count > 0) return res;

            foreach (var set in g.DerivedSets ?? new List<ItemGroup.ItemSet>())
            {
                if (set.OrderingOnly) continue;
                bool required = set.IsMandatory || set.Min > 0;
                int need = Mathf.Max(set.Min, set.IsMandatory ? 1 : 0);
                var feasible = set.Items.Where(m => !containers.Contains(m.ID) && C(m.ID) < INF).ToList();
                if (feasible.Count == 0) continue;
                foreach (var m in feasible)
                {
                    if (!required && !all && !AvailMatches2(avail, m.ID)) continue;     // topping nobody can order yet
                    var node = Plan(m.ID, new HashSet<int>(), 0, noLoose: true);
                    if (node == null || node.Kind == NK.Fetch || node.Kind == NK.Pickup || node.Kind == NK.Split) continue;
                    if (Closure(node).Overlaps(containers)) continue;                  // never involve the plate
                    bool alternative = required && feasible.Count > need;              // e.g. rare / medium / well-done
                    res.Add(new PrepT { item = m.ID, want = alternative ? 1 : 2, why = alternative ? "alternative" : (required ? "required" : "topping"), extras = new List<int>() });
                }
            }
            return res;
        }

        float lastPrepLog;

        // Recover a carried item without discarding unknown food, dishes or equipment.
        IEnumerable<int> DropHeld(bool preferProvider = false)
        {
            var held = MyHeld();
            if (held == Entity.Null) { R = true; yield break; }
            Snapshot();
            int id = ItemId(held);
            BuildIndexes();
            if (dirtyIds.Contains(id) && (cur == null || cur.Role == BotRole.Dishwasher || cur.Role == BotRole.All))
            {
                foreach (var step in DoWash(Entity.Null, true)) yield return step;
                yield break;
            }
            if (CleanIds().Contains(id))
            {
                foreach (var step in ReturnCleanPlate()) yield return step;
                yield break;
            }
            if (WastePolicy.Bag(id) || WastePolicy.Scrap(id))
            {
                foreach (var step in DropJunk()) yield return step;
                yield break;
            }
            if (preferProvider)
                foreach (var a in Appls)
                    if (a.IsProvider && a.Prov.ProvidedItem == id && a.Prov.Available < a.Prov.Maximum && Reachable(a))
                    {
                        foreach (var _ in PutOn(a.E)) yield return 0;
                        if (R) yield break;
                        break;
                    }
            // A cancelled cooking job can still be holding its second raw cut.
            // Don't turn the waiter's output slots into ingredient storage.
            var stash = id == MeatDecision.Raw && cur != null && cur.Role == BotRole.Cook
                ? Appls.Where(a => IsStash(a) && !IsReturnCounter(a) && !ServerBuffet(a)
                    && !IsServiceCounter(a) && !cfg.AllOutputCells.Contains(Nav.Cell(a.Pos))
                    && HobFree(a) && HobSpeed(a) == 0)
                    .Select(a => new { a.E, Steps = CookWalkSteps(a) }).Where(s => s.Steps >= 0)
                    .OrderBy(s => s.Steps).Select(s => s.E).FirstOrDefault()
                : FreeStash(MyPos);
            var tried = new List<Entity>();
            if (stash != Entity.Null && PutDownSteps(AppOf(stash)) >= 0)
            {
                foreach (var _ in PutOn(stash)) yield return 0;
                if (R || MyHeld() == Entity.Null) { R = true; yield break; }
                tried.Add(stash);
            }
            if (id != MeatDecision.Raw || cur == null || cur.Role != BotRole.Cook)
                foreach (var step in PutDownSomewhere(tried)) yield return step;
            else R = false;
        }
        int PutDownSteps(Appl a) => a == null ? -1 : !UsesServiceNavigation ? CookWalkSteps(a) : GoPath(ServiceCells(a.E, a.Pos))?.Count ?? -1;
        IEnumerable<int> PutDownSomewhere(List<Entity> tried)
        {
            // The nearest counter can be behind a wall. Only counters this bot can walk to count, and a failed one is not tried again.
            for (int pass = 0; pass < 2 && MyHeld() != Entity.Null; pass++)
            {
                // Every counter on the guests' side is taken: a waiter may carry it into the kitchen, once, and then leaves again.
                bool trip = pass == 1 && IsServer && !serverWashTrips.Contains(cur.Index); int who = cur.Index;
                if (pass == 1 && !trip) break;
                if (trip) { serverWashTrips.Add(who); Log(cur.Name + " finds no free counter outside, puts it down in the kitchen"); }
                try
                {
                    for (int n = 0; n < 4 && MyHeld() != Entity.Null; n++)
                    {
                        Snapshot();
                        var free = Appls.Where(a => IsStash(a) && a.Held == Entity.Null && !Reserved.Contains(a.E) && !ServerBuffet(a) && !IsReturnCounter(a)
                            && !cfg.AllOutputCells.Contains(Nav.Cell(a.Pos)) && Reachable(a)).Select(a => a.E).ToList();
                        var spot = PutDown.Next(free, e => PutDownSteps(AppOf(e)), tried);
                        if (spot == Entity.Null) break;
                        tried.Add(spot);
                        foreach (var step in PutOn(spot)) yield return step;
                    }
                    float until = Now + 8f;
                    while (trip && !nav.IsDining(MyPos) && Now < until) { foreach (var step in ClearServerKitchen()) yield return step; yield return 0; }
                }
                finally { if (trip) serverWashTrips.Remove(who); }
            }
            R = MyHeld() == Entity.Null;
        }

        // ---------- the wrong thing in the hand ----------
        readonly Dictionary<int, Dictionary<Entity, Entity>> neighbours = new Dictionary<int, Dictionary<Entity, Entity>>();   // item -> where it stood before we reached out
        void NoteNeighbours()
        {
            if (cur == null) return;
            var near = new Dictionary<Entity, Entity>(); var me = MyPos;
            foreach (var a in Appls)
                if (a.HasHolder && !a.IsProvider && FlatDistance(a.Pos, me) < 6.3f) { var item = HeldBy(a.E); if (item != Entity.Null) near[item] = a.E; }
            neighbours[cur.Index] = near;
        }
        /// <summary>Took something from the counter beside it: straight back where it was, without a step. Otherwise nothing happens.</summary>
        IEnumerable<int> PutBackMistake(Entity reached, Entity wanted)
        {
            var held = MyHeld();
            if (cur == null || held == Entity.Null || !neighbours.TryGetValue(cur.Index, out var near) || !near.TryGetValue(held, out var from)
                || !PutDown.Mistaken(held, wanted, from, reached, Entity.Null)) yield break;
            Log("MISTAKE took " + Dump.DescribeItem(EntityManager, held) + " from the neighbour " + from.Index + " instead of " + reached.Index);
            float until = Now + 1.2f; body.Grab = false; yield return 0;
            while (Now < until && MyHeld() == held && HasInteractionPosition(from) && HeldBy(from) == Entity.Null && !OnFire(from))
            {
                bool aimed = AttemptTarget() == from;
                body.MoveWorld = aimed ? Vector2.zero : TowardsDir(from);
                body.Grab = aimed; yield return 0;
            }
            body.Grab = false; body.MoveWorld = Vector2.zero; yield return 0;
            Log("MISTAKE put back=" + (MyHeld() == Entity.Null && HeldBy(from) == held));
        }

        // ====================================================== main loop
        IEnumerable<int> BrainFor(BotRole role)
        {
            bool doCook = role == BotRole.Cook || role == BotRole.All;
            bool doServe = role == BotRole.Server || role == BotRole.All;
            bool cleanOnly = IsFloorCleaner;
            bool doWashJob = (role == BotRole.Dishwasher && !cleanOnly) || role == BotRole.All;
            Log(cur.Name + " started; pos=" + MyPos.ToString("F2") + " tiles=" + nav.TileCount);
            BuildIndexes();
            float lastIdleLog = 0, lastPrepCheck = 0, lastBinCheck = 0, lastMealCheck = -1f, nextReturnCheck = 0;
            float nextTrayCheck = 0;
            float nextWashCheck = 0;
            bool washedLast = false, justCleared = false;
            bool opening = positionedToday.Add(cur.Index);

            while (true)
            {
                // Even an action rejected synchronously must yield to the game clock.
                yield return 0;
                Snapshot();
                Reserved.Clear();
                bool missedService = role == BotRole.Server && dutyTurns.ContainsKey(cur.Index)
                    && !FinishDuty(false);
                if (role == BotRole.Server && ServerHoldingDish())
                {
                    foreach (var step in ServerWashTrip()) yield return step;
                    if (MyHeld() != Entity.Null) foreach (var step in Pause(.4f)) yield return step;
                    washedLast = true;
                    continue;
                }
                if (role == BotRole.Server) MaintainServerReturnCounter();
                if (role == BotRole.Cook && !nav.IsKitchen(MyPos))
                {
                    foreach (var _ in ReturnCookToKitchen()) yield return 0;
                    if (!nav.IsKitchen(MyPos) && nav.RoomCells().Any(c => nav.IsKitchen(Nav.Center(c))))
                    { yield return 0; continue; }
                }
                if (UsesServiceNavigation && !nav.IsDining(MyPos))
                {
                    foreach (var _ in ClearServerKitchen()) yield return 0;
                    if (!nav.IsDining(MyPos)) { yield return 0; continue; }
                }

                // Leave the shared spawn before customers can trap a worker in the corner.
                if (opening)
                {
                    opening = false;
                    float openingUntil = Now + 6f;
                    // A cook with a pot to put on walks straight to work; the first guest is already on the way.
                    if (role == BotRole.Cook && CanStartStock()) openingUntil = 0;
                    while (Now < openingUntil && MyHeld() == Entity.Null && !hobBatches.ContainsKey(cur.Index)
                        && !OpenMeals().Any() && !(IsServer && ServerOpenGroups().Count > 0)
                        && !Appls.Any(a => a.IsTable && LiveDishSource(a.E)))
                    {
                        foreach (var step in IdleServiceStep(true)) yield return step;
                        // Giving way at the shared spawn is not arrival. Retry within the
                        // existing opening budget, stopping as soon as a real job appears.
                        if (idleSpots.TryGetValue(cur.Index, out var spot))
                        {
                            if (Nav.Cell(MyPos) == spot)
                            {
                                Log("opening position " + cur.Name + " " + spot);
                                break;
                            }
                        }
                        else foreach (var step in Pause(.12f)) yield return step;
                        yield return 0;
                    }
                    Snapshot();
                }

                // This role owns only dining-floor work, including cleanup after a role switch.
                if (cleanOnly)
                {
                    foreach (var _ in ClearServerKitchen()) yield return 0;
                    if (nav.IsDining(MyPos))
                        foreach (var _ in CleanFloorOnly()) yield return 0;
                    if (!R) foreach (var _ in IdleServiceStep()) yield return 0;
                    foreach (var _ in Pause(0.15f)) yield return 0;
                    continue;
                }

                if (role == BotRole.Cook)
                {
                    foreach (var step in ResumeParallelHobs()) yield return step;
                    if (R) continue;
                }
                if (IsLearningDishwasher && !reliefTrips.Contains(cur.Index)
                    && (MyHeld() == Entity.Null || dirtyIds.Contains(ItemId(MyHeld()))))
                    heldMealGroups.Remove(cur.Index);
                if (MyHeld() != Entity.Null)
                {
                    // Deposit ranking may reject every route before Go can yield.
                    // Clear the cook's approach even while carrying a dirty plate.
                    if (dirtyIds.Contains(ItemId(MyHeld())) && WasherNearCook()
                        && !Appls.Any(a => a.Id == -823922901 && CanWashAt(a, ItemId(MyHeld()))
                            && ServiceSideClear(a.Pos)))
                    {
                        foreach (var step in YieldServerTraffic()) yield return step;
                        continue;
                    }
                    if ((role == BotRole.Server || (IsLearningDishwasher && heldMealGroups.ContainsKey(cur.Index))) && !ServerTray(MyHeld()))
                    {
                        foreach (var step in ContinueHeldTableMeal()) yield return step;
                        if (R) { foreach (var step in Pause(.25f)) yield return step; continue; }
                    }
                    if (role == BotRole.Server && ServerTray(MyHeld()))
                    {
                        foreach (var _ in ParkServerTray()) yield return 0;
                        if (IsEmptyTacoTray(MyHeld()))
                            foreach (var _ in ApproachTrayReturn()) yield return 0;
                    }
                    else
                    {
                        Log(cur.Name + " holding " + Dump.DescribeItem(EntityManager, MyHeld()) + " -> dropping");
                        if (doCook && IsEmptyTacoTray(MyHeld()))
                            foreach (var _ in ReturnHeldTacoTray()) yield return 0;
                        if (role == BotRole.Cook && MyHeld() != Entity.Null && serverNeedsCounter != Entity.Null)
                            foreach (var _ in MakeRoomForServer()) yield return 0;
                        if (role == BotRole.Cook && MyHeld() != Entity.Null && cur.Spec.Make.Count == 0 && cfg.Make.Count == 0
                            && !ServerTray(MyHeld()))
                            foreach (var step in PrepareOpenMeal()) yield return step;
                        if (MyHeld() != Entity.Null)
                            foreach (var _ in DropHeld()) yield return 0;
                    }
                    if (MyHeld() != Entity.Null)
                    {
                        if (IsLearningDishwasher && dirtyIds.Contains(ItemId(MyHeld())))
                        {
                            foreach (var step in RecoverWasherPlate()) yield return step;
                            if (MyHeld() != Entity.Null) foreach (var step in YieldServerTraffic()) yield return step;
                        }
                        else
                            foreach (var _ in Pause(ServerTray(MyHeld()) ? 0.25f : 2f)) yield return 0;
                    }
                    continue;
                }

                // safety net: never wander around with a tray equipped unless a tray round is running
                if (HoldsTray())
                {
                    foreach (var _ in ReleaseTray()) yield return 0;
                    if (HoldsTray()) foreach (var _ in Pause(2f)) yield return 0;
                    continue;
                }

                // a mop in the tool slot means no carrying: put it down when there is plate work (or this bot does not mop)
                if (HoldsStrayTool())
                {
                    foreach (var _ in ReleaseMop()) yield return 0;
                    if (HoldsStrayTool()) foreach (var _ in Pause(2f)) yield return 0;
                    continue;
                }

                if ((role == BotRole.Cook || doWashJob) && MyHeld() == Entity.Null)
                {
                    foreach (var step in BurntCycle()) yield return step;
                    if (R || MyHeld() != Entity.Null) { yield return 0; continue; }
                }

                // Free a blocked wash station before fetching another plate. The all-rounder
                // can resume serving if a wash job is not possible right now.
                if (HasDeferredDishCollection && MyHeld() == Entity.Null && CurrentTool() == Entity.Null)
                {
                    R = false;
                    if (doWashJob)
                        foreach (var step in DishCycle()) yield return step;
                    else if (ServerOwnsWashing && ReadyContinuation() == null)
                        foreach (var step in ServerWashTrip()) yield return step;
                    else
                        deferredDishTables.Remove(cur.Index);
                    if (R || MyHeld() != Entity.Null) { yield return 0; continue; }
                }
                bool urgentWash = doWashJob && PlatesUrgent();
                if (doWashJob && cfg.EmptyBins && Now - lastBinCheck > 2f && CurrentTool() == Entity.Null
                    && Appls.Any(a => a.IsTable && WastePolicy.Remains(a.HeldId)) && !CanClearPlateRemains())
                {
                    lastBinCheck = Now;
                    foreach (var step in WasteCycle()) yield return step;
                    if (R || MyHeld() != Entity.Null) continue;
                }
                if (urgentWash)
                {
                    foreach (var step in DishCycle()) yield return step;
                    if (R || MyHeld() != Entity.Null) { yield return 0; continue; }
                }

                if (role == BotRole.Server && MyHeld() == Entity.Null)
                {
                    foreach (var step in SelfServe()) yield return step;
                    if (R || MyHeld() != Entity.Null) { yield return 0; continue; }
                }

                if (role == BotRole.Server && LiveLearningActive && !MenuItems().Contains(TacoPrep.Individual)
                    && MyHeld() == Entity.Null && CurrentTool() == Entity.Null)
                {
                    foreach (var step in PromptServerOrder(true, allowWindow: false)) yield return step;
                    if (R || MyHeld() != Entity.Null) continue;
                    foreach (var step in LiveDiningDispatch()) yield return step;
                    if (R || MyHeld() != Entity.Null) { yield return 0; continue; }
                }

                // An available follow-up plate takes precedence over cleanup and new prompts.
                if (role == BotRole.Server && MyHeld() == Entity.Null)
                {
                    var followUp = ReadyContinuation();
                    if (followUp != null && (!failUntil.TryGetValue(followUp.Order.Key, out var retryAt) || retryAt <= Now))
                    {
                        Claim(followUp.OrderKey);
                        try { foreach (var step in ServeOpenMeal(followUp.Order)) yield return step; }
                        finally { Release(followUp.OrderKey); }
                        yield return 0;
                        continue;
                    }
                }

                // Select a job once, then finish its normal interaction sequence.
                // Reconsider both jobs immediately after a failed service attempt.
                if (role == BotRole.Server && historyDay && ServerOwnsWashing
                    && (missedService || Now >= nextWashCheck))
                {
                    nextWashCheck = Now + .45f;
                    if (ServerHasWashWork() && ChooseWash(missedService, washedLast, justCleared))
                    {
                        foreach (var step in ServerWashTrip()) yield return step;
                        justCleared = dutyTurns.TryGetValue(cur.Index, out var duty) && duty.Freed;
                        washedLast = FinishDuty(R);
                        nextWashCheck = Now + (washedLast ? .15f : 1.5f);
                        yield return 0;
                        continue;
                    }
                }
                washedLast = justCleared = false;
                // Execute the actual serve alternative the network compared with
                // cleanup, without a different order prompt stealing its credit.
                if (role == BotRole.Server && dutyTurns.TryGetValue(cur.Index, out var choice)
                    && choice.Action == DutyPolicy.Serve && choice.Window != null)
                {
                    var selected = choice.Window;
                    Claim(selected.OrderKey);
                    try
                    {
                        foreach (var step in ServeOpenMeal(selected.Order)) yield return step;
                    }
                    finally { Release(selected.OrderKey); }
                    yield return 0;
                    continue;
                }

                // customer orders (servers plate and serve from what the cooks stocked)
                if (doServe)
                {
                    if (role == BotRole.Server)
                    {
                        foreach (var _ in PromptServerOrder(true)) yield return 0;
                        if (R || MyHeld() != Entity.Null) continue;
                        if (Now >= nextReturnCheck && !Appls.Any(StaleBuffetTray))
                        {
                            nextReturnCheck = Now + 0.65f;
                            foreach (var step in ServerReturnRoute()) yield return step;
                            if (R || MyHeld() != Entity.Null) continue;
                        }
                        foreach (var _ in ServeReadyTacos(ServerOrderPriority(TacoServiceOrders()))) yield return 0;
                        if (R || MyHeld() != Entity.Null) continue;
                    }
                    Order? pick = null;
                    var pending = role == BotRole.Server ? ServerOrderPriority(PendingOrders()) : PendingOrders();
                    var focus = role == BotRole.Server ? StartedMealGroup() : Entity.Null;
                    foreach (var o in pending)
                    {
                        if (role == BotRole.Server && o.ItemId == TacoPrep.Individual) continue;
                        if (focus != Entity.Null && MealGroup(o) != focus) continue;
                        if (failUntil.TryGetValue(o.Key, out float until) && Now < until) continue;
                        if (ClaimedByOther(OrderKeyOf(o))) continue;
                        pick = o; break;
                    }
                    if (pick.HasValue)
                    {
                        string key = OrderKeyOf(pick.Value);
                        Claim(key);
                        Status = "Serving " + Dump.Name(pick.Value.ItemId);
                        try { foreach (var _ in DoOrder(pick.Value)) yield return 0; }
                        finally { Release(key); }
                        foreach (var _ in Pause(0.1f)) yield return 0;
                        continue;
                    }
                }

                if (role == BotRole.Server)
                {
                    foreach (var _ in PromptServerOrder(false)) yield return 0;
                    if (R || MyHeld() != Entity.Null) continue;
                }

                if (doWashJob && !urgentWash)
                {
                    foreach (var step in DishCycle()) yield return step;
                    if (R || MyHeld() != Entity.Null) { yield return 0; continue; }
                }

                if (role == BotRole.Dishwasher && !cleanOnly)
                {
                    foreach (var step in ReliefService()) yield return step;
                    if (R || MyHeld() != Entity.Null) { yield return 0; continue; }
                    foreach (var step in HelpCook()) yield return step;
                    if (R || MyHeld() != Entity.Null) { yield return 0; continue; }
                    foreach (var step in DishwasherCycleFloor()) yield return step;
                    if (R || HoldsMop()) { yield return 0; continue; }
                }

                if (doWashJob && cfg.EmptyBins && Now - lastBinCheck > 2f && CurrentTool() == Entity.Null)
                {
                    lastBinCheck = Now;
                    foreach (var step in WasteCycle()) yield return step;
                    if (R || MyHeld() != Entity.Null) continue;
                }

                // cooks pick up the sharp knife (chopping x3) from its provider, once per day
                if (doCook && cfg.UseKnife && Now > knifeDisabledUntil && CurrentTool() == Entity.Null && MyHeld() == Entity.Null && MayTakeKnife())
                {
                    Snapshot();
                    if (FindKnifeStand() != null)
                    {
                        Status = "Picking up the sharp knife";
                        foreach (var _ in EnsureKnife()) yield return 0;
                        continue;
                    }
                }

                if (role == BotRole.Cook && cur.Spec.Make.Count == 0 && cfg.Make.Count == 0
                    && Now - lastMealCheck > 0.45f)
                {
                    lastMealCheck = Now;
                    if (!HasOpenTacoDemand(false) && !HasOpenTacoDemand(true))
                    {
                        foreach (var step in PrepareOpenMeal()) yield return step;
                        if (R || MyHeld() != Entity.Null)
                        {
                            foreach (var step in Pause(0.45f)) yield return step;
                            continue;
                        }
                    }
                }

                // prepare ahead (checked every few seconds only - planning is not free)
                if (doCook && Now - lastPrepCheck > (cur != null && cur.Role == BotRole.Cook && (aheadJobs.Any(j => j.Owner == cur.Index) || Appls.Any(a => a.Id == TacoPrep.Buffet)) ? 0.5f : 3f))
                {
                    lastPrepCheck = Now;
                    foreach (var _ in DoPrep()) yield return 0;
                    if (R) { lastPrepCheck = 0; continue; }
                }

                // Each idle worker checks its own side of the pass. A failed
                // search in the dining room must not suppress a kitchen search.
                if ((role == BotRole.Server || role == BotRole.Cook) && Now >= nextTrayCheck
                    && Now >= tacoConsolidateAfter && Now >= tacoMergeRefusedUntil)
                {
                    nextTrayCheck = Now + 1f;
                    if (MyHeld() == Entity.Null && MenuItems().Contains(TacoPrep.Individual))
                    {
                        foreach (var step in ConsolidateTacoTrays()) yield return step;
                        if (R || MyHeld() != Entity.Null) continue;
                    }
                }

                if (!doCook) Status = doServe ? "Waiting for orders" : (doWashJob && LastDirtyOutOfReach > 0 ? LastDirtyOutOfReach + " place(s) with dirty plates are out of reach" : "Waiting for dirty plates");
                if (Now - lastIdleLog > 20f) { lastIdleLog = Now; Log(cur.Name + " idle - " + Status); }
                if (UsesServiceNavigation || IsLearningDishwasher)
                    foreach (var _ in IdleServiceStep()) yield return 0;
                foreach (var _ in Pause(0.15f)) yield return 0;
            }
        }
    }
}
