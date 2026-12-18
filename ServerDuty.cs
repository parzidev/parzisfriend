using System;
using System.Collections.Generic;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        readonly System.Random dutyRandom = new System.Random();
        readonly Dictionary<int, DutyTurn> dutyTurns = new Dictionary<int, DutyTurn>();
        sealed class DutyTurn
        {
            internal float[] State;
            internal int Action;
            internal float Started;
            internal bool Succeeded;
            internal float Blocked;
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

        // One immutable pre-action observation per trip, even when the trip
        // generates several visible rewards (pickup, wash and restock).
        bool ChooseWash(bool serviceFailed, bool washedLast)
        {
            var state = DutyState(out int service, out bool urgent);
            int mask = DutyPolicy.Options(service, !ServerOwnsWashing, urgent, serviceFailed, washedLast);
            if (mask == 0) return false;
            int action = training.Choose(state, mask, dutyRandom.NextDouble(), dutyRandom.NextDouble());
            dutyTurns[cur.Index] = new DutyTurn { State = state, Action = action, Started = Now };
            lastTrainingEvent = "choice";
            lastTrainingTime = UnityEngine.Time.unscaledTime;
            Log("DUTY choice bot=" + cur.Index + " action=" + action + " mask=" + mask);
            return action == DutyPolicy.Wash;
        }

        bool FinishDuty(bool tripCompleted)
        {
            if (!dutyTurns.TryGetValue(cur.Index, out var turn)) return false;
            dutyTurns.Remove(cur.Index);
            bool success = turn.Succeeded || tripCompleted;
            if (!historyDay) return success;
            float reward = DutyPolicy.Outcome(turn.Action, success, turn.State, Now-turn.Started, turn.Blocked);
            training.LearnChoice(cur.Index, turn.State, turn.Action, reward);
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
