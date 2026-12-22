using System;
using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        readonly DutyMemory dutyMemory = new DutyMemory();
        readonly System.Random dutyRandom = new System.Random();
        readonly Dictionary<int, DutyTurn> dutyTurns = new Dictionary<int, DutyTurn>();
        sealed class DutyTurn
        {
            internal float[] State;
            internal int Action, Context, Mask;
            internal float Started;
            internal bool Succeeded;
            internal float Blocked;
            internal Entity Table;
            internal bool BlockedMeal, Freed, Queue;
            internal ServiceWindow Window;
        }

        float[] DutyState(out int service, out bool urgent)
        {
            int needs = 0, dirty = 0, clean = 0;
            bool prompt = false;
            urgent = false;
            float risk = 0;
            var ids = CleanIds();
            foreach (var a in Appls)
            {
                int id = HeldIdOf(a.E);
                if (a.IsProvider && !BulkWasher(a) && ids.Contains(a.Prov.ProvidedItem))
                    clean += Math.Max(0, a.Prov.Available);
                if (!a.IsTable && ids.Contains(id)) clean++;
                if (dirtyIds.Contains(id) || (id == 0 && a.IsTable && StoredDirty(a))) dirty++;
            }
            var em = EntityManager;
            using (var query = em.CreateEntityQuery(typeof(CAssignedTable)))
            using (var groups = query.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach (var g in groups)
                {
                    bool ready = em.HasComponent<CGroupReadyToOrder>(g) && !em.HasComponent<CGroupPromptedForOrder>(g);
                    int count = 0;
                    if (!ready && em.HasComponent<CWaitingForItem>(g))
                    {
                        var items = em.GetBuffer<CWaitingForItem>(g);
                        for (int i = 0; i < items.Length; i++) if (!items[i].Satisfied) count++;
                    }
                    if (!ready && count == 0) continue;
                    needs += count;
                    prompt |= ready;
                    urgent |= ServerCritical(g);
                    if (!em.HasComponent<CPatience>(g)) continue;
                    var p = em.GetComponentData<CPatience>(g);
                    if (p.Active && p.StartTime > 0 && p.LastUpdateRate > 0)
                        risk = Math.Max(risk, 1 - p.RemainingTime / p.StartTime);
                }
            service = needs > 0 ? DutyPolicy.Serve : prompt ? DutyPolicy.Order : -1;
            return new[] { Math.Min(1f, waitingAtDoor/12f), Math.Min(1f, needs/6f),
                Math.Min(1f, clean/4f), Math.Min(1f, dirty/4f), Math.Min(1f, risk) };
        }

        // Observe one real alternative at choice time. Never infer readiness from
        // an order count, an inaccessible dish or stock another waiter claimed.
        sealed class ServiceWindow
        {
            internal Order Order;
            internal Entity Source, Item;
            internal string StockKey, OrderKey;
            internal float Initial, Last, Lost;
            internal int Satisfied;
            internal bool Closed;
        }

        ServiceWindow ReadyContinuation()
        {
            if (MyHeld() != Entity.Null) return null;
            foreach (var o in ServiceMeals())
            {
                if (ClaimedByOther(OrderKeyOf(o)) || !EntityManager.HasComponent<CPatience>(o.Group)) continue;
                var p = EntityManager.GetComponentData<CPatience>(o.Group);
                if (!p.Active || p.RemainingTime <= 0 || p.LastUpdateRate <= 0) continue;
                var seats = EntityManager.GetBuffer<CWaitingForItem>(o.Group);
                int served = 0;
                for (int i = 0; i < seats.Length; i++) if (seats[i].Satisfied) served++;
                if (served == 0) continue;
                var tables = Appls.Where(a => a.HasHolder && TacoTableFor(a, o.Group)
                    && HeldBy(a.E) == Entity.Null && HasInteractionPosition(a.E)
                    && ServerPath(a, false) != null).ToList();
                if (tables.Count == 0) continue;
                foreach (var a in Appls)
                {
                    if (a.IsTable || !a.HasHolder || ServerBuffet(a) || PlatingBusy(a.E)) continue;
                    var item = HeldBy(a.E);
                    if (!MealMatches(o, item) || ClaimedByOther(MealStockClaim(item))
                        || !HasInteractionPosition(a.E) || ServerPath(a, false) == null
                        || WaiterOnward(a, tables) < 0) continue;
                    return new ServiceWindow { Order = o, Source = a.E, Item = item, Satisfied = served,
                        OrderKey = OrderKeyOf(o), StockKey = MealStockClaim(item),
                        Last = p.RemainingTime, Initial = p.RemainingTime };
                }
            }
            return null;
        }

        void ObserveDutyWait()
        {
            if (!dutyTurns.TryGetValue(cur.Index, out var turn)) return;
            var w = turn.Window;
            if (w == null || w.Closed) return;
            var g = w.Order.Group;
            if (!EntityManager.Exists(g) || !EntityManager.HasComponent<CWaitingForItem>(g)
                || !EntityManager.HasComponent<CPatience>(g) || EntityManager.HasComponent<CGroupEating>(g)
                || ClaimedByOther(w.OrderKey) || ClaimedByOther(w.StockKey)
                || (!EntityManager.Exists(w.Source) || HeldBy(w.Source) != w.Item) && MyHeld() != w.Item)
            { w.Closed = true; return; }
            var seats = EntityManager.GetBuffer<CWaitingForItem>(g);
            int served = 0;
            for (int i = 0; i < seats.Length; i++) if (seats[i].Satisfied) served++;
            if (served != w.Satisfied || served == seats.Length) { w.Closed = true; return; }
            var p = EntityManager.GetComponentData<CPatience>(g);
            if (p.Active) w.Lost += Math.Max(0, w.Last - Math.Max(0, p.RemainingTime));
            w.Last = p.RemainingTime;
            if (p.Active && p.RemainingTime <= 0)
            {
                w.Closed = true;
                // A lost restaurant can end the coroutine before the next normal FinishDuty.
                FinishDuty(false);
            }
        }

        // One immutable pre-action observation per trip, even when the trip
        // generates several visible rewards (pickup, wash and restock).
        bool ChooseWash(bool serviceFailed, bool washedLast, bool justCleared)
        {
            var state = DutyState(out int service, out bool urgent);
            int mask = DutyPolicy.Options(service, !ServerOwnsWashing, urgent, serviceFailed, washedLast);
            bool blockedMeal = false;
            Appl target = ServerOwnsWashing ? ClearTarget(out blockedMeal) : null;
            if (target != null)
                mask = DutyPolicy.WithTable(service, urgent, serviceFailed, washedLast, blockedMeal,
                    waitingAtDoor > 0, TableDishCount(target) == 1, justCleared);
            if (target != null && !blockedMeal && (!urgent || serviceFailed) && DishWorkReady())
                mask |= 1 << DutyPolicy.Wash;
            if (mask == 0) return false;
            // Only learn this trade-off when both actions were genuinely available.
            int serve = 1 << DutyPolicy.Serve;
            var window = (mask & serve) != 0 ? ReadyContinuation() : null;
            if (window != null) { Array.Resize(ref state, 6); state[5] = 1f; }
            int context = DutyMemory.Context(state, window != null, serviceFailed, blockedMeal, waitingAtDoor > 0);
            training.Preview(state, 0);
            int action = dutyMemory.Choose(context, mask, training.Outputs, dutyRandom.NextDouble(), dutyRandom.NextDouble(), urgent || window != null);
            training.Preview(state, action);
            dutyTurns[cur.Index] = new DutyTurn { State = state, Action = action, Context = context, Mask = mask, Started = Now,
                Window = window, Table = action == DutyPolicy.Clear ? target.E : Entity.Null,
                BlockedMeal = blockedMeal, Queue = waitingAtDoor > 0 };
            lastTrainingEvent = "choice";
            lastTrainingTime = UnityEngine.Time.unscaledTime;
            Log("DUTY choice bot=" + cur.Index + " action=" + action + " mask=" + mask + " context=" + context
                + (serviceFailed ? " retry=True" : "")
                + (window == null ? "" : " readyTable=" + window.Order.Group.Index));
            return action == DutyPolicy.Wash || action == DutyPolicy.Clear;
        }

        bool FinishDuty(bool tripCompleted)
        {
            if (!dutyTurns.TryGetValue(cur.Index, out var turn)) return false;
            dutyTurns.Remove(cur.Index);
            bool success = turn.Succeeded || (tripCompleted && turn.Action == DutyPolicy.Wash);
            if (!historyDay) return success;
            float reward = turn.Action == DutyPolicy.Clear
                ? DutyPolicy.ClearOutcome(success, turn.Freed, turn.BlockedMeal, turn.Queue, Now-turn.Started)
                : DutyPolicy.Outcome(turn.Action, success, turn.State, Now-turn.Started, turn.Blocked);
            if (turn.Action == DutyPolicy.Clear && !turn.Freed && success)
                reward = -Math.Min(.4f, Math.Max(0, Now - turn.Started) * .018f);
            var w = turn.Window;
            if (w != null)
            {
                float cost = DutyPolicy.PatienceCost(w.Initial, w.Lost);
                reward = DutyPolicy.NetOutcome(reward, cost);
                bool cleanup = turn.Action == DutyPolicy.Clear || turn.Action == DutyPolicy.Wash;
                if (cleanup && cost > 0) dishPolicy.Observe(cur.Index, -Math.Min(1f, cost), Now);
                training.ShowEvent(turn.State, turn.Action, (int)Math.Round(10f * reward));
                lastTrainingTime = UnityEngine.Time.unscaledTime;
                lastTrainingEvent = cleanup && cost > 0 ? "service_wait" : cleanup ? "cleared" : "served";
                Log("DUTY risk table=" + w.Order.Group.Index + " action=" + turn.Action
                    + " lost=" + w.Lost.ToString("F3") + " initial=" + w.Initial.ToString("F3")
                    + " cost=" + cost.ToString("F3"));
            }
            training.LearnChoice(cur.Index, turn.State, turn.Action, reward);
            if (dutyMemory.Observe(turn.Context, turn.Mask, turn.Action, reward)) SaveDutyMemory();
            if (!success)
            {
                lastTrainingEvent = "retry";
                lastTrainingTime = UnityEngine.Time.unscaledTime;
            }
            Log("DUTY outcome bot=" + cur.Index + " action=" + turn.Action + " reward=" + reward.ToString("F2"));
            return success;
        }
    }
}
