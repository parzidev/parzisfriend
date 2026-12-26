using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Entities;
using KitchenData;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        bool LearnsDishWork => IsServer || (cur != null && cur.Role == BotRole.Dishwasher && !IsFloorCleaner);
        readonly DishPolicy dishPolicy = new DishPolicy();
        readonly Dictionary<Entity, int> dishOwners = new Dictionary<Entity, int>();
        readonly HashSet<Entity> recoveredDishes = new HashSet<Entity>();
        readonly Dictionary<Entity, Entity> dishParking = new Dictionary<Entity, Entity>();
        readonly Dictionary<int, Entity> deferredDishTables = new Dictionary<int, Entity>();
        bool HasDeferredDishCollection => cur != null && deferredDishTables.ContainsKey(cur.Index);
        bool dishLoaded;
        readonly WasherBatchPolicy washerBatches = new WasherBatchPolicy();
        string WasherBatchPath => Path.Combine(TrainingRoot, "washer-batches-v1.bin");
        float washerBatchObservedAt, washerClock;
        void ObserveDishwasherBatches(float elapsed)
        {
            washerClock += elapsed;
            if (washerClock - washerBatchObservedAt < .25f) return;
            washerBatchObservedAt = washerClock;
            CreditMachines();
            foreach (var washer in Appls.Where(a => a.Id == -823922901))
            {
                if (!EntityManager.Exists(washer.E) || !EntityManager.HasComponent<Kitchen.CItemProvider>(washer.E)) continue;
                // Global observation runs outside an agent context. Do not consult its navigation cache.
                DishwasherStock(washer, out int ready, out int demand, false);
                ObserveWash(.25f, ready, demand);
                break;
            }
        }
        string DishPath => Path.Combine(TrainingRoot, "dish-learning-v1.bin");
        void StartDishLearningDay()
        {
            if (!dishLoaded) { dishPolicy.Load(DishPath); washerBatches.Net.Load(WasherBatchPath); dishLoaded = true; }
            washerClock = 0; washerBatchObservedAt = -1;
            washEpisodes.Clear(); ResetManners();
            washerBatches.Net.StartDay();
            dishDisplayAction = cycleFloorDisplayAction = null;
            cycleFloorDisplayReward = cycleFloorReasonAt = 0;
            cycleFloorUpdates = cycleFloorCleaned = cycleFloorInterrupted = 0;
            cycleFloorLast = "not-started"; cycleFloorSkipLast = "none";
            dishRouteRetry.Clear(); cleaningOutcomes.Clear();
            sinkChoices.Clear(); machineLoads.Clear();
            dishPolicy.Reset(); washerBatches.Reset(); dishOwners.Clear(); recoveredDishes.Clear(); dishParking.Clear(); deferredDishTables.Clear();
        }
        void SaveDishLearning(bool terminal)
        {
            SaveManners(); SaveMethods();
            if (terminal) dishPolicy.Reset(); // A day boundary alone is not evidence of failure.
            if (dishPolicy.Dirty) dishPolicy.Save(DishPath);
            if (washerBatches.Net.Dirty) washerBatches.Net.Save(WasherBatchPath);
            if (terminal) washerBatches.Reset();
        }
        string dishDisplayAction, cycleFloorDisplayAction;
        float cycleFloorDisplayReward;
        int cycleFloorUpdates, cycleFloorCleaned, cycleFloorInterrupted;
        string cycleFloorLast = "not-started";
        string DishLearningDump() => dishPolicy.Dump() + $"WASHER_BATCH updates={washerBatches.Net.Updates} events={washerBatches.Net.Events}\n" + "Cycle floor: updates=" + cycleFloorUpdates
            + " cleaned=" + cycleFloorCleaned + " interrupted=" + cycleFloorInterrupted + " last=" + cycleFloorLast + " skip=" + cycleFloorSkipLast + "\n";
        void ObserveCycleFloor(string state, string action, bool cleaned, bool interrupted, bool messRemains,
            bool toolReturned, double seconds, string interruptReason)
        {
            float reward = DishPolicy.FloorReward(cleaned, interrupted, action == "wait", messRemains, toolReturned, seconds);
            dishPolicy.Complete(state, action, reward);
            cycleFloorDisplayAction = action;
            cycleFloorDisplayReward = reward;
            cycleFloorUpdates++;
            if (cleaned) cycleFloorCleaned++;
            if (interrupted) cycleFloorInterrupted++;
            cycleFloorLast = action + " reason=" + (cleaned ? "mess-removed" : interrupted ? interruptReason : action == "wait" ? "wait-observed" : "clean-failed")
                + " toolReturned=" + toolReturned + " reward=" + reward.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
            Log("DISH cycle-floor " + cycleFloorLast + " updates=" + cycleFloorUpdates);
        }
        int DishFreeCapacity() => Appls.Where(a => CanWashAt(a, 1517992271))
            .Sum(a => BulkWasher(a) ? Math.Max(0, a.Prov.Maximum - a.Prov.Available) : 1);
        // Upgraded machines and sinks are compared by their real speed.
        float DishCycle(Appl a, int dirty)
        {
            if (EntityManager.HasComponent<Kitchen.CTakesDuration>(a.E))
            {
                float total = EntityManager.GetComponentData<Kitchen.CTakesDuration>(a.E).Total;
                if (total > 0) return total;
            }
            if (GameData.Main.ProcessesView.GetRelevantProcess(dirty, a.Id, out var pair) && Data.TryGet<Item>(dirty, out var item) && item.DerivedProcesses != null)
                foreach (var p in item.DerivedProcesses)
                    if (p.Process != null && !p.IsBad && a.Def != null && a.Def.Processes != null && a.Def.Processes.Any(x => x.Process != null && x.Process.ID == p.Process.ID && x.Speed > 0))
                        return p.Duration / StationSpeed(a, p.Process.ID);
            return 5f;
        }
        bool DishDefer(Appl washer)
        {
            if (washer.Id == -823922901) return !WasherReady(washer);
            // Deferring commits to useful work, rather than polling this same sink again.
            var table = WaiterRank(Appls.Where(a => a.IsTable && DishAvailable(a)
                && LiveDishSource(a.E) && DishDestination(a))
                .OrderBy(a => (a.Pos - MyPos).sqrMagnitude)).FirstOrDefault();
            var actions = DishPolicy.FinishActions(table != null);
            string action = DishDecision("finish", actions);
            Log("DISH finish sink=" + washer.E.Index + " action=" + action
                + " nextTable=" + (table == null ? -1 : table.E.Index) + " state=" + DishState("finish"));
            if (action != "defer") return false;
            deferredDishTables[cur.Index] = table.E;
            R = true;
            return true;
        }
        string DishState(string phase)
        {
            int tables = Appls.Where(a => a.IsTable && LiveDishSource(a.E)).Sum(DishesOnTable);
            int sinks = Appls.Count(a => a.IsSink && dirtyIds.Contains(a.HeldId));
            return phase + ":" + Math.Min(2, tables) + ":" + Math.Min(2, sinks) + ":"
                + (waitingAtDoor > 0 ? 1 : 0) + ":" + (OpenMeals().Count > 0 ? 1 : 0) + ":" + (PlatesUrgent() ? 1 : 0) + ":capacity" + Math.Min(4, DishFreeCapacity());
        }
        string DishDecision(string phase, string[] actions)
        {
            string state = DishState(phase);
            string action = dishPolicy.Choose(state, actions, dutyRandom.NextDouble(), dutyRandom.NextDouble());
            if (action != null) { dishPolicy.Begin(cur.Index, state, action, Now); dishDisplayAction = phase + ": " + action; }
            return action;
        }
        void DishCollected(Appl source, int before)
        {
            if (!LearnsDishWork || !dirtyIds.Contains(ItemId(MyHeld()))) return;
            recoveredDishes.Remove(MyHeld());
            dishOwners[MyHeld()] = cur.Index;
            if (source.IsTable && TableDishCount(source) < before
                && cleaningOutcomes.TryGetValue(cur.Index, out var collectedOutcome)) collectedOutcome.Collected++;
            if (source.IsTable && TableDishCount(source) < before && TableDishCount(source) == 0
                && Appls.Where(a => a.IsTable && DishTableSet(a) == DishTableSet(source))
                    .All(a => HeldBy(a.E) == Entity.Null))
            {
                if (cleaningOutcomes.TryGetValue(cur.Index, out var outcome)) outcome.Freed++;
                dishPolicy.Observe(cur.Index, waitingAtDoor > 0 ? 1f : .65f, Now);
                Log("DISH table-freed table=" + source.E.Index + " plate=" + MyHeld().Index
                    + " updates=" + dishPolicy.Updates);
            }
        }
        sealed class WashChoice { internal int Owner; internal string State, Action, Context, Way; internal float At, Paused, Hands; }
        readonly Dictionary<Entity, WashChoice> sinkChoices = new Dictionary<Entity, WashChoice>();
        readonly Dictionary<Entity, List<WashChoice>> machineLoads = new Dictionary<Entity, List<WashChoice>>();
        float HandsBusy(WashChoice c) => Now - c.At - (pausedTotal - c.Paused);
        // What a station cost: the seconds it kept the worker busy, or until the plate was clean while plates are short.
        void WashMeasured(WashChoice c, float hands)
        {
            if (c.Context == null) return;
            Methods().Observe(c.Context, c.Way, c.Context == "wash:short" ? HandsBusy(c) : hands, true); SaveMethods();
            Log("DISH measured " + string.Join("; ", Methods().Lines(c.Context)));
        }
        // A machine swallows the plates and finishes alone, so its result is read from the machine itself.
        void CreditMachines()
        {
            foreach (var washer in machineLoads.Keys.ToList())
            {
                if (EntityManager.Exists(washer) && LiveProviderCount(washer) > 0 && !CleanIds().Contains(LiveProviderItem(washer))) continue;
                if (EntityManager.Exists(washer) && LiveProviderCount(washer) > 0)
                {
                    foreach (var c in machineLoads[washer])
                    {
                        dishPolicy.Observe(c.Owner, .8f, Now);
                        dishPolicy.Complete(c.State, c.Action, DishPolicy.WashReward(c.Hands));
                        WashMeasured(c, c.Hands);
                    }
                    Log("DISH machine finished plates=" + machineLoads[washer].Count + " hands=" + machineLoads[washer].Average(c => c.Hands).ToString("F1") + "s each");
                }
                machineLoads.Remove(washer);
            }
        }
        void DishRecovered(Entity plate)
        {
            if (sinkChoices.TryGetValue(plate, out var wash))
            {
                sinkChoices.Remove(plate);
                if (CleanIds().Contains(ItemId(plate)))
                {
                    dishPolicy.Complete(wash.State, wash.Action, DishPolicy.WashReward(HandsBusy(wash)));
                    WashMeasured(wash, HandsBusy(wash));
                    Log("DISH sink finished hands=" + HandsBusy(wash).ToString("F1") + "s");
                }
            }
            if (plate == Entity.Null || !CleanIds().Contains(ItemId(plate))
                || !dishOwners.TryGetValue(plate, out var owner) || !recoveredDishes.Add(plate)) return;
            dishPolicy.Observe(owner, .8f, Now);
            Log("DISH recovered plate=" + plate.Index + " owner=" + owner + " updates=" + dishPolicy.Updates);
            dishParking.Remove(plate);
        }
        bool WashesHere(Appl a, int dirty) => a.HasHolder && a.Def != null
            && GameData.Main.ProcessesView.GetRelevantProcess(dirty, a.Id, out var pair) && !pair.IsBad;
        bool DishSpareCounter(Appl a)
        {
            if (a.Id != -1248669347) return false; // Ordinary Countertop, including its manual processes.
            bool workNeeded = CookOnDuty() && (PendingOrders().Count > 0 || cfg.Make.Count > 0
                || agents.Any(bot => !bot.RemoveMe && bot.Spec.Make.Count > 0));
            if (!workNeeded) return true;
            // Keep a usable cooking surface when live food preparation needs it.
            return Appls.Any(other => other.E != a.E && IsStash(other) && other.Held == Entity.Null
                && !Reserved.Contains(other.E) && !ClaimedByOther(MealStockClaim(other.E))
                && !ClaimedByOther("wash:" + other.E.Index) && !ClaimedByOther("clean:" + other.E.Index)
                && !IsServiceCounter(other) && !IsReturnCounter(other)
                && !cfg.AllOutputCells.Contains(Nav.Cell(other.Pos)) && Reachable(other));
        }
        bool DishBuffer(Appl a, int dirty, Entity plate) => dirty == 1517992271
            && (IsRackAppl(a) || (IsStash(a) && a.Held == Entity.Null
                && !cfg.AllOutputCells.Contains(Nav.Cell(a.Pos))
                && (DishSpareCounter(a) || cfg.Stash.Contains(Nav.Cell(a.Pos)) || a.Def == null || a.Def.Processes == null || a.Def.Processes.Count == 0)))
            && (a.Id != -1248669347 || DishSpareCounter(a))
            && !a.IsTable && !a.IsSink && !IsServiceCounter(a) && !IsReturnCounter(a)
            && !ServerBuffet(a) && !ClaimedByOther(MealStockClaim(a.E))
            && DishAvailable(a) && RackHasRoom(a) && !dishParking.ContainsKey(plate);
        bool DishCanPark(Appl source)
        {
            int id = source.HeldId == 0 ? 1517992271 : source.HeldId;
            if (DishNeedsClearing(id) && CanClearPlateRemains()) id = 1517992271;
            return Appls.Any(a => a.E != source.E && DishBuffer(a, id, source.Held));
        }
        readonly Dictionary<Entity, float> dishRouteRetry = new Dictionary<Entity, float>();
        void PlateWayEnds(bool done)
        { if (cur != null && wayTrials.TryGetValue(cur.Index, out var trial)) { wayTrials.Remove(cur.Index); EndWay(trial, done); } }
        IEnumerable<int> LearnedDishGo(Appl target)
        {
            float began = Now, paused = pausedTotal, unclear = -1;
            while (true)
            {
                var visited = new HashSet<UnityEngine.Vector2Int> { Nav.Cell(MyPos) };
                float progressed = Now, look = 0; bool stuck = false;
                foreach (var step in Go(target.E))
                {
                    if (visited.Add(Nav.Cell(MyPos))) progressed = Now;
                    if (Now - progressed > 1f && Now >= look) { look = Now + .25f; if (Now - progressed > 3f || InTheWay(target, out _) != null) { stuck = true; break; } }
                    yield return step;
                }
                body.MoveWorld = UnityEngine.Vector2.zero;
                bool empty = MyHeld() == Entity.Null;   // without a plate the trip itself is all there is to judge
                if (!stuck && R) { if (empty) PlateWayEnds(true); yield break; }
                R = false; if (Now - began - (pausedTotal - paused) > 20f) yield break;
                var other = InTheWay(target, out var open);
                if (other == null)
                {
                    // Shut for a moment by a guest or somebody passing: look again before giving the station up.
                    if (unclear < 0) unclear = Now;
                    if (open == null || Now - unclear > 3f) yield break;
                    foreach (var step in Pause(.25f)) yield return step;
                    R = false; continue;
                }
                // One question per trip: its answer is only judged once the plate is where it belongs.
                if (!wayTrials.TryGetValue(cur.Index, out var trial)) wayTrials[cur.Index] = trial = BeginWay(other, "washer", MyHeld() != Entity.Null);
                trial.Other = other;
                if (trial.Way == "other") yield break;
                foreach (var step in SettleAisle(target, trial)) yield return step;
                if (!R) { if (empty) PlateWayEnds(false); yield break; }
            }
        }
        bool DishRouteReady(Appl a) => !LiveLearningActive || !dishRouteRetry.TryGetValue(a.E, out var until) || Now >= until;
        void DishRouteResult(Appl a, float started, bool success)
        {
            if (!LiveLearningActive) return;
            if (success) dishRouteRetry.Remove(a.E);
            else dishRouteRetry[a.E] = Now + Math.Max(.25f, Now - started);
        }
        bool DishWorkReady() => Appls.Any(a => DishAvailable(a) && DishRouteReady(a)
            && ((BulkWasher(a) && a.Prov.Available > 0 && dirtyIds.Contains(a.Prov.ProvidedItem)
                && WasherReady(a))
                || (a.IsSink && dirtyIds.Contains(a.HeldId)
                    && (!GameData.Main.ProcessesView.GetRelevantProcess(a.HeldId, a.Id, out var pair) || (!pair.IsBad && !pair.IsAutomatic)))));
        IEnumerable<int> LearnedDishDeposit(Entity source, int dirty, HashSet<Entity> only = null)
        {
            var plate = MyHeld();
            var choices = WaiterRank(Appls.Where(a => DishRouteReady(a)).Where(a => only != null
                    ? only.Contains(a.E) && CanWashAt(a, dirty)
                    : CanWashAt(a, dirty) || (a.E != source && DishBuffer(a, dirty, plate)))
                .OrderBy(a => (a.Pos - MyPos).sqrMagnitude)).ToList();
            // Someone standing in the aisle for a moment does not make the machine disappear.
            Appl blocked = only != null || choices.Any(BulkWasher) ? null : Appls.FirstOrDefault(a => BulkWasher(a) && CanWashAt(a, dirty) && DishRouteReady(a)
                && nav.Path(MyPos, new HashSet<UnityEngine.Vector2Int>(nav.StandingCells(a.Pos)), occupiedSeats) != null);
            if (blocked != null) choices.Add(blocked);
            // Among free counters, take the one that costs the team least by experience.
            var counters = choices.Where(a => !CanWashAt(a, dirty)).GroupBy(a => SpotKey(a.Pos)).ToDictionary(g => g.Key, g => g.First());
            string spot = Manners().Choose(counters.ToDictionary(p => p.Key, p => (p.Value.Pos - MyPos).magnitude / 2f), dutyRandom.NextDouble(), dutyRandom.NextDouble());
            if (spot != null) choices.RemoveAll(a => counters.ContainsValue(a) && a != counters[spot]);
            // A station in use for a moment can also be waited for with the plate in hand.
            var busyStation = choices.Any(a => CanWashAt(a, dirty)) ? null : Appls.Where(a => a.IsSink && Reachable(a) && !BulkWasher(a) && WashesHere(a, dirty))
                .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
            var groups = choices.GroupBy(a => (CanWashAt(a, dirty) ? "processor:" : "buffer:") + a.Id).ToList();
            if (groups.Count == 0 && busyStation == null) { R=false; yield break; }
            // Evaluate only live, reachable collection sources; another washer's load
            // cannot fill this machine. Distances are time estimates, not rewards.
            var supplies = Appls.Where(a => !BulkWasher(a) && !a.IsSink && !a.IsBin
                && DishAvailable(a) && DishRouteReady(a) && LiveDishSource(a.E)
                && (!a.IsTable || DishDestination(a))
                && (a.HeldId == 0 || dirtyIds.Contains(a.HeldId))).ToList();
            int reachableDirty = supplies.Sum(a => a.IsTable ? DishesOnTable(a)
                : Math.Max(1, LiveProviderCount(a.E)));
            DishwasherStock(choices.Count > 0 ? choices[0] : busyStation, out int clean, out int demand);
            int incoming = Math.Min(4, demand + Appls.Count(a => a.IsTable && a.HeldId != 0 && !dirtyIds.Contains(a.HeldId)));
            var tables = Appls.Where(a => a.IsTable).ToList();
            var initial = new Dictionary<string, float>();
            var contexts = new List<string>();
            foreach (var group in groups)
            {
                var station = group.First();
                bool batch = BulkWasher(station);
                int loaded = batch ? LiveProviderCount(station.E) : 0;
                int capacity = batch ? station.Prov.Maximum : 1;
                float travel = (station.Pos - MyPos).magnitude / 2f + (blocked != null && station == blocked ? Manners().WaitSeconds : 0);
                float collect = supplies.Count > 0 ? supplies.Average(a => (a.Pos - station.Pos).magnitude) + .5f
                    : incoming > 0 && tables.Count > 0 ? tables.Average(a => (a.Pos - station.Pos).magnitude) + .5f : 0;
                float estimate = CanWashAt(station, dirty)
                    ? DishPolicy.StationPrior(batch, loaded, capacity, reachableDirty, clean, demand,
                        travel, collect, DishCycle(station, dirty), incoming) : .1f / (1 + travel + Manners().ParkCost(SpotKey(station.Pos)));
                initial[group.Key] = estimate;
                contexts.Add(group.Key + ":" + Math.Min(4, loaded) + "/" + Math.Min(4, capacity)
                    + ":t" + Math.Min(4, (int)(travel / 2)) + ":c" + Math.Min(4, (int)(collect / 2)));
                Log("DISH option action=" + group.Key + " load=" + loaded + "/" + capacity
                    + " reachableDirty=" + reachableDirty + " incoming=" + incoming + " clean=" + clean + " demand=" + demand
                    + " travelEstimate=" + travel.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
                    + " prior=" + estimate.ToString("F3", System.Globalization.CultureInfo.InvariantCulture));
            }
            if (busyStation != null)
            {
                initial["wait"] = .1f / (1 + Manners().WaitSeconds);
                contexts.Add("wait");
                Log("DISH option action=wait expected=" + Manners().WaitSeconds.ToString("F1") + "s prior=" + initial["wait"].ToString("F3") + " parkSpot=" + (spot ?? "none"));
            }
            string state = DishState("deposit") + ":dirty" + Math.Min(4, reachableDirty)
                + ":in" + incoming + ":stock" + Math.Min(4, clean) + ":demand" + Math.Min(4, demand)
                + ":" + string.Join(";", contexts.OrderBy(x => x));
            // Sink or machine is one question everywhere; asked per distance and load it would be new every time and never learned.
            var stations = groups.Where(g => CanWashAt(g.First(), dirty)).ToList(); string action, washContext = null, washWay = null;
            if (stations.Count > 0)
            {
                washContext = clean == 0 || clean < demand ? "wash:short" : "wash:enough";
                var ways = stations.Select(g => BulkWasher(g.First()) ? "machine" + (g.First().Id == -823922901 ? "" : g.First().Id.ToString()) : "sink" + (g.First().Id == -266993023 ? "" : g.First().Id.ToString())).ToList();
                int pick = Methods().Choose(washContext, ways, stations.Select(g => DishPolicy.PriorSeconds(initial[g.Key])).ToList(), .5);
                action = stations[pick].Key; washWay = ways[pick];
                Log("DISH learned " + washContext + " -> " + washWay + " " + string.Join("; ", Methods().Lines(washContext)));
            }
            else action = dishPolicy.Choose(state, initial.Keys.ToArray(), initial,
                dutyRandom.NextDouble(), dutyRandom.NextDouble());
            dishPolicy.Begin(cur.Index, state, action, Now);
            dishDisplayAction = "deposit: " + action;
            Log("DISH choice action=" + action + " state=" + state);
            var wash = new WashChoice { Owner = cur.Index, State = state, Action = action, At = Now, Paused = pausedTotal, Context = washContext, Way = washWay };
            if (action == "wait")
            {
                float waitFrom = Now; bool freed = false;
                while (Now - waitFrom < 8f && MyHeld() == plate && !freed)
                {
                    Status = "Waiting for the sink";
                    foreach (var step in IdleServiceStep()) yield return step;
                    foreach (var step in Pause(.15f)) yield return step;
                    Snapshot(); var again = AppOf(busyStation.E); freed = again != null && CanWashAt(again, dirty);
                }
                Manners().Waited(Now - waitFrom);
                Log("DISH waited=" + (Now - waitFrom).ToString("F1") + "s free=" + freed);
                if (!freed) dishPolicy.Observe(cur.Index, -.2f, Now);
                // Still holding the plate: the main loop chooses again with what is free now.
                R = false; yield break;
            }
            var target = groups.FirstOrDefault(g => g.Key == action)?.FirstOrDefault();
            R = false;
            if (target == null) { dishPolicy.Observe(cur.Index, -.5f, Now); yield break; }
            bool processor = CanWashAt(target, dirty);
            string key = "wash:" + target.E.Index;
            Claim(key);
            try
            {
                float routeStarted = Now;
                if (LiveLearningActive)
                { foreach (var step in LearnedDishGo(target)) yield return step; }
                else if (only != null)
                { foreach (var step in Go(target.E, 3f)) yield return step; }
                else
                { foreach (var step in WaiterGo(target)) yield return step; }
                DishRouteResult(target, routeStarted, R);
                Snapshot();
                var live = AppOf(target.E);
                if (!R || live == null || MyHeld() != plate || !(processor ? CanWashAt(live, dirty) : DishBuffer(live, dirty, plate)))
                { R = false; dishPolicy.Observe(cur.Index, -.5f, Now); yield break; }
                int beforeLoad = live.Id == -823922901 ? LiveProviderCount(target.E) : -1;
                foreach (var step in Grab(target.E)) yield return step;
                R = MyHeld() == Entity.Null;
                if (beforeLoad >= 0)
                {
                    int loaded = LiveProviderCount(target.E);
                    R = R && loaded > beforeLoad && LiveProviderItem(target.E) == dirty;
                    Log($"DISH deposit washer={target.E.Index} load={beforeLoad}->{loaded} accepted={R}");
                }
                if (!R) { dishPolicy.Observe(cur.Index, -.5f, Now); yield break; }
                // Credit the bot that chose the station, including plates collected by trays.
                dishOwners[plate] = cur.Index;
                recoveredDishes.Remove(plate);
                dishParking[plate] = target.E;
                if (processor) dishPolicy.Withdraw(cur.Index, state, action);   // from here on WashReward decides
                if (processor && BulkWasher(target))
                {
                    if (!machineLoads.TryGetValue(target.E, out var load)) machineLoads[target.E] = load = new List<WashChoice>();
                    wash.Hands = HandsBusy(wash) + 2f / Math.Max(1, target.Prov.Maximum); load.Add(wash);   // plus its share of pressing start
                }
                else if (processor) sinkChoices[plate] = wash;
                if (!processor) parkedPlates[plate] = new ParkedPlate { Holder = target.E, Counter = SpotKey(target.Pos), State = state, Action = action };
                Snapshot();
                live = AppOf(target.E);
                if (live == null) { R = false; yield break; }
                Log("DISH deposited plate=" + plate.Index + " target=" + target.E.Index + " action=" + action);
                // Depositing earns no completion reward. Work/defer is a learned decision.
                // Judged by the time until the plate was done with, whichever station it ended up in.
                if (!processor || BulkWasher(live)) PlateWayEnds(processor);
                if (!processor) yield break;
                bool automatic = !BulkWasher(live) && GameData.Main.ProcessesView.GetRelevantProcess(dirty, live.Id, out var pair) && pair.IsAutomatic;
                if (automatic) yield break;
                if (DishDefer(live)) yield break;
                foreach (var step in FinishWasher(live, dirty, false)) yield return step;
                PlateWayEnds(R);
                if (!R) dishPolicy.Observe(cur.Index, -.4f, Now);
            }
            finally { Release(key); }
        }
    }
}
