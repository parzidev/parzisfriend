using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        readonly TrainingNet orderWindow = new TrainingNet();
        string OrderWindowPath => Path.Combine(TrainingRoot, "order-window-v2.bin");
        sealed class WindowTrial
        {
            internal Entity First, Second;
            internal int Action, Agent, Door;
            internal float[] State;
            internal string Summary;
            internal float FirstStart, SecondStart, FirstMin, SecondMin, Elapsed, RetryAfter;
            internal bool Tight, Admitted, FirstDone, SecondDone, Prompting;
            internal Dictionary<Entity, Entity> HumanHands;
        }
        // Only a prompt in progress or an unresolved wait blocks another decision.
        WindowTrial windowTrial;
        readonly List<WindowTrial> windowTrials = new List<WindowTrial>();
        readonly Dictionary<(Entity, Entity), int> windowChoices = new Dictionary<(Entity, Entity), int>();
        void ResetOrderWindows() { windowTrial = null; windowTrials.Clear(); windowChoices.Clear(); }
        void CancelOrderWindow(WindowTrial trial)
        {
            windowTrials.Remove(trial);
            if (windowTrial == trial) windowTrial = null;
        }
        void ForceOrderWindow(Entity candidate)
        {
            // Rescue changes only this candidate's decision. Earlier admitted tables
            // still produce their eventual outcomes.
            foreach (var t in windowTrials.Where(t => t.Second == candidate && !t.Admitted).ToList())
            {
                t.FirstDone |= EntityManager.Exists(t.First) && EntityManager.HasComponent<CGroupEating>(t.First);
                if (OrderWindowPolicy.LearnForcedWait(t.Action, t.Admitted, t.FirstDone))
                {
                    float a = WindowPatience(t.First), b = WindowPatience(t.Second);
                    if (a >= 0) t.FirstMin = Math.Min(t.FirstMin, a);
                    if (b >= 0) t.SecondMin = Math.Min(t.SecondMin, b);
                    SaveWindowOutcome(t, false, false, "forced-pressure");
                }
                CancelOrderWindow(t);
            }
        }
        void ConfirmWindowAdmission(Entity candidate)
        {
            foreach (var key in windowChoices.Keys.Where(k => k.Item2 == candidate).ToList()) windowChoices.Remove(key);
            foreach (var t in windowTrials.Where(t => t.Second == candidate && !t.Admitted).ToList())
            {
                t.FirstDone |= EntityManager.Exists(t.First) && EntityManager.HasComponent<CGroupEating>(t.First);
                if (t.Action == OrderWindowPolicy.Wait && !t.FirstDone) CancelOrderWindow(t);
                else { t.Admitted = true; t.Prompting = false; if (windowTrial == t) windowTrial = null; }
            }
        }
        string windowLast = "none";
        float DoorPatience() => waitingAtDoor > 0 && doorMarker != Entity.Null ? WindowPatience(doorMarker) : -1;
        int DoorPressure() => OrderWindowPolicy.Door(waitingAtDoor, DoorPatience());
        // With people outside the choice is measured together with their waiting; without them the old experience decides.
        bool WindowTight(Entity candidate)
        {
            var meals = OpenMeals(); var ready = ReadyMeals(meals);
            int unplated = Enumerable.Range(0, meals.Count).Count(i => !ready.ContainsKey(i) && !NoPlating(meals[i]));
            return OrderWindowPolicy.Tight(unplated, TablePartySize(candidate), Appls.Count(p => HeldBy(p.E) == Entity.Null && ReachableMealPass(p)));
        }
        int ChooseWindow(float[] state, int door, bool tight)
        {
            if (door == 0 && !tight) return OrderWindowPolicy.Choose(orderWindow, state, dutyRandom.NextDouble(), dutyRandom.NextDouble());
            var ways = new[] { "open", "wait" }; int tables = ServerOpenGroups().Count; string context = OrderWindowPolicy.DoorContext(door, tables, tight);
            int action = Methods().Choose(context, ways, Methods().OnSameLevel(context, ways, OrderWindowPolicy.DoorPrior(door, tight, tables)), door >= 3 ? 0 : .5);
            Remember(context, ways[action]);
            waitTrials.Add(new WaitTrial { Context = context, Way = ways[action], At = Now, Waited = orderWait, Stood = Stood(cur.Index), Owner = cur.Index });
            Log("ORDER_WINDOW door=" + waitingAtDoor + " open tables=" + tables + (tight ? " pass tight" : "") + " patience=" + DoorPatience().ToString("F2") + " " + ways[action] + " " + string.Join("; ", Methods().Lines(context)));
            return action;
        }

        float WindowPatience(Entity group)
        {
            if (!EntityManager.Exists(group) || !EntityManager.HasComponent<CPatience>(group)) return -1;
            var p = EntityManager.GetComponentData<CPatience>(group);
            return p.Active && p.StartTime > 0 ? Math.Max(0, Math.Min(1, p.RemainingTime / p.StartTime)) : -1;
        }
        bool WindowWorkloadSafe()
        {
            foreach (var g in ServerOpenGroups())
            {
                // A 0..1 countdown with rate 1 is a fraction, not seconds left.
                float fraction = -1f;
                if (EntityManager.HasComponent<CPatience>(g))
                {
                    var timer = EntityManager.GetComponentData<CPatience>(g);
                    if (timer.Active && timer.StartTime > 0 && timer.StartTime <= 1f)
                        fraction = Math.Max(0, timer.RemainingTime / timer.StartTime);
                }
                if (!OrderWindowPolicy.SafeUnfinishedGroup(ServerCritical(g), MealInProgress(g),
                    ServerSeconds(g), fraction)) return false;
            }
            return true;
        }
        bool CanUseWindow(Entity first)
        {
            if (!historyDay || MyHeld() != Entity.Null || !CookOnDuty() || ServerCritical(first)
                || Appls.Any(ServerBuffet) || !WindowWorkloadSafe()) return false;
            var pending = OpenMeals().Where(o => o.Group == first).ToList();
            if (pending.Count == 0 || DirtyBlocksMeal(first)) return false;
            return !agents.Any(a => !a.RemoveMe && a.Role == BotRole.Server &&
                heldMealGroups.TryGetValue(a.Index, out var held) && held == first && HeldBy(a.Me) != Entity.Null);
        }

        bool TryOrderWindow(Entity first, Entity candidate)
        {
            if (!WindowWorkloadSafe()) return false;
            var waiting = windowTrials.FirstOrDefault(t => t.Second == candidate && !t.Admitted);
            if (waiting != null && waiting.Action == OrderWindowPolicy.Wait && !waiting.FirstDone && (DoorPressure() > waiting.Door || (waiting.Tight && !WindowTight(candidate))))
            {
                // The queue outside got worse since, or the pass has room again: the old answer no longer counts.
                windowChoices.Remove((waiting.First, candidate)); CancelOrderWindow(waiting); waiting = null;
            }
            if (waiting != null)
            {
                if (Now < waiting.RetryAfter || (waiting.Action == OrderWindowPolicy.Wait && !waiting.FirstDone)) return false;
                windowTrial = waiting;
                return true;
            }
            if (windowTrial != null || !CanUseWindow(first)) return false;
            float a = WindowPatience(first), b = WindowPatience(candidate);
            if (a <= 0 || b <= 0) return false;
            var edge = OrderTarget(candidate);
            if (edge == null) return false;
            var path = OrderPath(ServiceCells(edge.E, edge.Pos));
            if (path == null) return false;
            var meals = OpenMeals();
            int party = TablePartySize(candidate), ready = ReadyTableMeals(meals);
            int missing = meals.Count - ready;
            if (missing >= 1 && party >= 2 && b > .60f && meals.All(o => o.ItemId == -1034349623))
            {
                int free = Appls.Count(p => HeldBy(p.E) == Entity.Null && ReachableMealPass(p));
                if (OrderWindowPolicy.DeferForPass(missing, party, free, b, ServerCritical(candidate)))
                {
                    string reason = $"first={first.Index} second={candidate.Index} defer=pass missing={missing} party={party} free={free}";
                    if (windowLast != reason) { windowLast = reason; Log("ORDER_WINDOW " + reason); }
                    return false;
                }
            }
            var state = OrderWindowPolicy.State(a, b, meals.Count(o => o.Group == first),
                party, path.Count, ready, meals.Count);
            bool tight = WindowTight(candidate), freshChoice = !windowChoices.TryGetValue((first, candidate), out int action);
            if (freshChoice)
                windowChoices[(first, candidate)] = action = ChooseWindow(state, DoorPressure(), tight);
            windowTrial = new WindowTrial { First = first, Second = candidate, Action = action, Agent = cur.Index, Door = DoorPressure(), Tight = tight,
                State = state, FirstStart = a, SecondStart = b, FirstMin = a, SecondMin = b, HumanHands = WindowHumanHands() };
            windowTrials.Add(windowTrial);
            windowLast = "first=" + first.Index + " second=" + candidate.Index
                + " choice=" + (action == OrderWindowPolicy.Open ? "open" : "wait")
                + " patience=" + a.ToString("F2") + "/" + b.ToString("F2");
            windowTrial.Summary = windowLast;
            if (freshChoice) Log("ORDER_WINDOW " + windowLast);
            return action == OrderWindowPolicy.Open;
        }

        Dictionary<Entity, Entity> WindowHumanHands()
        {
            var hands = new Dictionary<Entity, Entity>();
            using (var q = EntityManager.CreateEntityQuery(typeof(CPlayer)))
            using (var players = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach (var p in players)
                    if (!IsBotUser(EntityManager.GetComponentData<CPlayer>(p).ID)) hands[p] = HeldBy(p);
            return hands;
        }

        void ObserveOrderWindow(float elapsed)
        {
            if (Time.IsPaused) return;
            foreach (var trial in windowTrials.ToList())
                if (ObserveOrderWindowTrial(trial, elapsed)) CancelOrderWindow(trial);
        }

        bool ObserveOrderWindowTrial(WindowTrial t, float elapsed)
        {
            var humans = WindowHumanHands();
            // Human pickups/deliveries and configuration changes censor the episode.
            if (!enabled || !historyDay || humans.Count != t.HumanHands.Count
                || humans.Any(p => !t.HumanHands.TryGetValue(p.Key, out var held) || held != p.Value)
                || !CookOnDuty()
                || !agents.Any(a => a.Index == t.Agent && !a.RemoveMe && a.Role == BotRole.Server))
            { return true; }
            t.Elapsed += elapsed;
            // A timeout is missing evidence, never a success or failure.
            if (t.Elapsed > 120f) { return true; }
            bool firstExists = EntityManager.Exists(t.First), secondExists = EntityManager.Exists(t.Second);
            if ((!firstExists && !t.FirstDone) || (!secondExists && !t.SecondDone))
            { return true; }
            if (secondExists && OrderWindowPolicy.ExternalAdmission(t.Admitted, t.Prompting, EntityManager.HasComponent<CGroupReadyToOrder>(t.Second)))
            { return true; } // another actor took the order
            t.FirstDone |= firstExists && EntityManager.HasComponent<CGroupEating>(t.First);
            t.SecondDone |= t.Admitted && secondExists && EntityManager.HasComponent<CGroupEating>(t.Second);
            float a = t.FirstDone ? -1 : WindowPatience(t.First);
            float b = t.SecondDone ? -1 : WindowPatience(t.Second);
            if (a >= 0) t.FirstMin = Math.Min(t.FirstMin, a);
            if (b >= 0) t.SecondMin = Math.Min(t.SecondMin, b);
            if (windowTrial == t && OrderWindowPolicy.BlocksNextDecision(t.Admitted, t.FirstDone, t.Prompting) == false)
                windowTrial = null;
            bool expired = (!t.FirstDone && a == 0) || (!t.SecondDone && b == 0);
            bool completed = t.FirstDone && t.SecondDone;
            if (t.Prompting || !OrderWindowPolicy.HasOutcome(t.Admitted, completed, expired)) return false;
            if (t.Action == OrderWindowPolicy.Open && !t.Admitted) { return true; }
            SaveWindowOutcome(t, completed, expired, "service");
            return true;
        }

        void SaveWindowOutcome(WindowTrial t, bool completed, bool expired, string outcome)
        {
            float reward = OrderWindowPolicy.Score(t.FirstStart, t.SecondStart, t.FirstMin, t.SecondMin, t.Admitted, completed, expired);
            LiveCredit(1, t.State, t.Action);
            orderWindow.LearnChoice(t.Agent, t.State, t.Action, reward);
            windowLast = t.Summary + " admitted=" + t.Admitted + " min=" + t.FirstMin.ToString("F2") + "/"
                + t.SecondMin.ToString("F2") + " reward=" + reward.ToString("F2");
            Log("ORDER_WINDOW outcome=" + outcome + " " + windowLast);
            if (LearningSwitch.On) try { Directory.CreateDirectory(Dump.Dir); orderWindow.Save(OrderWindowPath); }
            catch (Exception e) { Log("order window save: " + e.Message); }
        }
    }
}
