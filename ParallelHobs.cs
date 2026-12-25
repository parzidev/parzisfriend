using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kitchen;
using KitchenData;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        readonly HobPolicy hobPolicy = new HobPolicy();
        readonly HobOutcomeModel hobOutcomes = new HobOutcomeModel();
        readonly List<HobBatch> hobPendingMeals = new List<HobBatch>();
        bool hobOutcomeLoaded;
        string hobOutcomeLast = "none";
        void LoadHobOutcomes()
        {
            if (hobOutcomeLoaded) return;
            hobOutcomeLoaded = true;
            hobOutcomes.Load(HobPath + ".outcomes");
        }
        void FinishHobOutcome(HobBatch b)
        {
            if (b.Features == null || !b.Started.Any(x => x)) return;
            b.OutcomeFailure |= b.Failed || b.Canceled || b.Wait.Expired || !b.Started.All(x => x);
            hobPendingMeals.Add(b);
        }
        void SampleHobOutcomes(float elapsed)
        {
            for (int n = hobPendingMeals.Count - 1; n >= 0; n--)
            {
                var b = hobPendingMeals[n];
                // A reset is not evidence about the plan's service speed.
                if (b.Day != routeDay || b.Pause != routePause) { hobPendingMeals.RemoveAt(n); continue; }
                if (!enabled || !historyDay || Time.IsPaused) continue;
                b.Seconds += elapsed;
                for (int i = 0; i < b.Items.Length; i++)
                {
                    if (b.Usable.Contains(i)) continue;
                    var item = b.Items[i];
                    if (item != Entity.Null && EntityManager.Exists(item) && MealMatches(b.Orders[i], item))
                        b.Usable.Add(i);
                    else
                    {
                        // Loose assembly may replace the steak entity on its landing surface.
                        var holder = Appls.FirstOrDefault(a => HeldBy(a.E) == item);
                        if (holder != null) b.OutcomeHolders[i] = holder.E;
                        else
                        {
                            var cook = agents.FirstOrDefault(a => HeldBy(a.Me) == item);
                            if (cook != null) b.OutcomeHolders[i] = cook.Me;
                        }
                        var assembled = HeldBy(b.OutcomeHolders[i] == Entity.Null ? b.Buffers[i].E : b.OutcomeHolders[i]);
                        if (assembled != Entity.Null && MealMatches(b.Orders[i], assembled)) b.Usable.Add(i);
                    }
                }
                bool ready = b.Usable.Count == b.Items.Length;
                bool lost = b.Orders.Where((o,i) => !b.Usable.Contains(i)).Any(o => !MealStillOpen(o));
                if (!ready && !lost && !b.OutcomeFailure && b.Seconds < 120) continue;
                bool success = ready && !b.OutcomeFailure;
                if (hobOutcomes.Observe(b.PredictedCost, b.Features, b.Seconds, success))
                {
                    hobOutcomeLast = "usable=" + b.Usable.Count + "/" + b.Items.Length
                        + " seconds=" + b.Seconds.ToString("F2") + " predicted=" + b.PredictedCost.ToString("F2")
                        + " success=" + success + " recoveredFallback=" + (ready && b.Fallback && !b.OutcomeFailure)
                        + (b.Wide ? " peak=" + b.SimultaneousPeak : "");
                    Log("HOBS outcome " + hobOutcomeLast);
                    try { Directory.CreateDirectory(Dump.Dir); hobOutcomes.Save(HobPath + ".outcomes"); }
                    catch (Exception ex) { Debug.LogWarning("[parzisfriend] hob outcome save: " + ex.Message); }
                }
                hobPendingMeals.RemoveAt(n);
            }
        }
        readonly Dictionary<int, HobBatch> hobBatches = new Dictionary<int, HobBatch>();
        string HobPath => Path.Combine(TrainingRoot, "parallel-hobs-v1.bin");
        string hobLast = "none", hobWideLast = "none", hobPlateLast = "none", hobPlateSafety = "none";
        int hobSaved, hobOverlap, hobCanceled, hobFailed;
        sealed class HobBatch
        {
            public Appl Source, RawRollback;
            public Appl[] Hobs, Buffers;
            public int[] Targets;
            public Entity[] Items = new Entity[2];
            public bool[] Started = new bool[2], Done = new bool[2];
            public bool Parallel, Overlap, Canceled, Failed, Prefetched, PreparePlates;
            public readonly HobWait Wait = new HobWait();
            public int Served = -1;
            public readonly HashSet<int> HandedOff = new HashSet<int>(), Plated = new HashSet<int>();
            public Entity PressureGroup;
            public bool Recorded, SecondCommitted, Fallback;
            public float[] LiveProductionState;
            public int LiveProductionAction, LiveProductionTarget;
            public Entity LiveProductionGroup;
            public bool LiveProductionCredited;
            public readonly HashSet<int> LiveTimingCommitted = new HashSet<int>();
            public readonly Dictionary<int, float[]> LivePlatingPending = new Dictionary<int, float[]>();
            public float[] Features;
            public bool OutcomeFailure;
            public Entity[] OutcomeHolders = new Entity[2];
            public readonly HashSet<int> Usable = new HashSet<int>();
            public float Gap, PredictedCost, RankedCost, StartTrip;
            public bool RouteSafe, OverlapSafe;
            public bool Wide, WideSource;
            public int SimultaneousPeak;
            public float[] Starts;
            public int[] FinishOrder;
            public float Epoch = -1;
            public string Context;
            public bool Stock;
            public List<Order> Orders;
            public int Pause, Day;
            public float Seconds;
            public readonly HobHandling Handling = new HobHandling();
            public Entity Cook, LastRaw;
            public Vector3 LastPosition;
            public bool[] Pass;
            public bool Direct, ReverseFinish;
            public string HandlingLog => " rawWalk=" + Handling.RawDistance.ToString("F2")
                + " passSeconds=" + Handling.PassSeconds.ToString("F2") + " handlingCost=" + Handling.Cost.ToString("F2");
        }
        void TrackHobBatch(HobBatch b)
        {
            b.Cook = Me;
            b.Pass = b.Buffers.Select(IsServiceCounter).ToArray();
            hobBatches[cur.Index] = b;
        }
        void SampleHobHandling(HobBatch b, float elapsed)
        {
            int occupied = 0;
            for (int i = 0; i < b.Items.Length; i++)
                if (b.Pass[i] && b.Items[i] != Entity.Null && HeldBy(b.Buffers[i].E) == b.Items[i]
                    && ItemId(b.Items[i]) == MeatDecision.Raw) occupied++;
            var held = HeldBy(b.Cook);
            float distance = 0;
            if (ItemId(held) == MeatDecision.Raw && EntityManager.HasComponent<CPosition>(b.Cook))
            {
                var position = EntityManager.GetComponentData<CPosition>(b.Cook).Position;
                if (b.LastRaw == held) distance = Vector3.Distance(position, b.LastPosition);
                b.LastPosition = position;
                b.LastRaw = held;
            }
            else b.LastRaw = Entity.Null;
            b.Handling.Sample(distance, occupied, elapsed);
        }
        void CancelParallelHobs(int index)
        {
            if (hobBatches.TryGetValue(index, out var b)) b.Canceled = true;
        }
        void SampleHobs(float elapsed)
        {
            LoadHobOutcomes();
            SampleHobOutcomes(elapsed);
            foreach (var b in hobBatches.Values)
            {
                if (b.Pause != routePause || b.Day != routeDay) b.Canceled = true;
                if (!enabled || !historyDay || Time.IsPaused || b.Canceled) continue;
                b.Seconds += elapsed;
                SampleHobHandling(b, elapsed);
                SampleHobWait(b);
                if (!b.Fallback && b.Wait.Expired && !b.Recorded && b.Started[0] && (!b.Parallel || b.Overlap))
                {
                    b.Recorded = hobPolicy.Observe(b.Context, b.Parallel, b.Seconds, false, b.Wait.Spent, b.Handling.Cost);
                    if (b.Recorded) SaveHobs();
                }
            }
        }
        void SampleHobWait(HobBatch b)
        {
            if (b.Stock || b.Recorded || b.Orders.Count == 0) return;
            if (b.PressureGroup == Entity.Null)
                b.PressureGroup = b.Orders.Select(o => o.Group).Distinct()
                    .OrderBy(g => EntityManager.Exists(g) && EntityManager.HasComponent<CPatience>(g)
                        ? EntityManager.GetComponentData<CPatience>(g).RemainingTime : float.PositiveInfinity).First();
            var group = b.PressureGroup;
            var em = EntityManager;
            if (!em.Exists(group) || !em.HasComponent<CWaitingForItem>(group)
                || !em.HasComponent<CPatience>(group) || em.HasComponent<CGroupEating>(group))
            { b.Wait.Sample(0, false); return; }
            var seats = em.GetBuffer<CWaitingForItem>(group);
            int served = 0;
            for (int i = 0; i < seats.Length; i++) if (seats[i].Satisfied) served++;
            if (b.Served < 0) b.Served = served;
            var timer = em.GetComponentData<CPatience>(group);
            b.Wait.Sample(timer.RemainingTime, timer.Active && served == b.Served && served < seats.Length);
        }
        void SaveHobs()
        {
            if (hobSaved == hobPolicy.Updates) return;
            try { Directory.CreateDirectory(Dump.Dir); hobPolicy.Save(HobPath); hobSaved = hobPolicy.Updates; }
            catch (Exception ex) { Debug.LogWarning("[parzisfriend] hobs save: " + ex.Message); }
        }
        string HobsDump() => "PARALLEL_HOBS updates=" + hobPolicy.Updates + " active=" + hobBatches.Count
            + " outcomeUpdates=" + hobOutcomes.Updates + " pendingMeals=" + hobPendingMeals.Count + " outcome=" + hobOutcomeLast
            + " plating=" + hobPlateLast + " overlaps=" + hobOverlap + " canceled=" + hobCanceled + " failed=" + hobFailed + " wide=" + hobWideLast + " last=" + hobLast
            + string.Concat(hobBatches.Values.Select(b => b.HandlingLog)) + "\n";
        bool HobFree(Appl a) => a != null && !OnFire(a.E) && a.HasHolder && HeldBy(a.E) == Entity.Null
            && !Reserved.Contains(a.E) && !PlatingBlocked(a.E) && !PlatingBusy(a.E)
            && !ClaimedByOther(MealStockClaim(a.E)) && Reachable(a);
        float HobSpeed(Appl a)
        {
            if (a.Def == null || a.Def.Processes == null || a.NeedsActivation || !GameData.Main.ProcessesView.GetRelevantProcess(MeatDecision.Raw, a.Id, out var p)
                || !p.IsAutomatic || p.IsBad || p.Process != MeatDecision.CookProcess) return 0;
            var process = a.Def.Processes.FirstOrDefault(x => x.Process.ID == MeatDecision.CookProcess && x.IsAutomatic);
            return process.Speed;
        }
        float HobRemaining(Appl hob, int target)
        {
            float speed = HobSpeed(hob);
            int id = HeldIdOf(hob.E);
            float total = 0;
            var seen = new HashSet<int>();
            while (id != target && seen.Add(id))
            {
                if (!Data.TryGet<Item>(id, out var item) || item.DerivedProcesses == null) return -1;
                var next = item.DerivedProcesses.FirstOrDefault(p => p.Process.ID == MeatDecision.CookProcess && !p.IsBad);
                if (next.Result == null || speed <= 0) return -1;
                float progress = 0;
                var held = HeldBy(hob.E);
                if (total == 0 && EntityManager.HasComponent<CItemUndergoingProcess>(held))
                    progress = Mathf.Clamp01(EntityManager.GetComponentData<CItemUndergoingProcess>(held).Progress);
                total += next.Duration * (1 - progress) / speed;
                id = next.Result.ID;
            }
            return id == target ? total : -1;
        }
        float HobLeg(ref Vector3 from, Appl target) => HobPlating.LegSeconds(PlatingLeg(ref from, target));
        Vector3 HobStand(Appl appliance)
        {
            var from = MyPos;
            return float.IsInfinity(PlatingLeg(ref from, appliance)) ? appliance.Pos : from;
        }
        bool LooseRaw(Appl a) => a.HasHolder && !a.IsProvider && !a.IsTable && IsStash(a)
            && HeldIdOf(a.E) == MeatDecision.Raw && !Reserved.Contains(a.E) && !PlatingBlocked(a.E)
            && !PlatingBusy(a.E) && !ServerBuffet(a) && !IsReturnCounter(a) && Reachable(a)
            && !ClaimedByOther(MealStockClaim(HeldBy(a.E))) && CookWalkSteps(a) >= 0;

        IEnumerable<int> TakeHobRaw(HobBatch batch)
        {
            var source = HobReplan.RawSource(Appls.Where(LooseRaw).OrderBy(a => CookWalkSteps(a)), batch.Source);
            if (source == batch.Source)
            {
                foreach (var step in TakeFrom(source.E, MeatDecision.Raw)) yield return step;
                yield break;
            }
            var item = HeldBy(source.E);
            var key = MealStockClaim(item);
            Claim(key);
            try
            {
                foreach (var step in CookGo(source.E)) yield return step;
                if (!R || MyHeld() != Entity.Null || HeldBy(source.E) != item || ItemId(item) != MeatDecision.Raw)
                { R = false; yield break; }
                foreach (var step in Grab(source.E)) yield return step;
                R = MyHeld() == item;
                if (R) Log("HOBS reused raw counter=" + source.E.Index);
            }
            finally { Release(key); }
        }

        List<Entity> HobSupply()
        {
            var available = Appls.Where(a => a.HasHolder && !a.IsTable).Select(a => HeldBy(a.E)).Where(e => e != Entity.Null).Distinct().ToList();
            foreach (var ag in agents.Where(a => !a.RemoveMe)) { var item = HeldBy(ag.Me); if (item != Entity.Null && !available.Contains(item)) available.Add(item); }
            return available;
        }

        void MissingSteaks(IEnumerable<Order> group, List<Entity> available, out List<int> missing, out List<Order> neededOrders)
        {
            missing = new List<int>();
            neededOrders = new List<Order>();
            var supply = new List<Entity>(available);
            foreach (var order in group)
            {
                var ready = supply.FirstOrDefault(e => MealMatches(order, e));
                if (ready != Entity.Null) { supply.Remove(ready); continue; }
                if (!OwnsAutomaticMeal(order.ItemId) || ClaimedByOther(MealClaim(order))) continue;
                // A staged cut can turn the planner's Fetch into Pickup. Read the
                // ordered doneness independently of how the current plan sources it.
                int target = order.Comps?.FirstOrDefault(MeatDecision.Steak) ?? 0;
                if (target == 0) target = HobSteak(PlanOrder(order))?.Item ?? 0;
                if (target == 0) continue;
                var loose = supply.FirstOrDefault(e => ItemId(e) == target);
                if (loose != Entity.Null) { supply.Remove(loose); continue; }
                missing.Add(target); neededOrders.Add(order);
            }
        }

        IEnumerable<int> TryParallelHobs(bool stock)
        {
            R = false;
            if (stock) yield break; // Production is bounded by actual outstanding table demand.
            if (cur == null || cur.Role != BotRole.Cook || MyHeld() != Entity.Null || hobBatches.ContainsKey(cur.Index)
                || cur.Spec.Make.Count > 0 || cfg.Make.Count > 0 || ServerCounterRequested() || WaiterReturningEmpty()) yield break;
            Snapshot();
            var targets = new List<int>();
            var selectedOrders = new List<Order>();
            var live = ServiceMeals();
            // Finish existing cooked portions before committing another raw pair.
            if (Appls.Any(a => a.HasHolder && !a.IsTable && Reachable(a) && !Reserved.Contains(a.E)
                && !IsReturnCounter(a) && !ClaimedByOther(MealStockClaim(a.E))
                // A finished plate waiting on a pass is done, even if another guest wants the same
                // steak with a side. Counting it as half-made kept the other hobs empty.
                && (live.Any(o => MealMatches(o, HeldBy(a.E)))
                    ? !IsServiceCounter(a) || (ServerOnDuty() && !WaiterCanReach(a))
                    : live.Any(o => PartialSteakSource(a, o)
                        || (MeatDecision.Steak(HeldIdOf(a.E)) && o.Comps != null && o.Comps.Contains(HeldIdOf(a.E)))))))
                yield break;
            var available = HobSupply();
            MissingSteaks(ServerOrderPriority(live), available, out targets, out selectedOrders);
            if (targets.Count > 0 && Appls.Any(a => IsStash(a) && Reachable(a) && !Reserved.Contains(a.E)
                && MeatDecision.Steak(HeldIdOf(a.E)) && !targets.Contains(HeldIdOf(a.E))
                && !live.Any(o => o.Comps != null && o.Comps.Contains(HeldIdOf(a.E)))
                && targets.Any(t => HobStageBefore(HeldIdOf(a.E), t)))) yield break;
            if (targets.Count < 2) yield break;
            // Ordinary order assembly prepares the reusable side pot before any raw batch.
            if (selectedOrders.Any(o => MealMatch.Required(o.Comps, o.ExtraId, o.Sides)
                .Contains(BroccoliPolicy.Serving)) && HobBroccoliPot() == null) yield break;
            var priorityGroup = selectedOrders[0].Group;
            var priorityIndices = Enumerable.Range(0, selectedOrders.Count).Where(i => selectedOrders[i].Group == priorityGroup).ToArray();
            if (priorityIndices.Length >= 2)
            {
                targets = priorityIndices.Select(i => targets[i]).ToList();
                selectedOrders = priorityIndices.Select(i => selectedOrders[i]).ToList();
            }
            var wideBatch = PlanWideHobs(targets, selectedOrders);
            var pairs = HobReplan.PriorityPairs(selectedOrders.Select(o => o.Group.Index).ToList(),
                selectedOrders.Select(MealVariant).ToList());
            var source = Appls.FirstOrDefault(a => a.IsProvider && a.Prov.ProvidedItem == MeatDecision.Raw
                && a.Prov.HasAvailableItems() && !OnFire(a.E) && Reachable(a));
            if (source == null) yield break;
            var candidates = Appls.Where(a => HobFree(a) && HobSpeed(a) > 0).ToArray();
            var staging = Appls.Where(a => HobFree(a) && IsStash(a) && !a.IsTable && !a.IsProvider && !ServerBuffet(a)
                && !IsReturnCounter(a) && HobSpeed(a) == 0).ToArray();
            var loose = Appls.Where(LooseRaw).ToArray();
            var secondBuffers = staging.Concat(loose).Concat(candidates).ToArray();
            var passes = new HashSet<Entity>(secondBuffers.Where(IsServiceCounter).Select(s => s.E));
            // All caches are confined to this snapshot; retain each route's actual standing cell.
            var stands = new Dictionary<Entity, Vector3>();
            Vector3 Stand(Appl appliance)
            {
                if (!stands.TryGetValue(appliance.E, out var position))
                    stands[appliance.E] = position = HobStand(appliance);
                return position;
            }
            var steps = new Dictionary<(Vector2Int, Entity), (float seconds, Vector3 end)>();
            float Step(ref Vector3 from, Appl target)
            {
                var key = (Nav.Cell(from), target.E);
                if (!steps.TryGetValue(key, out var result))
                {
                    var end = from;
                    float seconds = HobLeg(ref end, target);
                    steps[key] = result = (seconds, end);
                }
                from = result.end;
                return result.seconds;
            }
            var legs = new Dictionary<(Entity, Entity), float>();
            float Leg(Appl a, Appl b)
            {
                var key = (a.E, b.E);
                if (!legs.TryGetValue(key, out float value)) { var from = Stand(a); legs[key] = value = Step(ref from, b); }
                return value;
            }
            float Route(Appl origin, params Appl[] stops)
            {
                var from = Stand(origin);
                float seconds = 0;
                foreach (var stop in stops) seconds += Step(ref from, stop);
                return seconds;
            }
            var durations = new Dictionary<(Entity, int), float>();
            float Duration(Appl a, int t)
            {
                var key = (a.E, t);
                if (!durations.TryGetValue(key, out float value)) durations[key] = value = HobRawDuration(a, t);
                return value;
            }
            var cleanSources = Appls.Where(p => p.IsProvider && p.Prov.ProvidedItem == 793377380
                && LiveProviderCount(p.E) > 0 && !OnFire(p.E) && Reachable(p) && !Reserved.Contains(p.E) && !IsReturnCounter(p)).ToArray();
            float NextPlate(ref Vector3 from, Appl hob)
            {
                var origin = from;
                var plate = cleanSources.OrderBy(p => Vector3.Distance(origin, p.Pos)).FirstOrDefault();
                return plate == null ? float.PositiveInfinity : Step(ref from, plate) + Step(ref from, hob);
            }
            int cleanPlateCount = cleanSources.Sum(p => Math.Max(0, LiveProviderCount(p.E)));
            var deliverySites = staging.Where(p => IsServiceCounter(p) && (!ServerOnDuty() || WaiterCanReach(p))).ToArray();
            var plateRoutes = new Dictionary<(Entity, Entity), (Appl clean, Appl delivery)>();
            foreach (var first in candidates) foreach (var second in candidates)
            {
                if (first.E == second.E) continue;
                var clean = cleanSources.OrderBy(p => Leg(second,p) + Leg(p,first)).FirstOrDefault();
                var delivery = deliverySites.OrderBy(p => Leg(first,p) + (clean == null ? 0 : Leg(p,clean))).FirstOrDefault();
                plateRoutes[(first.E,second.E)] = (clean,delivery);
            }
            var rollbackSites = staging.Where(p => SafeRawHobParking(p) && !Reserved.Contains(p.E)).ToArray();
            bool canPreparePlates = !DedicatedWasherOnDuty();
            var liveCandidates = new List<(HobBatch batch, bool safe, float cost)>();
            HobBatch batch = null; bool bestSafe = false; float bestCost = float.PositiveInfinity;
            float chosenTrip = 0, chosenPredicted = 0; bool chosenOverlapSafe = false;
            foreach (var a in candidates) foreach (var b in candidates)
            {
                if (a.E == b.E) continue;
                foreach (var x in staging) foreach (var y in secondBuffers)
                {
                    if (x.E == y.E || y.E == a.E || y.E == b.E) continue;
                    // Compare a direct second pickup against pre-staging. Reuse loose cuts first.
                    for (int pickup = 0; pickup < (loose.Length == 0 ? 2 : 1); pickup++)
                    for (int finish = 0; finish < 2; finish++)
                    foreach (var pair in pairs)
                    for (int flip = 0; flip < (MealVariant(selectedOrders[pair[0]]) == MealVariant(selectedOrders[pair[1]]) ? 1 : 2); flip++)
                    {
                        bool direct = pickup == 1;
                        bool reverse = finish == 1;
                        // Reverse routes evacuate both cuts before any plating or side work.
                        // Dedicated interior landing sites remain reserved throughout cooking.
                        if (reverse && (IsServiceCounter(x) || !SafeRawHobParking(x)
                            || !SafeRawHobParking(y) || HobSpeed(y) > 0)) continue;
                        var via = direct ? source : y;
                        int firstOrder = pair[flip], secondOrder = pair[1-flip];
                        int t0 = targets[firstOrder], t1 = targets[secondOrder];
                        float d0 = Duration(a, t0), d1 = Duration(b, t1);
                        if (!(d0 > 0 && d1 > 0)) continue;
                        // Preserve the standing cell through every stop, as execution does.
                        float trip = Route(a,via,b,a);
                        float gap = Route(a,x,b) + 1f;
                        float routes = Route(a,via,b,a,x,b,y);
                        if (float.IsInfinity(routes)) continue;
                        // Budget both clean-plate trips before ignition, rather than the loose-steak buffer route.
                        var plateRoute = plateRoutes[(a.E,b.E)];
                        var clean = plateRoute.clean;
                        var delivery = plateRoute.delivery;
                        bool firstPlain = PlainHobOrder(selectedOrders[firstOrder], t0);
                        bool plain = firstPlain && PlainHobOrder(selectedOrders[secondOrder], t1);
                        bool preparePlates = !reverse && canPreparePlates && plain && direct && clean != null
                            && cleanPlateCount >= 2;
                        if (HobSpeed(y) > 0 && !preparePlates) continue;
                        if (!direct && !preparePlates && (!SafeRawHobParking(y) && !LooseRaw(y))) continue;
                        if (preparePlates) delivery = x;
                        float firstPlate = clean == null ? float.PositiveInfinity : preparePlates ? Route(b,x,a) : Route(b,clean,a);
                        if (plain && clean != null && delivery != null)
                            gap = preparePlates ? Route(a,x,y,b) + 3f
                                : HobPlating.Gap(Leg(a,delivery), Leg(delivery,clean) + Leg(clean,b));
                        // Execution fetches a plate for the first portion even in a mixed pair.
                        // Use the same provider choice as the live deadline check.
                        if (firstPlain && !preparePlates)
                        {
                            var from = Stand(a);
                            Step(ref from, via); Step(ref from, b);
                            firstPlate = NextPlate(ref from, a);
                        }
                        bool safe = plain
                            ? clean != null && delivery != null && HobPlating.PairSafe(d0,d1,Route(a,via,b),
                                firstPlate + (HobSpeed(a) > 1 || HobSpeed(b) > 1 ? 1.5f : 0),gap)
                            : HobReplan.PairSafe(d0, d1, trip, gap);
                        if (reverse)
                        {
                            safe = HobReplan.ReverseSafe(d0, d1, Route(a,via,b), Route(b,y,a));
                            if (!safe) continue;
                        }
                        // A direct pickup also needs an empty interior counter for a refused
                        // second ignition. Budget the same occupied-hands return as execution.
                        Appl rollback = null;
                        float abortTrip = float.PositiveInfinity;
                        if (direct)
                        {
                            rollback = rollbackSites.Where(p => p.E != x.E && (p.E != y.E || !preparePlates))
                                .OrderBy(p => Leg(a,p)).FirstOrDefault();
                            if (rollback != null)
                            {
                                var from = Stand(a);
                                abortTrip = Step(ref from, source) + Step(ref from, rollback);
                                abortTrip += firstPlain
                                    ? preparePlates ? Step(ref from, x) + Step(ref from, a)
                                        : NextPlate(ref from, a)
                                    : Step(ref from, a);
                            }
                        }
                        safe &= HobReplan.LaunchSafe(d0, !reverse && firstPlain ? Route(a,via,b) + firstPlate : trip, direct, abortTrip);
                        if ((direct || reverse) && !safe) continue;
                        var hs = new[] { a,b }; var bs = new[] { x,y }; var ts = new[] { t0,t1 };
                        string context = "table:" + string.Join(",", ts) + ":"
                            + string.Join(";", hs.Select(h => h.Id + "@" + PlatingCell(h) + "x" + HobSpeed(h)))
                            + ":source=" + PlatingCell(source) + ":buffers=" + string.Join(";", bs.Select(PlatingCell));
                        if (reverse) context += ":finish=1,0:offheat";
                        if (direct) context += preparePlates ? ":plates-direct" : ":direct";
                        foreach (bool parallel in safe ? new[] { true, false } : new[] { false })
                        {
                        if (HobSpeed(y) > 0 && !parallel) continue;
                        // Raw pickup/plate return happen during cooking; do not charge those legs again.
                        float predicted = reverse && parallel ? d0 + Leg(a,x) + Route(b,y,a)
                            : parallel
                            ? Math.Max(d0 + gap, Route(a,via,b) + d1) + Leg(b,y)
                            : d0 + d1 + routes;
                        if (parallel && preparePlates)
                            predicted += Route(source,clean,x,clean,y,source,a);
                        if (parallel && !direct && HeldBy(y.E) == Entity.Null)
                        {
                            float stagingTrip = Leg(source,y) + Leg(y,source);
                            if (float.IsInfinity(stagingTrip)) continue;
                            // Include only the actual pre-ignition trip; elapsed outcomes include handling.
                            predicted += stagingTrip;
                        }
                        LoadHobOutcomes();
                        var features = HobOutcomeModel.Features(d0, d1, routes, parallel, direct, reverse,
                            parallel && preparePlates, (firstPlain ? 0 : 1) + (PlainHobOrder(selectedOrders[secondOrder], t1) ? 0 : 1));
                        float cost = hobOutcomes.RankingEstimate(predicted, features);
                        bool serialPlateSafe = plain && clean != null && delivery != null
                            && HobPlating.FetchSafe(d0, Leg(a,clean) + Leg(clean,a), HobSpeed(a))
                            && HobPlating.FetchSafe(d1, Leg(b,clean) + Leg(clean,b), HobSpeed(b));
                        bool routeSafe = parallel ? safe : reverse || serialPlateSafe;
                        if (!routeSafe && (HobSpeed(a) > 1 || HobSpeed(b) > 1)) continue;
                        bool better = HobRanking.Better(routeSafe, cost, batch != null, bestSafe, bestCost);
                        var previousBatch = batch;
                        if (!better && !routeSafe) continue;
                        if (better) { bestSafe = routeSafe; bestCost = cost; chosenTrip = trip;
                        chosenOverlapSafe = safe; chosenPredicted = predicted;
                        }
                        var candidate = new HobBatch { Source = source, Hobs = hs, Buffers = bs, Targets = ts, Context = context,
                            Features = features, Gap = gap, PredictedCost = predicted, RankedCost = cost, StartTrip = trip, RouteSafe = routeSafe, OverlapSafe = safe, Stock = false, Orders = new List<Order> { selectedOrders[firstOrder], selectedOrders[secondOrder] },
                            Parallel = parallel, ReverseFinish = reverse, Direct = direct, RawRollback = rollback, PreparePlates = parallel && preparePlates, Pause = routePause, Day = routeDay };
                        if (routeSafe && candidate.Orders.All(o => o.Group == candidate.Orders[0].Group))
                        {
                            int prior = liveCandidates.FindIndex(c => c.batch.Targets[0] == candidate.Targets[0]
                                && c.batch.Orders[0].Group == candidate.Orders[0].Group
                                && c.batch.Parallel == candidate.Parallel
                                && c.batch.Direct == candidate.Direct && c.batch.ReverseFinish == candidate.ReverseFinish
                                && c.batch.PreparePlates == candidate.PreparePlates);
                            if (prior < 0) liveCandidates.Add((candidate, true, cost));
                            else if (cost < liveCandidates[prior].cost) liveCandidates[prior] = (candidate, true, cost);
                        }
                        batch = better ? candidate : previousBatch;
                        }
                    }
                }
            }
            string wideComparison = " pairPerPortion=" + (batch == null ? "none" : (batch.RankedCost / 2f).ToString("F2"));
            if (wideBatch != null && (batch == null || !batch.RouteSafe || wideBatch.RankedCost < batch.RankedCost / 2f))
            {
                string wideTrace = hobWideLast;
                hobWideLast = "scheduled width=" + wideBatch.Hobs.Length + " parallel=" + wideBatch.Parallel
                    + " finish=" + string.Join(",", wideBatch.FinishOrder)
                    + " starts=" + string.Join(",", wideBatch.Starts.Select(t => t.ToString("F2")))
                    + " perPortion=" + wideBatch.RankedCost.ToString("F2");
                hobWideLast += wideComparison + " sourceDirect=" + wideBatch.WideSource + " " + wideTrace;
                Log("HOBS wide chosen " + hobWideLast);
                Log("HOBS plan " + hobWideLast + " predicted=" + wideBatch.PredictedCost.ToString("F2") + " " + wideBatch.Context);
                TrackHobBatch(wideBatch);
                CaptureServiceDecision("hobs " + hobWideLast + " " + wideBatch.Context);
                foreach (var step in ResumeWideHobs(wideBatch)) yield return step;
                yield break;
            }
            hobWideLast = "skipped " + hobWideLast + wideComparison;
            Log("HOBS wide " + hobWideLast);
            if (batch == null) yield break;
            hobLastExplored = false;
            if (LiveLearningActive && bestSafe)
                batch = LiveHobProduction(batch, liveCandidates, selectedOrders);
            bestSafe = batch.RouteSafe; bestCost = batch.RankedCost;
            chosenOverlapSafe = batch.OverlapSafe; chosenPredicted = batch.PredictedCost; chosenTrip = batch.StartTrip;
            SampleHobWait(batch);
            TrackHobBatch(batch);
            hobLast = "chosen " + (batch.Parallel ? "parallel " : "serial ") + batch.Context
                + " safe=" + bestSafe + " overlapSafe=" + chosenOverlapSafe
                + " finish=" + (batch.ReverseFinish ? batch.Parallel ? "1,0-offheat" : "0,1-offheat" : "0,1")
                + " modeReason=" + (!chosenOverlapSafe ? "overlap-deadline" : batch.Parallel ? "policy-parallel" : "policy-serial")
                + " trip=" + chosenTrip.ToString("F2") + " gap=" + batch.Gap.ToString("F2")
                + " cost=" + bestCost.ToString("F2") + " predicted=" + chosenPredicted.ToString("F2")
                + HobComparison(liveCandidates, batch)
                + " explored=" + hobLastExplored
                + " outcomeModeSamples=" + hobOutcomes.Samples(batch.Features)
                + " outcomeUpdates=" + hobOutcomes.Updates
                + " serialSamples=" + hobPolicy.Samples(batch.Context, false)
                + " parallelSamples=" + hobPolicy.Samples(batch.Context, true)
                + " serialEstimate=" + hobPolicy.Estimate(batch.Context, false).ToString("F2")
                + " parallelEstimate=" + hobPolicy.Estimate(batch.Context, true).ToString("F2");
            CaptureServiceDecision("hobs " + hobLast);
            if (LiveLearningActive) Log("HOBS plan " + hobLast);
            foreach (var step in ResumeParallelHobs()) yield return step;
        }
        // Orders retain their identity; assigning appliances in every ignition order
        // lets the route planner compare different speeds without recipe special cases.
        IEnumerable<T[]> WideHobAssignments<T>(T[] available, int count, Func<T,string> identity = null)
        {
            var chosen = new T[count];
            var used = new bool[available.Length];
            IEnumerable<T[]> Visit(int depth)
            {
                if (depth == count) { yield return chosen.ToArray(); yield break; }
                var seen = identity == null ? null : new HashSet<string>();
                for (int i = 0; i < available.Length; i++)
                {
                    if (used[i] || (seen != null && !seen.Add(identity(available[i])))) continue;
                    used[i] = true; chosen[depth] = available[i];
                    foreach (var assignment in Visit(depth + 1)) yield return assignment;
                    used[i] = false;
                }
            }
            foreach (var assignment in Visit(0)) yield return assignment;
        }

        HobBatch PlanWideHobs(List<int> targets, List<Order> orders)
        {
            hobWideLast = "no raw source clean=0 recipe=0 timing=0 legal=0";
            var source = Appls.FirstOrDefault(a => a.IsProvider && a.Prov.ProvidedItem == MeatDecision.Raw
                && a.Prov.HasAvailableItems() && !OnFire(a.E) && Reachable(a));
            if (source == null) return null;
            var hobs = Appls.Where(a => HobFree(a) && HobSpeed(a) > 0).OrderBy(a => HobSpeed(a)).ToArray();
            var buffers = Appls.Where(a => HobFree(a) && IsStash(a) && !a.IsTable && !a.IsProvider
                && !ServerBuffet(a) && !IsReturnCounter(a) && !IsServiceCounter(a) && !cfg.AllOutputCells.Contains(Nav.Cell(a.Pos)) && HobSpeed(a) == 0).ToArray();
            HobBatch best = null; float bestCost = float.PositiveInfinity;
            int width = Math.Min(targets.Count, Math.Min(hobs.Length, buffers.Length));
            var passes = new HashSet<Entity>(buffers.Where(IsServiceCounter).Select(s => s.E));
            var stands = new Dictionary<Entity, Vector3>();
            var plates = new Dictionary<Entity, Appl>();
            var durations = new Dictionary<(Entity, int), float>();
            var tolerances = new Dictionary<(Entity, int), float>();
            Vector3 Stand(Appl a)
            {
                if (!stands.TryGetValue(a.E, out var value)) stands[a.E] = value = HobStand(a);
                return value;
            }
            Appl Clean(Appl a)
            {
                if (!plates.TryGetValue(a.E, out var value)) plates[a.E] = value = NearestHobPlate(a);
                return value;
            }
            float Duration(Appl a, int target)
            {
                var key = (a.E, target);
                if (!durations.TryGetValue(key, out var value)) durations[key] = value = HobRawDuration(a, target);
                return value;
            }
            float Tolerance(Appl a, int target)
            {
                var key = (a.E, target);
                if (!tolerances.TryGetValue(key, out var value)) tolerances[key] = value = HobStageTolerance(a, target, true);
                return value;
            }
            var legs = new Dictionary<(Vector3, Entity), (float cost, Vector3 end)>();
            float Leg(ref Vector3 from, Appl to)
            {
                var key = (from, to.E);
                if (!legs.TryGetValue(key, out var value))
                {
                    float cost = HobLeg(ref from, to);
                    value = (cost, from); legs[key] = value;
                }
                from = value.end; return value.cost;
            }
            int examined = 0, noClean = 0, unsupported = 0, noTiming = 0, legal = 0;
            IEnumerable<(int[] indices, Appl[] hs, bool directSource)> Candidates(int n)
            {
                // Interleave appliance assignments with a bounded set of distinct
                // missing-order selections, including orders beyond the batch width.
                // Every subset retains current-table demand; ignition order stays free.
                var selections = WideHobAssignments(Enumerable.Range(0,orders.Count).ToArray(), n,
                    i => orders[i].Group.Index + ":" + MealVariant(orders[i]))
                    .Where(indices => indices.Any(i => orders[i].Group == orders[0].Group))
                    .Take(16).ToArray();
                foreach (var hs in WideHobAssignments(hobs, n))
                    foreach (var indices in selections)
                        foreach (bool directSource in new[] { true, false })
                            yield return (indices, hs, directSource);
            }
            LoadHobOutcomes();
            // Three-hob budget covers all six assignments with 16 selections and
            // both launch modes. Separate lazy budgets retain room for pairs.
            // The pure finish-order solver is factorial too, so cap its width at four.
            for (int n = Math.Min(width, 4); n >= 2; n--)
                foreach (var candidate in Candidates(n).Take(n == 3 ? 192 : 64))
                {
                    examined++;
                    var indices = candidate.indices; var hs = candidate.hs; bool directSource = candidate.directSource;
                    var ts = indices.Select(i => targets[i]).ToArray();
                    var os = indices.Select(i => orders[i]).ToList();
                    var remainingBuffers = buffers.ToList(); var bs = new Appl[n];
                    // Give the urgent, fast cut the nearest landing before the
                    // slower cuts consume it; this remains independent of recipe IDs.
                    foreach (int i in Enumerable.Range(0,n).OrderBy(i => Duration(hs[i], ts[i])))
                    {
                        bs[i] = remainingBuffers.OrderBy(a => Vector3.Distance(a.Pos, hs[i].Pos)).First();
                        remainingBuffers.Remove(bs[i]);
                    }
                    var duration = new float[n]; var start = new float[n]; var tolerance = new float[n];
                    var drain = new float[n,n]; var returns = new float[n];
                    var clean = Clean(hs[n-1]);
                    if (clean == null) { noClean++; continue; }
                    if (Enumerable.Range(0,n).Any(i => !PlainHobOrder(os[i], ts[i])
                        && !BroccoliHobOrder(os[i], ts[i]))) { unsupported++; continue; }
                    for (int i = 0; i < n; i++)
                    {
                        duration[i] = Duration(hs[i], ts[i]);
                        tolerance[i] = Tolerance(hs[i], ts[i]);
                        if (i == 0) continue;
                        var from = Stand(hs[i-1]);
                        start[i] = Leg(ref from, directSource ? source : bs[i]) + Leg(ref from, hs[i]);
                    }
                    for (int i = 0; i < n; i++)
                    {
                        var from = Stand(hs[n-1]);
                        returns[i] = Leg(ref from, clean) + Leg(ref from, hs[i]);
                        for (int j = 0; j < n; j++)
                        {
                            from = Stand(hs[i]);
                            drain[i,j] = Leg(ref from, bs[i]) + Leg(ref from, clean) + Leg(ref from, hs[j]);
                        }
                    }
                    if (!HobSchedule.PlanFlexible(duration, start, drain, returns, out var starts, out var finishOrder, tolerance))
                    { noTiming++; continue; }
                    // Preserve the ordinary pair planner and compare flexible direct
                    // forward and reverse finishes alongside its existing options.
                    if (n == 2 && !directSource) continue;
                    string context = "wide:" + string.Join(",", ts) + ":"
                        + string.Join(";", hs.Select(a => a.Id + "@" + PlatingCell(a) + "x" + HobSpeed(a)))
                        + ":source=" + PlatingCell(source) + ":buffers=" + string.Join(";", bs.Select(PlatingCell))
                        + (directSource ? ":source-direct" : ":raw-staged");
                    if (source == null || context.Length > 512) continue;
                    foreach (bool parallel in n == 2 ? new[] { true } : new[] { true, false })
                    {
                    float distance = 0, blocked = 0;
                    for (int i = 0; i < n; i++)
                    {
                        distance += directSource ? Vector3.Distance(source.Pos, hs[i].Pos)
                            : Vector3.Distance(source.Pos, bs[i].Pos) + Vector3.Distance(bs[i].Pos, hs[i].Pos);
                        if (passes.Contains(bs[i].E)) blocked += starts[i] + 1f;
                    }
                    var stagingFrom = MyPos;
                    float staging = 0;
                    if (!directSource)
                        for (int i = 0; i < n; i++)
                            staging += Leg(ref stagingFrom, source) + Leg(ref stagingFrom, bs[i]);
                    staging += Leg(ref stagingFrom, directSource ? source : bs[0]) + Leg(ref stagingFrom, hs[0]);
                    int firstFinish = finishOrder[0];
                    float pickup = Math.Max(starts[firstFinish] + duration[firstFinish], starts[n-1] + returns[firstFinish] + 1.5f);
                    for (int k = 1; k < n; k++)
                        pickup = Math.Max(starts[finishOrder[k]] + duration[finishOrder[k]],
                            pickup + drain[finishOrder[k-1],finishOrder[k]] + 1.5f);
                    var finalFrom = Stand(hs[finishOrder[n-1]]);
                    float predicted = staging + (parallel ? pickup : duration.Sum() + start.Sum()) + Leg(ref finalFrom, bs[finishOrder[n-1]])
                        + HobHandling.Penalty(distance, blocked);
                    // This flag describes direct plate-on-hob finishing. Both raw
                    // launch modes plate directly; WideSource records raw staging.
                    var features = HobOutcomeModel.ScheduleFeatures(duration, start.Sum(), parallel, true, finishOrder,
                        Enumerable.Range(0,n).Count(i => !PlainHobOrder(os[i], ts[i])));
                    float cost = hobOutcomes.RankingEstimate(predicted, features);
                    legal++;
                    cost /= n; // Compare observed time per fulfilled portion across widths.
                    if (cost >= bestCost) continue;
                    bestCost = cost;
                    best = new HobBatch { Source = source, Hobs = hs, Buffers = bs, Targets = ts.ToArray(),
                        Orders = os, Items = new Entity[n], Started = new bool[n], Done = new bool[n],
                        OutcomeHolders = new Entity[n], Features = features, RankedCost = cost, PredictedCost = predicted, RouteSafe = true,
                        Wide = true, WideSource = directSource, Starts = starts, FinishOrder = finishOrder, Parallel = parallel, Context = context, Pause = routePause, Day = routeDay };
                    }
                }
            if (best == null) hobWideLast = "demand=" + targets.Count + " hobs=" + hobs.Length
                + " buffers=" + buffers.Length + " (capacity or deadline routes unsafe)";
            if (best != null) hobWideLast = "candidate width=" + best.Hobs.Length + " perPortion=" + best.RankedCost.ToString("F2") + " examined=" + examined;
            hobWideLast += " clean=" + noClean + " recipe=" + unsupported + " timing=" + noTiming + " legal=" + legal;
            return best;
        }

        float WideHobDeadline(HobBatch b, int i)
        {
            float remaining = HobRemaining(b.Hobs[i], b.Targets[i]);
            return remaining < 0 ? -1 : remaining + HobStageTolerance(b.Hobs[i], b.Targets[i], true);
        }

        IEnumerable<int> ResumeWideHobs(HobBatch b)
        {
            R = false;
            foreach (var a in b.Hobs.Concat(b.Buffers.Where((x, j) => !b.HandedOff.Contains(j)))) { Reserved.Add(a.E); Claim(MealStockClaim(a.E)); }
            if (b.RawRollback != null) { Reserved.Add(b.RawRollback.E); Claim(MealStockClaim(b.RawRollback.E)); }
            foreach (var order in b.Orders) Claim(MealClaim(order));
            try
            {
                for (int i = 0; i < b.Hobs.Length; i++)
                {
                    if (b.Items[i] == Entity.Null) continue;
                    if (HeldBy(b.Hobs[i].E) == b.Items[i]) b.Started[i] = true;
                    if (b.Started[i] && HeldBy(b.Buffers[i].E) == b.Items[i]) b.Done[i] = true;
                }
                // Stage every exact portion before any cooking deadline begins.
                for (int i = 0; i < b.Hobs.Length && !b.WideSource && !b.Started.Any(x => x) && !b.Canceled; i++)
                {
                    if (b.Items[i] != Entity.Null && HeldBy(b.Buffers[i].E) == b.Items[i]) continue;
                    if (!HobCanCommit(b)) { b.Canceled = true; break; }
                    if (MyHeld() == Entity.Null) foreach (var step in TakeHobRaw(b)) yield return step;
                    if (ItemId(MyHeld()) != MeatDecision.Raw) { b.Canceled = true; break; }
                    b.Items[i] = MyHeld();
                    foreach (var step in ParkHobItem(b, i)) yield return step;
                    if (MyHeld() != Entity.Null || HeldBy(b.Buffers[i].E) != b.Items[i]) { R = true; yield break; }
                }
                for (int i = 0; i < b.Hobs.Length && !b.Canceled; i++)
                {
                    if (b.Started[i] || b.Done[i]) continue;
                    if (!HobCanCommit(b)) { b.Canceled = true; break; }
                    if (b.Fallback && MyHeld() != Entity.Null)
                    {
                        int staged = Array.FindIndex(b.Items, x => x == MyHeld());
                        if (staged >= 0 && !b.Started[staged] && HeldBy(b.Buffers[staged].E) == Entity.Null)
                            foreach (var step in ParkHobItem(b, staged)) yield return step;
                    }
                    if (!b.Parallel || b.Fallback)
                        foreach (int j in Enumerable.Range(0, i).Where(j => b.Started[j] && !b.Done[j])
                            .OrderBy(j => HobRemaining(b.Hobs[j], b.Targets[j])).ToArray())
                            foreach (var step in DrainHob(b, j)) yield return step;
                    if (b.Failed) { b.Canceled = true; break; }
                    if (b.Started.Where((x,j) => x && !b.Done[j]).Any() && (!b.Parallel || b.Fallback)) { R = true; yield break; }
                    // Every live deadline must tolerate the entire excursion, including return.
                    var from = MyPos;
                    var rawSource = b.WideSource && b.Items[i] == Entity.Null
                        ? b.Source : b.Buffers[i];
                    bool holdingRaw = b.Items[i] != Entity.Null && MyHeld() == b.Items[i];
                    float excursion = (holdingRaw ? 0 : HobLeg(ref from, rawSource)) + HobLeg(ref from, b.Hobs[i]);
                    bool safe = true;
                    for (int j = 0; j < i; j++) if (b.Started[j] && !b.Done[j])
                    {
                        var back = from;
                        if (HeldBy(b.Hobs[j].E) != b.Items[j] || !HobReplan.CanOverlap(WideHobDeadline(b, j),
                            excursion + HobNextPlateLeg(ref back, b.Hobs[j], b), 1.5f)) safe = false;
                    }
                    if (!safe) { b.Fallback = true; i--; continue; }
                    if (MyHeld() == Entity.Null) foreach (var step in TakeFrom(rawSource.E, MeatDecision.Raw)) yield return step;
                    if (b.Items[i] == Entity.Null && rawSource.E == b.Source.E && ItemId(MyHeld()) == MeatDecision.Raw)
                        b.Items[i] = MyHeld();
                    if (b.Items[i] == Entity.Null || MyHeld() != b.Items[i]) { b.Canceled = true; break; }
                    foreach (var step in CookGo(b.Hobs[i].E)) yield return step;
                    if (!R || !HobCanCommit(b) || HeldBy(b.Hobs[i].E) != Entity.Null) { b.Canceled = true; break; }
                    bool waitFallback = false;
                    while (b.Epoch >= 0 && b.Parallel && !b.Fallback && b.Seconds - b.Epoch < b.Starts[i])
                    {
                        if (!HobCanCommit(b)) { b.Canceled = true; break; }
                        for (int j = 0; j < i; j++) if (b.Started[j] && !b.Done[j])
                        {
                            var back = MyPos;
                            if (!HobReplan.CanOverlap(WideHobDeadline(b, j),
                                HobNextPlateLeg(ref back, b.Hobs[j], b), 1.5f)) { b.Fallback = true; waitFallback = true; }
                        }
                        if (b.Fallback) break;
                        yield return 0;
                    }
                    if (b.Canceled) break;
                    if (waitFallback) { i--; continue; }
                    // Movement may have been obstructed. Preserve the return route to each live deadline.
                    if (b.Started.Where((x,j) => { var back = MyPos; return x && !b.Done[j]
                        && !HobReplan.CanOverlap(WideHobDeadline(b, j), HobNextPlateLeg(ref back, b.Hobs[j], b), 1.5f); }).Any())
                    { b.Fallback = true; i--; continue; }
                    foreach (var step in Grab(b.Hobs[i].E)) yield return step;
                    b.Started[i] = HeldBy(b.Hobs[i].E) == b.Items[i];
                    if (!b.Started[i]) { b.Canceled = true; break; }
                    if (b.Epoch < 0) b.Epoch = b.Seconds;
                    if (i > 0 && !b.Done[i-1]) b.Overlap = true;
                    b.SimultaneousPeak = Math.Max(b.SimultaneousPeak,
                        b.Started.Where((active,j) => active && !b.Done[j] && !b.Plated.Contains(j)
                            && HeldBy(b.Hobs[j].E) == b.Items[j]).Count());
                }
                if (MyHeld() != Entity.Null)
                {
                    int staged = Array.FindIndex(b.Items, x => x == MyHeld());
                    if (staged >= 0 && !b.Started[staged] && HeldBy(b.Buffers[staged].E) == Entity.Null)
                        foreach (var step in ParkHobItem(b, staged)) yield return step;
                }
                foreach (int i in b.Parallel && !b.Fallback && b.FinishOrder != null
                    ? b.FinishOrder : Enumerable.Range(0, b.Hobs.Length).OrderBy(j => HobRemaining(b.Hobs[j], b.Targets[j])).ToArray())
                    if (b.Started[i] && !b.Done[i]) foreach (var step in DrainHob(b, i)) yield return step;
                if (b.Started.Where((x,i) => x && !b.Done[i]).Any()) { R = true; yield break; }
                for (int i = 0; i < b.Hobs.Length; i++)
                    if (b.Plated.Contains(i) && !b.HandedOff.Contains(i) && HeldBy(b.Buffers[i].E) == b.Items[i]
                        && HobCanCommit(b) && MealStillOpen(b.Orders[i]))
                    {
                        if (MyHeld() == Entity.Null)
                            foreach (var step in TakeFrom(b.Buffers[i].E, b.Orders[i].ItemId)) yield return step;
                        if (MyHeld() == b.Items[i])
                            foreach (var step in PlateHobToPass(b, i)) yield return step;
                        if (MyHeld() == b.Items[i])
                            foreach (var step in ParkHobItem(b, i)) yield return step;
                    }
                FinishHobOutcome(b);
                hobLast = "wide width=" + b.Hobs.Length + " peak=" + b.SimultaneousPeak + " canceled=" + b.Canceled + " fallback=" + b.Fallback + " failed=" + b.Failed + b.HandlingLog;
                CaptureServiceDecision("hobs " + hobLast);
                hobBatches.Remove(cur.Index); SaveHobs(); R = true;
            }
            finally
            {
                if (!hobBatches.ContainsKey(cur.Index))
                {
                    foreach (var a in b.Hobs.Concat(b.Buffers)) { Reserved.Remove(a.E); Release(MealStockClaim(a.E)); }
                    if (b.RawRollback != null) { Reserved.Remove(b.RawRollback.E); Release(MealStockClaim(b.RawRollback.E)); }
                    foreach (var order in b.Orders) Release(MealClaim(order));
                }
            }
        }

        float HobBufferCost(Appl[] hobs, Appl first, Appl second, List<int> targets)
        {
            var from = HobStand(hobs[0]);
            float trip = HobLeg(ref from, second) + HobLeg(ref from, hobs[1]) + HobLeg(ref from, hobs[0]);
            from = HobStand(hobs[0]);
            float drain = HobLeg(ref from, first) + HobLeg(ref from, hobs[1]);
            from = HobStand(hobs[1]);
            float last = HobLeg(ref from, second);
            if (float.IsInfinity(trip + drain + last)) return float.PositiveInfinity;
            bool safe = trip + 1.5f < HobRawDuration(hobs[0], targets[0])
                && HobRawDuration(hobs[1], targets[1]) > drain + 2.5f;
            return trip + drain + last + (safe ? 0 : 1000);
        }
        bool HobUsefulStock(HobBatch batch, int index) => batch.Stock && OpenMeals()
            .Any(order => HobSteak(PlanOrder(order))?.Item == batch.Targets[index]);
        Node HobSteak(Node n)
        {
            if (n == null) return null;
            if (n.Kind == NK.Process && MeatDecision.Steak(n.Item))
            {
                var child = n.Child;
                while (child != null && child.Kind == NK.Process && child.Process == MeatDecision.CookProcess) child = child.Child;
                return child != null && child.Kind == NK.Fetch && child.Item == MeatDecision.Raw ? n : null;
            }
            foreach (var p in n.Parts) { var found = HobSteak(p); if (found != null) return found; }
            return null;
        }
        // Stop only the overlap. Keep both portions reserved and complete the first
        // cut before retrieving the staged raw one on the next iteration.
        IEnumerable<int> FinishFirstHob(HobBatch b)
        {
            b.Parallel = false;
            b.Fallback = true;
            b.SecondCommitted = false;
            hobLast = "finish first " + b.Context;
            Log("HOBS " + hobLast);
            if (MyHeld() == b.Items[1] && b.Items[1] != Entity.Null)
                foreach (var step in ParkHobItem(b, 1)) yield return step;
            if (MyHeld() == Entity.Null) b.Items[1] = Entity.Null;
            foreach (var step in DrainHob(b, 0)) yield return step;
            R = true;
        }

        IEnumerable<int> ResumeParallelHobs()
        {
            R = false;
            if (cur == null || !hobBatches.TryGetValue(cur.Index, out var b)) yield break;
            if (b.Wide) { foreach (var step in ResumeWideHobs(b)) yield return step; yield break; }
            foreach (var a in b.Hobs.Concat(b.Buffers.Where((x, j) => !b.HandedOff.Contains(j)))) { Reserved.Add(a.E); Claim(MealStockClaim(a.E)); }
            if (b.RawRollback != null) { Reserved.Add(b.RawRollback.E); Claim(MealStockClaim(b.RawRollback.E)); }
            foreach (var order in b.Orders) Claim(MealClaim(order));
            try
            {
                for (int n = 0; n < 2; n++)
                {
                    if (b.Items[n] == Entity.Null) continue;
                    if (HeldBy(b.Hobs[n].E) == b.Items[n]) b.Started[n] = true;
                    if (HeldBy(b.Buffers[n].E) == b.Items[n] && b.Started[n]) b.Done[n] = true;
                }
                if (HeldIdOf(b.Buffers[1].E) == MeatDecision.Raw)
                {
                    b.Prefetched = true;
                    b.Items[1] = HeldBy(b.Buffers[1].E);
                }
                if (!HobCanCommit(b)) b.Canceled = true;
                // Prepare both clean plates before either hob has a deadline. No raw pass staging.
                if (b.PreparePlates && !b.Started[0] && !b.Canceled)
                {
                    foreach (var destination in b.Buffers)
                    {
                        if (HeldIdOf(destination.E) == 793377380) continue;
                        if (HeldBy(destination.E) != Entity.Null) { b.Canceled = true; break; }
                        if (MyHeld() == Entity.Null)
                        {
                            var clean = Appls.Where(a => a.IsProvider && a.Prov.ProvidedItem == 793377380
                                && LiveProviderCount(a.E) > 0 && Reachable(a) && !Reserved.Contains(a.E))
                                .OrderBy(a => CookWalkSteps(a)).FirstOrDefault();
                            if (clean == null) { b.Canceled = true; break; }
                            foreach (var step in TakeFrom(clean.E, 793377380)) yield return step;
                        }
                        if (ItemId(MyHeld()) != 793377380) { b.Canceled = true; break; }
                        foreach (var step in PutOn(destination.E)) yield return step;
                        if (MyHeld() != Entity.Null || HeldIdOf(destination.E) != 793377380) { R = true; yield break; }
                    }
                }
                if (HobReplan.StageSecond(b.Parallel, b.Started[0], b.Prefetched, b.Canceled, b.Direct))
                {
                    if (MyHeld() == Entity.Null) foreach (var step in TakeHobRaw(b)) yield return step;
                    if (ItemId(MyHeld()) != MeatDecision.Raw) { b.Canceled = true; }
                    else
                    {
                        b.Items[1] = MyHeld();
                        foreach (var step in ParkHobItem(b, 1)) yield return step;
                        b.Prefetched = MyHeld() == Entity.Null && HeldIdOf(b.Buffers[1].E) == MeatDecision.Raw;
                        if (!b.Prefetched) { R = true; yield break; }
                    }
                }
                for (int i = 0; i < 2; i++)
                {
                    if (b.Started[i] || b.Done[i]) continue;
                    if (b.Day != routeDay || b.Pause != routePause || !HobDemandLive(b)) b.Canceled = true;
                    if (b.Canceled || (i == 1 && b.Failed)) { b.Done[i] = true; continue; }
                    if (i == 1 && (!b.Parallel || !b.Started[0] || b.Done[0]))
                    {
                        if (b.Started[0] && !b.Done[0]) foreach (var step in DrainHob(b, 0, true)) yield return step;
                        if (b.Started[0] && !b.Done[0]) { R = true; yield break; }
                    }
                    if (i == 1 && b.Started[0] && !b.Done[0])
                    {
                        var from = MyPos;
                        var pickup = b.Direct && !b.Prefetched ? b.Source : b.Buffers[1];
                        float trip = (MyHeld() == Entity.Null ? HobLeg(ref from, pickup) : 0)
                            + HobLeg(ref from, b.Hobs[1]);
                        if (b.ReverseFinish) trip += HobRawDuration(b.Hobs[1], b.Targets[1])
                            + HobLeg(ref from, b.Buffers[1]) + HobLeg(ref from, b.Hobs[0]);
                        else if (PlainHobOrder(b.Orders[0], b.Targets[0]))
                        {
                            var back = from;
                            trip += HobNextPlateLeg(ref back, b.Hobs[0], b);
                        }
                        if (!b.ReverseFinish && !PlainHobOrder(b.Orders[0], b.Targets[0])) trip += HobLeg(ref from, b.Hobs[0]);
                        // Recheck live progress before committing the second raw portion.
                        if (!HobReplan.CanOverlap(HobRemaining(b.Hobs[0], b.Targets[0]), trip, 1.5f))
                        {
                            foreach (var step in FinishFirstHob(b)) yield return step;
                            yield break;
                        }
                    }
                    if (MyHeld() == Entity.Null)
                    {
                        if (i == 1 && HeldIdOf(b.Buffers[1].E) == MeatDecision.Raw)
                        {
                            foreach (var step in TakeFrom(b.Buffers[1].E, MeatDecision.Raw)) yield return step;
                        }
                        else if (i == 1 && !b.Done[0] && b.Direct && !b.Prefetched)
                        {
                            // Fetching raw commits us to an abort route with occupied hands.
                            // Reserve that route before leaving the first cooking portion.
                            var rollback = HobPlateRollback(b, true);
                            var abortFrom = MyPos;
                            float abortTrip = HobLeg(ref abortFrom, b.Source);
                            if (rollback != null)
                            {
                                abortTrip += HobLeg(ref abortFrom, rollback);
                                abortTrip += PlainHobOrder(b.Orders[0], b.Targets[0])
                                    ? HobNextPlateLeg(ref abortFrom, b.Hobs[0], b) : HobLeg(ref abortFrom, b.Hobs[0]);
                            }
                            if (rollback == null || !HobReplan.CanOverlap(HobRemaining(b.Hobs[0], b.Targets[0]), abortTrip, 1.5f))
                            {
                                foreach (var step in FinishFirstHob(b)) yield return step;
                                yield break;
                            }
                            b.RawRollback = rollback;
                            Reserved.Add(rollback.E); Claim(MealStockClaim(rollback.E));
                            foreach (var step in TakeFrom(b.Source.E, MeatDecision.Raw))
                            {
                                yield return step;
                                var back = MyPos;
                                if (!HobCanCommit(b) || !HobReplan.CanOverlap(HobRemaining(b.Hobs[0], b.Targets[0]),
                                    HobLeg(ref back, b.Hobs[0]), 1.5f)) break;
                            }
                            if (MyHeld() == Entity.Null)
                            {
                                foreach (var step in FinishFirstHob(b)) yield return step;
                                yield break;
                            }
                        }
                        else if (i == 1 && !b.Done[0])
                        {
                            // A staged cut disappeared. Never walk to the fridge with an active deadline.
                            foreach (var step in FinishFirstHob(b)) yield return step;
                            yield break;
                        }
                        else foreach (var step in TakeHobRaw(b)) yield return step;
                    }
                    if (ItemId(MyHeld()) != MeatDecision.Raw) { b.Canceled = true; b.Done[i] = true; break; }
                    b.Items[i] = MyHeld();
                    if (!HobDemandLive(b) || b.Day != routeDay || b.Pause != routePause)
                    { b.Canceled = true; b.Done[i] = true; break; }
                    if (HeldBy(b.Hobs[i].E) != Entity.Null) { b.Canceled = true; b.Done[i] = true; break; }
                    // Walking can yield across pauses/order changes. Commit only after a fresh check.
                    foreach (var step in CookGo(b.Hobs[i].E))
                    {
                        if (!HobCanCommit(b)) { b.Canceled = true; break; }
                        yield return step;
                    }
                    if (!R || !HobCanCommit(b) || HeldBy(b.Hobs[i].E) != Entity.Null)
                    { b.Canceled = true; b.Done[i] = true; break; }
                    if (i == 1 && !b.Done[0] && b.ReverseFinish
                        && (!SafeRawHobParking(b.Buffers[0]) || !SafeRawHobParking(b.Buffers[1])))
                    {
                        foreach (var step in FinishFirstHob(b)) yield return step;
                        yield break;
                    }
                    if (i == 1 && !b.Done[0])
                    {
                        // Separate deadlines by the measured first-buffer-second route plus margin.
                        float waitAt = b.Seconds;
                        while (!b.ReverseFinish)
                        {
                            if (!HobCanCommit(b) || HeldBy(b.Hobs[0].E) != b.Items[0])
                            { b.Canceled = true; break; }
                            waitAt = Math.Min(waitAt, b.Seconds);
                            if (b.Seconds - waitAt > HobRawDuration(b.Hobs[0], b.Targets[0]) + 2f)
                            { b.Canceled = true; break; }
                            if (HobRemaining(b.Hobs[0], b.Targets[0]) <= HobRawDuration(b.Hobs[1], b.Targets[1]) - b.Gap) break;
                            yield return 0;
                        }
                        b.SecondCommitted = true;
                        if (!HobCanCommit(b) || HeldBy(b.Hobs[0].E) != b.Items[0]
                            || HobRemaining(b.Hobs[0], b.Targets[0]) < 0)
                        { b.Canceled = true; b.Done[1] = true; break; }
                        var from = MyPos;
                        if (!HobReplan.CanOverlap(HobRemaining(b.Hobs[0], b.Targets[0]),
                            HobReturnBudget(b, ref from), 1.5f))
                        {
                            foreach (var step in FinishFirstHob(b)) yield return step;
                            yield break;
                        }
                    }
                    if (i == 1 && !b.Done[0])
                    {
                        var from = MyPos;
                        if (HeldBy(b.Hobs[0].E) != b.Items[0])
                        { b.Canceled = true; b.Done[i] = true; break; }
                        if (!HobReplan.CanOverlap(HobRemaining(b.Hobs[0], b.Targets[0]), HobReturnBudget(b, ref from), 1.5f))
                        {
                            foreach (var step in FinishFirstHob(b)) yield return step;
                            yield break;
                        }
                    }
                    foreach (var step in Grab(b.Hobs[i].E))
                    {
                        if (!HobCanCommit(b))
                        {
                            b.Canceled = true;
                            body.Grab = false; body.MoveWorld = Vector2.zero;
                            break;
                        }
                        yield return step;
                    }
                    b.Started[i] = HeldBy(b.Hobs[i].E) == b.Items[i];
                    if (!b.Started[i]) { b.Canceled = true; b.Done[i] = true; break; }
                    if (i == 0 && b.LiveProductionState != null && !b.LiveProductionCredited)
                    {
                        b.LiveProductionCredited = true;
                        if (ItemId(b.Items[i]) == MeatDecision.Raw && HobCanCommit(b)
                            && b.Targets[i] == b.LiveProductionTarget && b.Orders[i].Group == b.LiveProductionGroup)
                            LiveCredit(3, b.LiveProductionState, b.LiveProductionAction);
                    }
                    if (i == 1 && !b.Done[0] && HeldBy(b.Hobs[0].E) == b.Items[0])
                    {
                        b.Overlap = true; hobOverlap++;
                        if (LiveLearningActive) Log("HOBS overlap confirmed " + b.Context);
                    }
                }
                for (int n = 0; n < 2; n++)
                {
                    int i = b.ReverseFinish && b.Parallel ? 1 - n : n;
                    if (b.Started[i] && !b.Done[i]) foreach (var step in DrainHob(b, i)) yield return step;
                    // Never wait on the slow cut while the fast cut still occupies heat.
                    if (b.ReverseFinish && b.Started[i] && !b.Done[i]) { R = true; yield break; }
                }
                // A path failure keeps ownership and retries next tick; never discard a hot-item record.
                if (b.Started.Where((x, i) => x && !b.Done[i]).Any()) { R = true; yield break; }
                for (int i = 0; i < b.Hobs.Length; i++)
                    if (b.Plated.Contains(i) && !b.HandedOff.Contains(i) && HeldBy(b.Buffers[i].E) == b.Items[i]
                        && HobCanCommit(b) && MealStillOpen(b.Orders[i]))
                    {
                        if (MyHeld() == Entity.Null)
                            foreach (var step in TakeFrom(b.Buffers[i].E, b.Orders[i].ItemId)) yield return step;
                        if (MyHeld() == b.Items[i])
                            foreach (var step in PlateHobToPass(b, i)) yield return step;
                        if (MyHeld() == b.Items[i])
                            foreach (var step in ParkHobItem(b, i)) yield return step;
                    }
                if (b.Failed && !b.Canceled) hobFailed++;
                if (b.Canceled) hobCanceled++;
                if (!b.Fallback && !b.Recorded && !b.Canceled && b.Started.All(x => x) && (!b.Parallel || b.Overlap))
                    hobPolicy.Observe(b.Context, b.Parallel, b.Seconds, !b.Failed && !b.Wait.Expired, b.Wait.Spent, b.Handling.Cost);
                hobLast = (b.Canceled ? "canceled" : b.Failed ? "failed" : "complete") + " overlap=" + b.Overlap + " seconds=" + b.Seconds.ToString("F2") + " patienceSpent=" + b.Wait.Spent.ToString("F3") + " expired=" + b.Wait.Expired + " " + b.Context;
                hobLast += b.HandlingLog;
                CaptureServiceDecision("hobs " + hobLast);
                FinishHobOutcome(b);
                hobBatches.Remove(cur.Index); SaveHobs();
                R = true;
            }
            finally
            {
                if (!hobBatches.ContainsKey(cur.Index))
                {
                    foreach (var a in b.Hobs.Concat(b.Buffers)) { Reserved.Remove(a.E); Release(MealStockClaim(a.E)); }
                    if (b.RawRollback != null) { Reserved.Remove(b.RawRollback.E); Release(MealStockClaim(b.RawRollback.E)); }
                    foreach (var order in b.Orders) Release(MealClaim(order));
                }
            }
        }
        float HobReturnBudget(HobBatch b, ref Vector3 from)
        {
            if (b.ReverseFinish)
                return HobRawDuration(b.Hobs[1], b.Targets[1])
                    + HobLeg(ref from, b.Buffers[1]) + HobLeg(ref from, b.Hobs[0]);
            return PlainHobOrder(b.Orders[0], b.Targets[0])
                ? HobNextPlateLeg(ref from, b.Hobs[0], b) : HobLeg(ref from, b.Hobs[0]);
        }
        bool HobCanCommit(HobBatch b) => !b.Canceled && !Time.IsPaused && b.Day == routeDay && b.Pause == routePause && HobDemandLive(b);
        bool AdoptHobOrder(HobBatch b)
        {
            // Once the second steak is in transit the pickup deadlines are committed.
            // Only keep an exactly matching pair in that case.
            bool fixedPair = b.Started[1] || b.SecondCommitted || b.Done[0];
            bool inHand = b.Items[1] != Entity.Null && MyHeld() == b.Items[1];
            var supply = HobSupply();
            foreach (var item in b.Items) supply.Remove(item);
            foreach (var group in ServiceMeals().GroupBy(o => o.Group))
            {
                MissingSteaks(group, supply, out var missing, out var orders);
                if (missing.Count < 2) continue;
                var from = b.Started[0] ? MyPos : HobStand(b.Hobs[0]);
                float trip = (inHand ? 0f : HobLeg(ref from, b.Buffers[1])) + HobLeg(ref from, b.Hobs[1]) + HobLeg(ref from, b.Hobs[0]);
                        if (PlainHobOrder(b.Orders[0], b.Targets[0]))
                        {
                            var clean = Appls.Where(a => a.IsProvider && a.Prov.ProvidedItem == 793377380
                                && a.Prov.HasAvailableItems() && LivePlateSource(a) && !OnFire(a.E) && Reachable(a) && !Reserved.Contains(a.E)).OrderBy(a => CookWalkSteps(a)).FirstOrDefault();
                            var back = from;
                            trip += clean == null ? float.PositiveInfinity : HobLeg(ref back, clean) + HobLeg(ref back, b.Hobs[0]);
                        }
                bool hot = b.Started[0] && !b.Done[0];
                if (hot && HeldBy(b.Hobs[0].E) != b.Items[0]) return false;
                var first = missing.Select(t => fixedPair ? (t == b.Targets[0] ? 1f : -1f)
                    : hot ? HobRemaining(b.Hobs[0], t) : HobRawDuration(b.Hobs[0], t)).ToList();
                var second = missing.Select(t => fixedPair ? (t == b.Targets[1] ? 1f : -1f)
                    : HobRawDuration(b.Hobs[1], t)).ToList();
                if (!HobReplan.Pick(first, second, trip, b.Gap, out int i, out int j, out bool safe)) continue;
                if (inHand && !fixedPair && !safe) continue;
                b.Stock = false;
                // A changed target is a different executed action; do not label the proposal with its outcome.
                if (!fixedPair || b.Orders.Count < 2 || b.Targets[0] != missing[i] || b.Targets[1] != missing[j]
                    || MealVariant(b.Orders[0]) != MealVariant(orders[i])
                    || MealVariant(b.Orders[1]) != MealVariant(orders[j])) b.Features = null;
                b.Orders = new List<Order> { orders[i], orders[j] };
                b.Targets = new[] { missing[i], missing[j] };
                // Keep interrupted stock time out of full table trials.
                b.Context = (fixedPair ? "committed:" : hot ? "hot:" : "staged:") + string.Join(",", b.Targets)
                    + b.Context.Substring(b.Context.IndexOf(':', "stock:".Length));
                if (!fixedPair) b.Parallel = inHand || hobPolicy.ChooseParallel(b.Context, safe, true);
                if (!fixedPair) b.Seconds = 0;
                SampleHobWait(b);
                hobLast = "adopt " + (b.Parallel ? "parallel " : "serial ") + b.Context;
                Log("HOBS " + hobLast);
                return true;
            }
            return false;
        }

        bool HobDemandLive(HobBatch b)
        {
            if (b.Stock) return PendingOrders().Count == 0 || AdoptHobOrder(b);
            return HobService.DemandLive(b.Orders, OpenMeals(), b.HandedOff, SameMealOrder);
        }
        bool HobStageBefore(int stage, int target)
        {
            var seen = new HashSet<int>();
            while (seen.Add(stage) && Data.TryGet<Item>(stage, out var item) && item.DerivedProcesses != null)
            {
                var next = item.DerivedProcesses.FirstOrDefault(p => p.Process.ID == MeatDecision.CookProcess && !p.IsBad);
                if (next.Result == null) return false;
                stage = next.Result.ID;
                if (stage == target) return true;
            }
            return false;
        }
        float HobRawDuration(Appl hob, int target)
        {
            int id = MeatDecision.Raw; float seconds = 0; var seen = new HashSet<int>();
            while (id != target && seen.Add(id))
            {
                if (!Data.TryGet<Item>(id, out var item) || item.DerivedProcesses == null) return -1;
                var p = item.DerivedProcesses.FirstOrDefault(x => x.Process.ID == MeatDecision.CookProcess && !x.IsBad);
                if (p.Result == null) return -1;
                seconds += p.Duration / HobSpeed(hob); id = p.Result.ID;
            }
            return id == target ? seconds : -1;
        }
        // Use only half of the requested stage's actual transition window. This
        // includes the burn transition for well done; never assume an unlimited hold.
        float HobStageTolerance(Appl hob, int target, bool wide = false)
        {
            float speed = HobSpeed(hob);
            if (speed <= 0 || !Data.TryGet<Item>(target, out var item) || item.DerivedProcesses == null) return 0;
            var next = item.DerivedProcesses.FirstOrDefault(p => p.Process.ID == MeatDecision.CookProcess);
            if (next.Result == null) return 0;
            float window = HeldIdOf(hob.E) == target ? AssemblyWindow(hob) : next.Duration / speed;
            window = Math.Max(0, window);
            // Wide routes may use the longer measured stage window while leaving
            // a full interaction margin; short stages retain their half-window.
            return wide ? Math.Max(window * .5f, window - 1.5f) : window * .5f;
        }
        bool HobPlateTripSafe(HobBatch b, int i, Appl plate, Appl pass, float extra = 0)
        {
            var from = MyPos;
            float approach = (plate == null ? 0 : HobLeg(ref from, plate)) + HobLeg(ref from, b.Hobs[i]);
            float remaining = HobRemaining(b.Hobs[i], b.Targets[i]);
            if (remaining < 0 || (plate != null && !HobPlating.FetchSafe(remaining, approach, HobSpeed(b.Hobs[i]), HobStageTolerance(b.Hobs[i], b.Targets[i], b.Wide))))
            {
                hobPlateSafety = "own deadline remaining=" + remaining.ToString("F2") + " approach=" + approach.ToString("F2");
                return false;
            }
            float trip = Math.Max(approach, remaining) + (b.Wide ? 0 : 1.5f) + HobLeg(ref from, pass) + extra;
            for (int j = 0; j < b.Hobs.Length; j++)
            {
                if (i == j || !b.Started[j] || b.Done[j]) continue;
                var back = from;
                float plateReturn = HobNextPlateLeg(ref back, b.Hobs[j], b);
                // Returning empty-handed can rescue the other cut at its target. Do not
                // require another plate detour when an owned empty landing is available.
                back = from;
                bool landing = HeldBy(b.Buffers[j].E) == Entity.Null && HobSpeed(b.Buffers[j]) == 0
                    && !OnFire(b.Buffers[j].E) && Reachable(b.Buffers[j]);
                float rescueReturn = landing && !b.Wide ? HobLeg(ref back, b.Hobs[j]) : float.PositiveInfinity;
                if (HeldBy(b.Hobs[j].E) != b.Items[j] || HobRemaining(b.Hobs[j], b.Targets[j]) < 0
                    || !HobPlating.ReturnSafe(HobRemaining(b.Hobs[j], b.Targets[j]) + HobStageTolerance(b.Hobs[j], b.Targets[j], b.Wide),
                        trip, plateReturn, rescueReturn))
                {
                    hobPlateSafety = "other portion=" + j + " remaining=" + HobRemaining(b.Hobs[j], b.Targets[j]).ToString("F2")
                        + " deliveryWait=" + trip.ToString("F2") + " nextPlateReturn=" + HobNextPlateLeg(ref from, b.Hobs[j], b).ToString("F2");
                    return false;
                }
            }
            return true;
        }
        float HobNextPlateLeg(ref Vector3 from, Appl hob, HobBatch b)
        {
            var origin = from;
            var clean = Appls.Where(a => a.IsProvider && a.Prov.ProvidedItem == 793377380
                && a.Prov.HasAvailableItems() && LivePlateSource(a) && !OnFire(a.E) && Reachable(a) && !Reserved.Contains(a.E))
                .OrderBy(a => Vector3.Distance(origin, a.Pos)).FirstOrDefault();
            clean = BatchHobPlate(b, hob, from, clean);
            return clean == null ? float.PositiveInfinity : HobLeg(ref from, clean) + HobLeg(ref from, hob);
        }
        Appl BatchHobPlate(HobBatch b, Appl hob, Vector3 origin, Appl fallback)
        {
            int index = Array.FindIndex(b.Hobs, a => a.E == hob.E);
            if (b.PreparePlates && index >= 0 && !OnFire(b.Buffers[index].E) && HeldIdOf(b.Buffers[index].E) == 793377380)
                return b.Buffers[index];
            return b.Buffers.Where(a => !OnFire(a.E) && HeldIdOf(a.E) == 793377380)
                .Concat(fallback == null ? Enumerable.Empty<Appl>() : new[] { fallback })
                .OrderBy(a => { var from = origin; return HobLeg(ref from, a) + HobLeg(ref from, hob); }).FirstOrDefault();
        }
        void TraceHobPlate(int i, string reason)
        {
            string message = "portion=" + i + " " + reason;
            if (message == hobPlateLast) return;
            hobPlateLast = message;
            Log("HOBS plating " + hobPlateLast);
        }
        bool SafeRawHobParking(Appl a)
            => a != null && !OnFire(a.E) && a.HasHolder && !a.IsProvider && !a.IsTable && IsStash(a)
                && HobSpeed(a) == 0 && !IsReturnCounter(a) && !IsServiceCounter(a) && !ServerBuffet(a)
                && !cfg.AllOutputCells.Contains(Nav.Cell(a.Pos)) && Reachable(a) && CookWalkSteps(a) >= 0
                && HeldBy(a.E) == Entity.Null && !ClaimedByOther(MealStockClaim(a.E));

        Appl HobPlateRollback(HobBatch b, bool raw = false)
        {
            bool carryingRaw = raw || ItemId(MyHeld()) == MeatDecision.Raw;
            if (carryingRaw && SafeRawHobParking(b.RawRollback)) return b.RawRollback;
            return Appls.Where(a => !OnFire(a.E) && a.HasHolder && !a.IsProvider && !a.IsTable && IsStash(a)
                && HobSpeed(a) == 0 && Reachable(a) && CookWalkSteps(a) >= 0 && !IsReturnCounter(a)
                && (!carryingRaw || SafeRawHobParking(a))
                && HeldBy(a.E) == Entity.Null && !ClaimedByOther(MealStockClaim(a.E))
                && ((!Reserved.Contains(a.E)
                    && !b.Buffers.Where((x, j) => !b.Done[j]).Any(x => x.E == a.E))
                    // The unstarted second portion may use its own empty interior buffer.
                    || (carryingRaw && b.Hobs.Length == 2 && !b.Started[1] && a.E == b.Buffers[1].E)))
                .OrderBy(a => CookWalkSteps(a)).FirstOrDefault();
        }

        // Rollback and rescue can carry raw even when the planned output buffer is a pass.
        IEnumerable<int> ParkHobItem(HobBatch b, int i)
        {
            var destination = b.Buffers[i];
            if (HeldBy(destination.E) != Entity.Null
                || (ItemId(MyHeld()) == MeatDecision.Raw && !SafeRawHobParking(destination)))
                destination = HobPlateRollback(b);
            if (destination == null) yield break;
            foreach (var step in PutOn(destination.E)) yield return step;
        }

        bool PlainHobOrder(Order order, int steak)
            => order.ItemId == -1034349623 && MealMatch.Same(
                MealMatch.Required(order.Comps, order.ExtraId, order.Sides), new[] { 793377380, steak });

        bool BroccoliHobOrder(Order order, int steak)
            => order.ItemId == -1034349623 && MealMatch.Same(
                MealMatch.Required(order.Comps, order.ExtraId, order.Sides),
                new[] { 793377380, steak, BroccoliPolicy.Serving });
        bool HobSteakPlate(HobBatch b, int i, Entity item)
            => MealMatches(b.Orders[i], item) || (BroccoliHobOrder(b.Orders[i], b.Targets[i])
                && ItemId(item) == b.Orders[i].ItemId
                && MealMatch.Same(FrozenComponents(item), new[] { 793377380, b.Targets[i] }));
        bool HobOtherHeat(HobBatch b, int i)
            => Appls.Any(a => a.E != b.Hobs[i].E && HobSpeed(a) > 0 && HeldBy(a.E) != Entity.Null
                && (HeldIdOf(a.E) == MeatDecision.Raw || MeatDecision.Steak(HeldIdOf(a.E))
                    || EntityManager.HasComponent<CItemUndergoingProcess>(HeldBy(a.E))));
        Appl HobBroccoliPot() => Appls.Where(a => HeldIdOf(a.E) == BroccoliPolicy.CookedPot
                && !OnFire(a.E) && Reachable(a) && !Reserved.Contains(a.E)
                && !PlatingBlocked(a.E) && !PlatingBusy(a.E)
                && !ClaimedByOther(MealStockClaim(a.E))
                && !ClaimedByOther(MealStockClaim(HeldBy(a.E)))
                && !agents.Any(ag => ag != cur && ag.Reserved.Contains(a.E)))
            .OrderBy(a => CookWalkSteps(a)).FirstOrDefault();

        bool HobPassAvailable(HobBatch b, int i, Appl a, bool owned = false)
            => !OnFire(a.E) && IsServiceCounter(a) && !IsReturnCounter(a) && Reachable(a)
                && (!ServerOnDuty() || WaiterCanReach(a)) && HeldBy(a.E) == Entity.Null
                && !ClaimedByOther(MealStockClaim(a.E))
                && (owned || !Reserved.Contains(a.E) || a.E == b.Buffers[i].E)
                && !b.Buffers.Where((x, j) => j != i && !b.Done[j]).Any(x => x.E == a.E);

        bool HobPassAvailableForHandoff(Appl a)
            => IsServiceCounter(a) && (!ServerOnDuty() || WaiterCanReach(a));
        bool HobPlateDestination(HobBatch b, int i, Appl a, bool owned = false)
            => !OnFire(a.E) && (HobPassAvailable(b, i, a, owned) || (a.E == b.Buffers[i].E
                && HeldBy(a.E) == Entity.Null && Reachable(a) && !IsReturnCounter(a)
                && !ClaimedByOther(MealStockClaim(a.E))));

        IEnumerable<int> PlateHobToPass(HobBatch b, int i)
        {
            if (OnFire(b.Hobs[i].E)) { TraceHobPlate(i, "skipped burning hob"); yield break; }
            if (i >= b.Orders.Count || b.Day != routeDay || b.Pause != routePause || Time.IsPaused) { TraceHobPlate(i, i >= b.Orders.Count ? "skipped no order" : b.Day != routeDay ? "skipped changed day" : b.Pause != routePause ? "skipped changed pause" : "skipped paused"); yield break; }
            var order = b.Orders[i];
            bool broccoli = BroccoliHobOrder(order, b.Targets[i]);
            if (!PlainHobOrder(order, b.Targets[i]) && !broccoli) { TraceHobPlate(i, "skipped unsupported recipe"); yield break; }
            // Plate the main before side work; another hot cut only defers the side.
            bool deferSide = broccoli && HobOtherHeat(b, i);
            bool ready = b.Plated.Contains(i);
            if (!ready && (!HobCanCommit(b) || !MealStillOpen(order) || HeldBy(b.Hobs[i].E) != b.Items[i])) { TraceHobPlate(i, !HobCanCommit(b) ? "skipped batch canceled or demand changed" : !MealStillOpen(order) ? "skipped order closed" : "skipped hob entity changed"); yield break; }
            if (MyHeld() != Entity.Null && ItemId(MyHeld()) != 793377380
                && !(ready && MyHeld() == b.Items[i] && HobSteakPlate(b, i, MyHeld()))) { TraceHobPlate(i, "skipped hands occupied"); yield break; }
            var plate = !ready && MyHeld() == Entity.Null ? BatchHobPlate(b, b.Hobs[i], MyPos, NearestHobPlate(b.Hobs[i])) : null;
            if (!ready && MyHeld() == Entity.Null && plate == null)
            { TraceHobPlate(i, "skipped no clean plate"); yield break; }
            var pass = Appls.Where(a => !deferSide && HobPassAvailable(b, i, a) && (ready || HobPlateTripSafe(b, i, plate, a)))
                .OrderBy(a => CookWalkSteps(a)).FirstOrDefault();
            if ((pass == null || ((b.PreparePlates || (b.Wide && CookWalkSteps(b.Buffers[i]) < CookWalkSteps(pass)))
                && b.Started.Where((active, j) => j != i && active && !b.Done[j]).Any()))
                && (HobPlateDestination(b, i, b.Buffers[i])
                    || (!ready && plate != null && plate.E == b.Buffers[i].E && HeldIdOf(plate.E) == 793377380))
                && (ready || HobPlateTripSafe(b, i, plate, b.Buffers[i]))) pass = b.Buffers[i];
            if (pass == null) { TraceHobPlate(i, "skipped no safe destination: " + hobPlateSafety); yield break; }
            bool reserved = Reserved.Contains(pass.E);
            Reserved.Add(pass.E); Claim(MealStockClaim(pass.E));
            try
            {
                if (!ready)
                {
                    if (MyHeld() == Entity.Null)
                    {

                        if (plate == null || !HobPlateTripSafe(b, i, plate, pass)) { TraceHobPlate(i, "skipped plate trip: " + hobPlateSafety); yield break; }
                        TraceHobPlate(i, "chosen plate=" + PlatingCell(plate) + " destination=" + PlatingCell(pass) + " remaining=" + HobRemaining(b.Hobs[i], b.Targets[i]).ToString("F2"));
                        var liveState = LiveLearningActive && !b.Wide && !b.LiveTimingCommitted.Contains(i) ? LiveKitchenState() : null;
                        if (liveState != null)
                        {
                            // A tight other-hob deadline makes prompt off-heat evacuation
                            // competitive. Otherwise loose buffering adds a needless trip.
                            bool otherActive = b.Started.Where((active, j) => j != i && active && !b.Done[j]).Any();
                            bool tight = otherActive && !HobPlateTripSafe(b, i, plate, pass, 2f);
                            var buffer = b.Buffers[i];
                            bool safeLoose = HeldBy(buffer.E) == Entity.Null && HobSpeed(buffer) == 0
                                && !OnFire(buffer.E) && Reachable(buffer)
                                && HobPlateTripSafe(b, i, null, buffer);
                            int mask = HobPlating.TimingMask(tight, safeLoose);
                            int action = LiveChoose(6, liveState, mask);
                            b.LiveTimingCommitted.Add(i);
                            if (action == 0)
                            {
                                b.LivePlatingPending[i] = liveState;
                                TraceHobPlate(i, "chosen safe loose alternative");
                                yield break;
                            }
                        }
                        foreach (var step in TakeFrom(plate.E, 793377380)) yield return step;
                        if (ItemId(MyHeld()) == 793377380)
                        {
                            if (liveState != null) LiveCredit(6, liveState, 3);
                            TraceHobPlate(i, "plate pickup confirmed hob=" + b.Hobs[i].E.Index);
                        }
                    }
                    if (ItemId(MyHeld()) != 793377380) { TraceHobPlate(i, "skipped plate pickup failed"); yield break; }
                    foreach (var step in CookGo(b.Hobs[i].E)) yield return step;
                    if (!R || !HobPlateTripSafe(b, i, null, pass)) { TraceHobPlate(i, !R ? "skipped hob path failed" : "skipped after approach: " + hobPlateSafety); yield break; }
                    float start = Now, limit = Math.Max(0, HobRemaining(b.Hobs[i], b.Targets[i])) + 4f;
                    while (HobCanCommit(b) && MealStillOpen(order) && HeldBy(b.Hobs[i].E) == b.Items[i]
                        && HobRemaining(b.Hobs[i], b.Targets[i]) > 0 && HobService.Waiting(Now - start, limit))
                        yield return 0;
                    if (!HobCanCommit(b) || !MealStillOpen(order) || HeldBy(b.Hobs[i].E) != b.Items[i]
                        || ItemId(b.Items[i]) != b.Targets[i]) { TraceHobPlate(i, !HobCanCommit(b) ? "skipped commit after wait" : !MealStillOpen(order) ? "skipped order closed after wait" : HeldBy(b.Hobs[i].E) != b.Items[i] ? "skipped hob entity after wait" : "skipped wrong stage after wait"); yield break; }
                    foreach (var step in RetryHobPlate(b.Hobs[i], b.Targets[i], order)) yield return step;
                    // A merge can leave the completed plate on the hob, or in hand.
                    var meal = HobSteakPlate(b, i, MyHeld()) ? MyHeld() : HeldBy(b.Hobs[i].E);
                    if (!HobSteakPlate(b, i, meal)) { TraceHobPlate(i, "skipped merge did not match order"); yield break; }
                    b.Items[i] = meal;
                    b.Plated.Add(i);
                    TraceHobPlate(i, "direct merge confirmed hob=" + b.Hobs[i].E.Index);
                }
                if (MyHeld() == Entity.Null && HeldBy(b.Hobs[i].E) == b.Items[i] && HobSteakPlate(b, i, b.Items[i]))
                    foreach (var step in TakeFrom(b.Hobs[i].E, order.ItemId)) yield return step;
                // Free hands for the next direct plate before side work or delivery.
                // DrainHob parks this exact plate in its owned interior buffer.
                if ((b.Wide || deferSide) && MyHeld() == b.Items[i] && (!MealMatches(order, MyHeld()) || !IsServiceCounter(pass))
                    && b.Started.Where((active,j) => j != i && active && !b.Done[j]).Any())
                { TraceHobPlate(i, "deferred side/delivery for remaining heat"); yield break; }
                if (broccoli && MyHeld() == b.Items[i] && !MealMatches(order, MyHeld()))
                {
                    var pot = HobBroccoliPot();
                    if (pot == null || HobOtherHeat(b, i) || !HobSteakPlate(b, i, MyHeld()))
                    { TraceHobPlate(i, "skipped side unavailable after merge"); yield break; }
                    foreach (var step in CookGo(pot.E)) yield return step;
                    if (!R || !HobCanCommit(b) || !MealStillOpen(order) || HobOtherHeat(b, i)
                        || HeldIdOf(pot.E) != BroccoliPolicy.CookedPot || OnFire(pot.E)) yield break;
                    foreach (var step in PortionBroccoli(pot.E)) yield return step;
                    if (!MealMatches(order, MyHeld())) { TraceHobPlate(i, "skipped side incomplete"); yield break; }
                    b.Items[i] = MyHeld();
                    TraceHobPlate(i, "broccoli complete confirmed");
                }
                if (MyHeld() != b.Items[i] || !MealMatches(order, MyHeld())) { TraceHobPlate(i, "skipped meal pickup failed"); yield break; }
                // Recheck after walking: never merge into another dish or claim an unobserved handoff.
                foreach (var step in CookGo(pass.E)) yield return step;
                if (!R || !HobPlateDestination(b, i, pass, true) || !MealStillOpen(order)) { TraceHobPlate(i, "skipped destination path or availability changed"); yield break; }
                var delivered = MyHeld();
                foreach (var step in Grab(pass.E)) yield return step;
                bool handedOff = MyHeld() == Entity.Null && HeldBy(pass.E) == delivered && MealMatches(order, delivered);
                if (!handedOff) { TraceHobPlate(i, "skipped handoff unverified"); yield break; }
                b.Done[i] = true;
                if (HobPassAvailableForHandoff(pass))
                {
                    b.HandedOff.Add(i);
                    b.Usable.Add(i);
                    RecordServiceWork("made", delivered, pass.E);
                }
                TraceHobPlate(i, b.HandedOff.Contains(i) ? "handed off" : "plated nearby fallback");
            }
            finally
            {
                if (!reserved || b.HandedOff.Contains(i)) { Reserved.Remove(pass.E); Release(MealStockClaim(pass.E)); }
            }
        }
        IEnumerable<int> DrainHob(HobBatch b, int i, bool allowOverlap = false)
        {
            var hob = b.Hobs[i];
            if (OnFire(hob.E)) { b.Canceled = true; b.Failed = true; yield break; }
            // Both finish orders may plate directly. Only tight competing deadlines
            // retain a learned safe loose-buffer alternative.
            if (!b.LivePlatingPending.ContainsKey(i))
                foreach (var step in PlateHobToPass(b, i)) yield return step;
            if (b.Done[i]) yield break;
            // Retry a plate already fetched or a successful merge whose pickup/handoff failed.
            // Keep the meal entity owned even if the merge replaced the steak on the hob.
            if (b.Plated.Contains(i) && HeldBy(hob.E) == b.Items[i] && MyHeld() == Entity.Null)
            {
                foreach (var step in TakeFrom(hob.E, b.Orders[i].ItemId)) yield return step;
                if (MyHeld() != b.Items[i]) yield break;
            }
            var held = HeldBy(hob.E);
            // Resume an interrupted pickup/parking operation without abandoning the held steak.
            if (MyHeld() == b.Items[i] && b.Items[i] != Entity.Null)
            {
                if (HeldBy(b.Buffers[i].E) != Entity.Null) yield break;
                foreach (var step in ParkHobItem(b, i)) yield return step;
                b.Done[i] = MyHeld() == Entity.Null && HeldBy(b.Buffers[i].E) == b.Items[i];
                CreditHobLoose(b, i);
                if (b.Done[i] && b.Plated.Contains(i) && IsServiceCounter(b.Buffers[i])
                    && (!ServerOnDuty() || WaiterCanReach(b.Buffers[i]))
                    && MealStillOpen(b.Orders[i]) && MealMatches(b.Orders[i], b.Items[i]))
                {
                    b.HandedOff.Add(i);
                    b.Usable.Add(i);
                    Reserved.Remove(b.Buffers[i].E); Release(MealStockClaim(b.Buffers[i].E));
                    RecordServiceWork("made", b.Items[i], b.Buffers[i].E);
                }
                yield break;
            }
            if (held != b.Items[i])
            {
                // Entity replacement is unproven production: cancel credit, but still rescue the live steak.
                b.Canceled = true;
                if (!MeatDecision.Steak(ItemId(held)) && ItemId(held) != MeatDecision.Raw) { b.Done[i] = true; yield break; }
            }
            if (MyHeld() != Entity.Null && MyHeld() != held)
            {
                var free = ItemId(MyHeld()) == 793377380 ? UrgentPlateParking(hob) : HobPlateRollback(b);
                if (free == null && ItemId(MyHeld()) == 793377380)
                    free = Appls.Where(a => a.IsProvider && a.Prov.ProvidedItem == 793377380
                        && !OnFire(a.E) && Reachable(a) && !IsReturnCounter(a) && !Reserved.Contains(a.E)
                        && !ClaimedByOther(MealStockClaim(a.E)))
                        .OrderBy(a => CookWalkSteps(a)).FirstOrDefault();
                if (free == null) yield break;
                foreach (var step in PutOn(free.E)) yield return step;
                if (MyHeld() != Entity.Null) yield break;
            }
            foreach (var step in CookGo(hob.E)) yield return step;
            if (!R) yield break;
            float waitAt = b.Seconds, rescueStart = Now;
            while (HeldBy(hob.E) != Entity.Null && HobRemaining(hob, b.Targets[i]) > 0)
            {
                bool wasStock = b.Stock;
                bool useful = b.Day == routeDay && b.Pause == routePause && !Time.IsPaused && HobUsefulStock(b, i);
                bool commit = HobCanCommit(b);
                if (!commit && !useful)
                    useful = HobReplan.FinishFirst(b.Day == routeDay && b.Pause == routePause && !Time.IsPaused,
                        HeldBy(hob.E) == b.Items[i], OpenMeals().Any(o =>
                            o.Comps != null && o.Comps.Contains(b.Targets[i])), true);
                if ((!commit && !useful) || b.Seconds - waitAt > HobRawDuration(hob, b.Targets[i]) + 2f
                    || Now - rescueStart > HobRawDuration(hob, b.Targets[i]) + 4f)
                { b.Canceled = true; break; }
                // Resume the second pickup next tick if demand changed during serial waiting.
                if (allowOverlap && wasStock && !b.Stock && b.Parallel && !b.Canceled) yield break;
                yield return 0;
            }
            held = HeldBy(hob.E);
            if (held == Entity.Null) { b.Canceled = true; b.Done[i] = true; yield break; }
            bool exact = ItemId(held) == b.Targets[i];
            // A canceled pair is not permission to evacuate raw onto the service pass.
            // Keep ownership and retry cooking; deadline/fire checks above remain in force.
            if (ItemId(held) == MeatDecision.Raw && (IsServiceCounter(b.Buffers[i]) || HobSpeed(b.Buffers[i]) > 0)
                && HobPlateRollback(b, true) == null) yield break;
            foreach (var step in Grab(hob.E)) yield return step;
            if (MyHeld() != held) yield break;
            b.Failed |= !exact && !b.Canceled;
            foreach (var step in ParkHobItem(b, i)) yield return step;
            b.Done[i] = MyHeld() == Entity.Null && HeldBy(b.Buffers[i].E) == held;
            CreditHobLoose(b, i);
        }
        void CreditHobLoose(HobBatch b, int i)
        {
            if (!b.Done[i] || b.Canceled || HeldIdOf(b.Buffers[i].E) != b.Targets[i]
                || !b.LivePlatingPending.TryGetValue(i, out var state)) return;
            b.LivePlatingPending.Remove(i);
            LiveCredit(6, state, 0);
        }
    }
}
