using System;
using System.Collections.Generic;
namespace ChefBot
{
    // One action owns its outcomes; restaurant service cannot settle this episode.
    internal sealed class CleaningOutcome
    {
        internal bool Executed;
        internal int Collected, Freed, Washed, Started;
        internal bool Cleaned;
        internal double Worth;    // seconds per minute teammates were losing on the cleaned spot
        internal double Hindered; // seconds teammates lost to this trip
        double seconds, pressureSeconds;
        internal void Tick(double elapsed, int waiting, int blocked)
        {
            elapsed = Math.Max(0, elapsed);
            seconds += elapsed;
            pressureSeconds += elapsed * (Math.Max(0, waiting) + Math.Max(0, blocked));
        }
        internal bool Progress => Collected > 0 || Freed > 0 || Washed > 0 || Started > 0 || Cleaned;
        internal float Reward
        {
            get
            {
                if (!Executed) return 0;
                double cost = seconds * .01 + pressureSeconds * .025;
                double progress = Collected * .2 + Freed + Washed * .6 + Started * .25 + (Cleaned ? .1 + Math.Min(.8, Math.Max(0, Worth) * .2) : 0);
                // A stack decrease is useful even before the last plate frees the table.
                // Delay reduces that credit without relabeling confirmed work as failure.
                return (float)((Progress ? progress / (1 + cost) : -.2 - cost) - Math.Min(1, Math.Max(0, Hindered) * .25));
            }
        }
    }

    // Short lived evidence, including forced attempts; never invents a training choice.
    internal sealed class CleaningChoiceMemory
    {
        sealed class Failure { internal double At; internal int Count; }
        readonly Dictionary<int, Failure[]> failures = new Dictionary<int, Failure[]>();
        double last = double.NegativeInfinity;
        internal void Reset() { failures.Clear(); last = double.NegativeInfinity; }
        void Clock(double now)
        {
            if (now < last) failures.Clear();
            last = now;
        }
        internal int Available(int owner, int mask, double now)
        {
            Clock(now);
            if (!failures.TryGetValue(owner, out var actions)) return mask;
            int available = mask;
            for (int i = 0; i < actions.Length; i++)
                if (actions[i] != null && now - actions[i].At < Math.Min(40, 10 * actions[i].Count))
                    available &= ~(1 << i);
            return available == 0 ? mask : available;
        }
        internal bool Failed(int owner, int action, double now)
        {
            Clock(now);
            return failures.TryGetValue(owner, out var actions) && actions[action] != null
                && now - actions[action].At < Math.Min(40, 10 * actions[action].Count);
        }
        internal void Observe(int owner, int action, CleaningOutcome outcome, double now)
        {
            Clock(now);
            if (!failures.TryGetValue(owner, out var actions)) failures[owner] = actions = new Failure[3];
            if (outcome.Executed && outcome.Progress) { actions[action] = null; return; }
            var previous = actions[action];
            actions[action] = new Failure { At = now,
                Count = previous != null && now - previous.At < 40 ? Math.Min(4, previous.Count + 1) : 1 };
        }
    }
}
