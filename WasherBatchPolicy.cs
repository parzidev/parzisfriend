using System;
using System.Collections.Generic;
namespace ChefBot
{
    // Decisions belong to a physical load episode; clean output, never a query, supplies credit.
    internal sealed class WasherBatchPolicy
    {
        internal Action<float[],int> OnChoice;
        internal readonly TrainingNet Net = new TrainingNet();
        sealed class Choice { internal float[] State; internal int Action; internal bool Executed; internal double WaitSince = -1; }
        sealed class Batch
        {
            internal double At;
            internal bool Running, Shortage;
            internal int Started, Capacity;
            internal readonly Dictionary<int, Choice> Choices = new Dictionary<int, Choice>();
        }
        readonly Dictionary<int, Batch> batches = new Dictionary<int, Batch>();
        internal void Reset() => batches.Clear();
        internal bool Allowed(int id, int loaded) => batches.TryGetValue(id, out var b)
            && b.Choices.TryGetValue(loaded, out var c) && c.Action == 1;
        // Only the optional interval between collections is learned. A full load
        // or missing plates always wins, and a pending delivery keeps the door open.
        internal bool ShouldStart(int id, int loaded, int capacity, int ready, int demand, bool moreDirty, double now)
        {
            if (PlatePolicy.StartDishwasher(loaded, capacity, ready, demand)) return true;
            if (loaded <= 0 || capacity <= 0 || moreDirty || (loaded == 1 && ready >= capacity)) return false;
            if (!batches.TryGetValue(id, out var b) || b.Running || !b.Choices.TryGetValue(loaded, out var c))
                return false; // Allow the next stock observation to sample the choice.
            if (Allowed(id, loaded)) return true;
            if (c.WaitSince < 0) c.WaitSince = now;
            return now - c.WaitSince >= 6;
        }
        internal static float[] State(int loaded, int capacity, int ready, int demand)
            => new[] { loaded / (float)Math.Max(1, capacity), capacity / (capacity + 1f),
                ready / (ready + (float)Math.Max(1, capacity)), demand / (demand + (float)Math.Max(1, capacity)),
                ready < demand ? 1f : 0f };
        internal void Observe(int id, int loaded, int capacity, int ready, int demand, bool dirty,
            bool inactive, bool clean, double now, double explore, double sample)
        {
            if (batches.TryGetValue(id, out var existing))
            {
                foreach (var decision in existing.Choices.Values)
                    if (decision.WaitSince >= 0 && !existing.Running && now > decision.WaitSince)
                        decision.Executed = true;
                existing.Shortage |= ready == 0 || ready < demand;
                if (clean && loaded > 0 && existing.Running)
                {
                    float reward = Reward(existing.Started, existing.Capacity, existing.Shortage, now - existing.At);
                    int credited = 0;
                    foreach (var c in existing.Choices.Values)
                        if (c.Executed)
                        { OnChoice?.Invoke(c.State,c.Action); Net.LearnChoice(0, c.State, c.Action, reward); credited++; }
                    if (credited > 0) Net.ShowEvent(State(existing.Started, existing.Capacity, ready, demand), 1,
                        (int)(reward * 10));
                    batches.Remove(id);
                    return;
                }
                if (existing.Running && !inactive) return;
                if (!dirty) { batches.Remove(id); return; }
                if (!inactive) return;
            }
            if (!dirty || !inactive || loaded <= 0 || capacity <= 0) return;
            if (!batches.TryGetValue(id, out var batch))
                batches[id] = batch = new Batch { At = now };
            // Full/shortage loads are mandatory actions, never invented learned examples.
            if (PlatePolicy.StartDishwasher(loaded, capacity, ready, demand) || batch.Choices.ContainsKey(loaded)) return;
            var state = State(loaded, capacity, ready, demand);
            // A single plate with abundant clean stock stays conservative even during exploration.
            if (loaded == 1 && ready >= capacity) return;
            int action = Net.Choose(state, 3, explore, sample);
            batch.Choices.Add(loaded, new Choice { State = state, Action = action });
        }
        internal void Started(int id, int loaded, int capacity)
        {
            if (!batches.TryGetValue(id, out var b)) return;
            b.Running = true; b.Started = loaded; b.Capacity = capacity;
            if (b.Choices.TryGetValue(loaded, out var choice) && choice.Action == 1) choice.Executed = true;
        }
        internal static float Reward(int loaded, int capacity, bool shortage, double seconds)
            => Math.Max(-1, Math.Min(1, loaded / (float)Math.Max(1, capacity)
                - (shortage ? .6f : 0) - (float)(Math.Max(0, seconds) / (Math.Max(0, seconds) + 60)) * .3f));
    }
}
