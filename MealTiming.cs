using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        float mealTimingObservedAt;
        MealSignal mealSignal;
        Entity signalGroup;
        void SignalMeal(Entity group, MealSignal.Phase phase, int ready = 0)
        {
            if (!historyDay || !EntityManager.HasComponent<CWaitingForItem>(group)) return;
            var seats = EntityManager.GetBuffer<CWaitingForItem>(group);
            int needed = 0, served = 0;
            for (int i = 0; i < seats.Length; i++)
            {
                if (seats[i].ItemID == TacoPrep.Individual) return;
                needed++;
                if (seats[i].Satisfied) served++;
            }
            if (needed < 2) return;
            signalGroup = group;
            mealSignal = new MealSignal(phase, System.Math.Min(needed, served + ready), needed,
                served, UnityEngine.Time.unscaledTime);
        }

        readonly TrainingNet mealTiming = new TrainingNet();
        readonly System.Random mealDecisionRandom = new System.Random();
        readonly Dictionary<Entity, MealTimingTurn> mealTimingTurns = new Dictionary<Entity, MealTimingTurn>();
        readonly Dictionary<int, Entity> heldMealGroups = new Dictionary<int, Entity>();
        string MealTimingPath => Path.Combine(TrainingRoot, "rookie-meal-timing-v1.bin");
        sealed class MealTimingTurn
        {
            public float At;
            public float InitialPatience = -1, LastPatience = 1;
            public readonly Dictionary<int, MealTimingDecision> ByReady = new Dictionary<int, MealTimingDecision>();
            public readonly List<MealTimingDecision> Decisions = new List<MealTimingDecision>();
            public float[] State;
            public int Action;
            public bool Started, Incomplete, Sample, ReleaseCommitted, ReleaseForced;
            public int InitialSeats;
            public string LastDecision;
            public MealTimingDecision AuthorizedRelease;
        }
        sealed class MealTimingDecision
        {
            public float[] State;
            public int Action;
            public bool Executed;
        }
        // One physical item may satisfy exactly one seat, including distinct variants.
        bool ReachableMealPass(Appl a) => IsServiceCounter(a) && !IsReturnCounter(a)
            && HasInteractionPosition(a.E) && ServerPath(a, false) != null;

        int ReadyTableMeals(List<Order> orders)
        {
            var stock = new HashSet<Entity>(Appls.Where(a => a.HasHolder && !a.IsTable && !ServerBuffet(a)
                && HasInteractionPosition(a.E) && ServerPath(a, false) != null)
                .Select(a => HeldBy(a.E)).Where(e => e != Entity.Null && (orders.Count == 0 || ReadyStockForGroup(e, orders[0].Group))));
            if (MyHeld() != Entity.Null) stock.Add(MyHeld());
            if (orders.Count > 0)
                foreach (var agent in agents.Where(a => !a.RemoveMe && (a.Role == BotRole.Server || a.Role == BotRole.Dishwasher) && a.Me != Entity.Null))
                    if (heldMealGroups.TryGetValue(agent.Index, out var target) && target == orders[0].Group)
                    {
                        var held = HeldBy(agent.Me);
                        if (held != Entity.Null) stock.Add(held);
                    }
            return PortionsReady(orders, MealTimingPolicy.Ready(orders, stock, MealMatches), some => MealTimingPolicy.Ready(some, stock, MealMatches));
        }
        bool HoldTableMeal(Order order)
        {
            if (ReliefServing) return !MealInProgress(order.Group)
                && ReadyTableMeals(OpenMeals().Where(o => o.Group == order.Group).ToList())
                    < OpenMeals().Count(o => o.Group == order.Group);
            if (cur == null || cur.Role != BotRole.Server || order.ItemId == TacoPrep.Individual) return false;
            var orders = OpenMeals().Where(o => o.Group == order.Group).ToList();
            if (orders.Count == 0) return false;
            if (!mealTimingTurns.TryGetValue(order.Group, out var turn))
            {
                turn = new MealTimingTurn { At = Now };
                mealTimingTurns.Add(order.Group, turn);
            }
            turn.InitialSeats = System.Math.Max(turn.InitialSeats, orders.Count);
            int ready = ReadyTableMeals(orders);
            bool cook = CookOnDuty();
            float seconds = ServerSeconds(order.Group);
            float fraction = float.IsPositiveInfinity(seconds) ? 1 : System.Math.Min(1, seconds / 60f);
            if (EntityManager.HasComponent<CPatience>(order.Group))
            {
                var patience = EntityManager.GetComponentData<CPatience>(order.Group);
                if (patience.StartTime > 0) fraction = System.Math.Max(0, patience.RemainingTime / patience.StartTime);
                if (patience.StartTime > 0 && patience.StartTime <= 1)
                    seconds = patience.Active && patience.RemainingTime <= patience.StartTime * .25f ? 0 : float.PositiveInfinity;
            }
            if (turn.InitialPatience < 0) turn.InitialPatience = fraction;
            turn.LastPatience = fraction;
            if (EntityManager.HasComponent<CWaitingForItem>(order.Group))
            {
                var seats = EntityManager.GetBuffer<CWaitingForItem>(order.Group);
                for (int i = 0; i < seats.Length; i++) if (seats[i].Satisfied) turn.Started = true;
            }
            int slots = Appls.Count(a => IsServiceCounter(a) && !IsReturnCounter(a) && WaiterCanReach(a));
            bool capacityBlocked = false;
            int freePasses = 0, passMeals = 0, passCount = 0;
            if (!turn.Started && cook)
            {
                var passes = Appls.Where(ReachableMealPass).ToList();
                var carried = agents.Where(a => !a.RemoveMe && a.Role == BotRole.Server && a.Me != Entity.Null
                    && heldMealGroups.TryGetValue(a.Index, out var target) && target == order.Group)
                    .Select(a => HeldBy(a.Me)).Where(e => e != Entity.Null).ToList();
                if (MyHeld() != Entity.Null) carried.Add(MyHeld());
                var passItems = passes.Select(a => HeldBy(a.E)).Where(e => e != Entity.Null).ToList();
                freePasses = passes.Count(a => HeldBy(a.E) == Entity.Null);
                passCount = passes.Count;
                passMeals = MealTimingPolicy.Ready(orders, passItems, MealMatches);
                capacityBlocked = freePasses == 0 && passMeals > 0 && ready < orders.Count
                    && !passes.Any(a => PlatingBusy(a.E) || ClaimedByOther(MealStockClaim(a.E)))
                    && !passItems.Any(e => ClaimedByOther(MealStockClaim(e)))
                    && MealTimingPolicy.CapacityBlocked(orders, carried, passItems, ready, freePasses, MealMatches,
                        item => TacoComponents(item).Contains(793377380) && orders.Any(o => o.ItemId == ItemId(item)),
                        carried.Count == 0 && CompetingStageWork(order.Group));
            }
            turn.AuthorizedRelease = null;
            string release = turn.ReleaseCommitted ? "committed-release" : MealTimingPolicy.ReleaseReason(turn.Started, orders.Count, ready, cook, seconds, capacityBlocked);
            turn.ReleaseForced = release != null;
            if (release == null && MealTimingPolicy.AdaptiveWindow(orders.Count, ready, fraction))
            {
                if (!turn.ByReady.TryGetValue(ready, out var adaptive))
                {
                    int servers = agents.Count(a => !a.RemoveMe && a.Role == BotRole.Server && a.Me != Entity.Null);
                    int workload = OpenMeals().Count(o => o.Group != order.Group);
                    var state = MealTimingPolicy.DecisionState(orders.Count, ready, fraction, slots + servers, cook, workload);
                    adaptive = new MealTimingDecision { State = state,
                        Action = MealTimingPolicy.ChooseDecision(mealTiming, state, mealDecisionRandom.NextDouble(), mealDecisionRandom.NextDouble()) };
                    adaptive.Executed = adaptive.Action == MealTimingPolicy.Hold;
                    turn.ByReady.Add(ready, adaptive);
                    turn.Decisions.Add(adaptive);
                    turn.Sample = true;
                }
                turn.State = adaptive.State; turn.Action = adaptive.Action;
                if (adaptive.Action == MealTimingPolicy.Serve)
                {
                    release = "learned-near-ready";
                    turn.AuthorizedRelease = adaptive;
                }
            }
            if (release != null && !turn.Started && !turn.ReleaseCommitted && ready >= orders.Count && !ServerCritical(order.Group) && KeepForUrgent(order.Group, orders, fraction))
            { release = null; turn.AuthorizedRelease = null; turn.ReleaseForced = false; }
            string reason = release ?? (ready >= orders.Count ? "kept-for-urgent-table" : "await-full-order");
            string decisionLog = "meal timing table=" + order.Group.Index + " needed=" + orders.Count + " ready=" + ready
                + " slots=" + slots + " passes=" + passCount + " free=" + freePasses + " passMeals=" + passMeals
                + " decision=" + (release == null ? "hold" : "serve") + " reason=" + reason;
            if (turn.LastDecision != decisionLog)
            {
                CaptureServiceDecision(decisionLog);
                Log(decisionLog);
                turn.LastDecision = decisionLog;
            }
            if (release != null) return false;
            SignalMeal(order.Group, MealSignal.Phase.Hold, ready);
            return true;
        }

        // The same plate would complete this table now, but a table with less patience left waits for it too.
        // Who gets it is measured: a plate given away can cost the other table, a plate kept can cost this one.
        readonly Dictionary<(Entity, Entity), bool> keptPlates = new Dictionary<(Entity, Entity), bool>();
        bool KeepForUrgent(Entity group, List<Order> mine, float share)
        {
            Order rival = default; float least = share - .1f; int lacks = 0;
            foreach (var other in OpenMeals().Where(o => o.Group != group && !MealInProgress(o.Group)).GroupBy(o => o.Group))
            {
                float left = PatienceShare(other.Key); if (left >= least) continue;
                var same = other.Where(o => mine.Any(m => m.ItemId == o.ItemId)).ToList(); if (same.Count == 0) continue;
                if (ReadyTableMeals(same.Concat(mine).ToList()) >= same.Count + mine.Count) continue;   // enough for both
                rival = same[0]; least = left; lacks = other.Count();
            }
            if (rival.Group == Entity.Null) return false;
            if (keptPlates.TryGetValue((group, rival.Group), out bool keep)) return keep;
            string context = MealTimingPolicy.PlateContext(least, lacks); var ways = new[] { "keep", "give" };
            keep = ways[Methods().Choose(context, ways, MealTimingPolicy.PlatePrior(least), least < .35f ? 0 : .5)] == "keep";
            keptPlates[(group, rival.Group)] = keep; Remember(context, keep ? "keep" : "give");
            waitTrials.Add(new WaitTrial { Context = context, Way = keep ? "keep" : "give", At = Now, Waited = orderWait, Stood = Stood(cur.Index), Owner = cur.Index });
            Log("PLATE " + (keep ? "kept for" : "given instead of") + " table " + rival.Group.Index + " patience=" + least.ToString("F2") + " " + string.Join("; ", Methods().Lines(context)));
            return keep;
        }

        void CommitMealRelease(Entity group)
        {
            if (!IsServer || !mealTimingTurns.TryGetValue(group, out var turn)) return;
            var decision = turn.AuthorizedRelease;
            if (!MealTimingPolicy.CanCommitRelease(decision != null, turn.ReleaseForced,
                decision == null ? MealTimingPolicy.Hold : decision.Action)) return;
            decision.Executed = true;
            turn.ReleaseCommitted = true;
            turn.AuthorizedRelease = null;
        }

        bool MealInProgress(Entity group)
        {
            if (!EntityManager.HasComponent<CWaitingForItem>(group)) return false;
            if (mealTimingTurns.TryGetValue(group, out var turn) && turn.Started) return true;
            var seats = EntityManager.GetBuffer<CWaitingForItem>(group);
            for (int i = 0; i < seats.Length; ++i) if (seats[i].Satisfied) return true;
            return false;
        }

        List<Order> ServiceMeals()
        {
            var live = ServerOrderPriority(OpenMeals());
            if (cur != null && cur.Role != BotRole.Server && !ReliefServing) return MealTimingPolicy.StartedFirst(live, o => o.Group, MealInProgress);
            return MealTimingPolicy.FinishFirst(live, o => o.Group, StaysWithTable);
        }
        // Food for the rest of the table may still be cooking. Until it is ready the other tables get theirs.
        // Asked several times a picture; the answer needs a walk to every counter, so it is kept for a moment.
        readonly Dictionary<(int, Entity), (float At, Entity Held, bool Stays)> staysKnown = new Dictionary<(int, Entity), (float, Entity, bool)>();
        bool StaysWithTable(Entity group)
        {
            if (!MealInProgress(group)) return false;
            if (cur == null) return true;
            var hand = MyHeld(); var key = (cur.Index, group);
            if (staysKnown.TryGetValue(key, out var known) && known.Held == hand && Now >= known.At && Now - known.At < .3f) return known.Stays;
            if (staysKnown.Count > 60) staysKnown.Clear();
            bool stays = StaysNow(group); staysKnown[key] = (Now, hand, stays); return stays;
        }
        bool StaysNow(Entity group)
        {
            var rest = OpenMeals().Where(o => o.Group == group).ToList();
            if (cur == null || rest.Any(o => o.ItemId == TacoPrep.Individual)) return true;
            var held = MyHeld(); bool holding = held != Entity.Null;
            bool meant = holding && (heldMealGroups.TryGetValue(cur.Index, out var target) ? target == group : rest.Any(o => MealMatches(o, held)));
            return MealTimingPolicy.StaysWith(true, holding, meant, holding ? 0 : ReadyTableMeals(rest), holding || HasServingSpace(group));
        }

        Entity StartedMealGroup()
        {
            var live = ServiceMeals();
            return live.Count > 0 && StaysWithTable(live[0].Group) ? live[0].Group : Entity.Null;
        }

        Order HeldDestination(Entity assigned)
        {
            var item = MyHeld();
            return ServiceMeals()
                .Where(o => MealMatches(o, item) && HasServingSpace(o.Group)
                    && (o.Group == assigned || !ClaimedByOther(OrderKeyOf(o))))
                .OrderBy(o => MealTimingPolicy.DeliveryRank(MealInProgress(o.Group),
                    ServerCritical(o.Group), o.Group == assigned)).FirstOrDefault();
        }
        // Prefetch only while this server has no competing dining-floor work.
        // Once picked up, the plate is counted as stock and the final delivery gate still holds.
        bool CompetingStageWork(Entity group)
        {
            if (ServerOpenGroups().Any(g => g != group)) return true;
            using (var q = EntityManager.CreateEntityQuery(typeof(CAssignedTable), typeof(CGroupReadyToOrder)))
            using (var groups = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach (var g in groups)
                    if (g != group && !EntityManager.HasComponent<CGroupPromptedForOrder>(g)) return true;
            return ServerOwnsWashing && Appls.Any(a => a.IsTable && LiveDishSource(a.E) && DishAvailable(a));
        }

        bool CanStageTableMeal(Order order)
        {
            bool carried = agents.Any(a => !a.RemoveMe && a.Role == BotRole.Server && a.Me != Entity.Null
                && heldMealGroups.TryGetValue(a.Index, out var g) && g == order.Group && HeldBy(a.Me) != Entity.Null);
            return MealTimingPolicy.CanStage(MyHeld() == Entity.Null, carried, CompetingStageWork(order.Group))
                && HasServingSpace(order.Group);
        }

        // Make the hand available again when new work appears during an incomplete batch.
        // Keep the stock claim only for the trip; never reserve an empty pass while waiting.
        IEnumerable<int> ParkWaitingMeal()
        {
            R = false;
            var pass = WaiterRank(Appls.Where(a => ReachableMealPass(a) && HeldBy(a.E) == Entity.Null
                && !Reserved.Contains(a.E) && !ClaimedByOther(MealStockClaim(a.E)))).FirstOrDefault();
            if (pass == null) { R = true; yield break; }
            var item = MyHeld();
            var key = MealStockClaim(pass.E);
            Claim(key);
            try
            {
                foreach (var step in WaiterGo(pass)) yield return step;
                if (!R || MyHeld() != item || !EntityManager.Exists(pass.E) || HeldBy(pass.E) != Entity.Null)
                { R = true; yield break; }
                foreach (var step in Grab(pass.E)) yield return step;
                if (MyHeld() == Entity.Null && HeldBy(pass.E) == item) heldMealGroups.Remove(cur.Index);
                R = true;
            }
            finally { Release(key); }
        }

        IEnumerable<int> ContinueHeldTableMeal()
        {
            R = false;
            Snapshot();
            heldMealGroups.TryGetValue(cur.Index, out var target);
            var order = HeldDestination(target);
            if (order.Group == Entity.Null)
                order = ServiceMeals().FirstOrDefault(o => o.Group == target && MealMatches(o, MyHeld()));
            if (order.Group == Entity.Null) yield break;
            if (CompetingStageWork(order.Group) && HoldTableMeal(order))
            {
                foreach (var step in ParkWaitingMeal()) yield return step;
                yield break;
            }
            foreach (var step in DeliverHeldMeal(order)) yield return step;
        }
        void StartedTableMeal(Order order, bool incomplete)
        {
            if (!mealTimingTurns.TryGetValue(order.Group, out var turn))
                mealTimingTurns[order.Group] = turn = new MealTimingTurn { At = Now };
            if (!turn.Started)
                turn.Incomplete = incomplete;
            turn.Started = true;
        }
        void ObserveMealTiming(bool terminal = false)
        {
            float elapsed = System.Math.Max(0, Now - mealTimingObservedAt);
            mealTimingObservedAt = Now;
            if (Time.IsPaused)
                foreach (var turn in mealTimingTurns.Values) turn.At += elapsed;
            foreach (var pair in mealTimingTurns.ToList())
            {
                bool exists = EntityManager.Exists(pair.Key);
                bool waiting = exists && EntityManager.HasComponent<CWaitingForItem>(pair.Key);
                bool complete = false;
                if (waiting)
                {
                    var seats = EntityManager.GetBuffer<CWaitingForItem>(pair.Key);
                    complete = seats.Length > 0;
                    for (int i = 0; i < seats.Length; i++) if (!seats[i].Satisfied) complete = false;
                }
                complete |= exists && EntityManager.HasComponent<CGroupEating>(pair.Key);
                bool failed = false;
                if (waiting && EntityManager.HasComponent<CPatience>(pair.Key))
                {
                    var patience = EntityManager.GetComponentData<CPatience>(pair.Key);
                    failed = patience.Active && patience.RemainingTime <= 0;
                }
                if (waiting && !failed && !complete && signalGroup == pair.Key
                    && mealSignal.Step == MealSignal.Phase.Send)
                {
                    var seats = EntityManager.GetBuffer<CWaitingForItem>(pair.Key);
                    int served = 0;
                    for (int i = 0; i < seats.Length; i++) if (seats[i].Satisfied) served++;
                    if (served > mealSignal.Served && seats.Length == mealSignal.Needed)
                        mealSignal = new MealSignal(MealSignal.Phase.Send, System.Math.Max(mealSignal.Ready, served),
                            seats.Length, served, UnityEngine.Time.unscaledTime);
                }
                if (waiting && EntityManager.HasComponent<CPatience>(pair.Key))
                {
                    var observedPatience = EntityManager.GetComponentData<CPatience>(pair.Key);
                    if (observedPatience.StartTime > 0)
                        pair.Value.LastPatience = System.Math.Max(0, observedPatience.RemainingTime / observedPatience.StartTime);
                }
                // Scene teardown and another table's loss are censored, never negative examples.
                if (!complete && !failed && !terminal) continue;
                var turn = pair.Value;
                if (turn.Sample && (complete || failed))
                {
                    float remaining = turn.LastPatience;
                    if (waiting && EntityManager.HasComponent<CPatience>(pair.Key))
                    {
                        var patience = EntityManager.GetComponentData<CPatience>(pair.Key);
                        if (patience.StartTime > 0) remaining = System.Math.Max(0, patience.RemainingTime / patience.StartTime);
                    }
                    float reward = MealTimingPolicy.Outcome(complete, turn.Incomplete,
                        turn.InitialPatience - remaining, Now - turn.At);
                    foreach (var decision in turn.Decisions.Where(d => d.Executed))
                        mealTiming.LearnChoice(0, decision.State, decision.Action, reward);
                    mealTiming.ShowEvent(turn.State, turn.Action, complete ? 10 : -10);
                    Log("meal timing outcome table=" + pair.Key.Index + " complete=" + complete + " reward=" + reward);
                }
                if (signalGroup == pair.Key)
                {
                    int n = mealSignal.Needed;
                    mealSignal = complete ? new MealSignal(MealSignal.Phase.Delivered, n, n, n,
                        UnityEngine.Time.unscaledTime) : default;
                    signalGroup = Entity.Null;
                }
                mealTimingTurns.Remove(pair.Key);
            }
        }
    }
}
