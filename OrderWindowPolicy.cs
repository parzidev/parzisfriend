using System;

namespace ChefBot
{
    // Both actions are judged through service outcomes and both groups' timers.
    internal static class OrderWindowPolicy
    {
        internal const int Open = 0, Wait = 1;
        // Recheck before sampling a new action. A transient backlog is not a learned wait.
        internal static bool DeferForPass(int missing, int party, int free, float patience, bool critical)
            => !critical && patience > .60f && party >= 2 && missing >= 1 && missing + party > free;
        internal static float[] State(float first, float second, int remaining, int party, int steps, int ready = 0, int workload = 0)
            => new[] { 1f - first, 1f - second, Math.Min(1f, remaining / 4f),
                Math.Min(1f, party / 4f), Math.Min(1f, steps / 12f), Math.Min(1f, Math.Max(0, workload - ready) / 8f) };
        internal static bool SafeUnfinishedGroup(bool critical, bool partiallyServed, float seconds,
            float normalizedRemaining = -1f)
            => !critical && !partiallyServed
                && (normalizedRemaining >= 0 ? normalizedRemaining > .40f : seconds > 20f);
        internal static int Choose(TrainingNet net, float[] state, double roll, double choice)
            => net.Choose(state, 3, roll, choice);
        // How pressing the queue outside is: 0 = nobody there, 3 = about to leave. A lost queue ends the day like a lost table.
        internal static int Door(int people, float patience) => people <= 0 ? 0 : patience < 0 || patience > .7f ? 1 : patience > .4f ? 2 : 3;
        internal static string DoorContext(int door, int openTables, bool tight = false) => "window:door" + door + ":tables" + Math.Min(3, openTables) + (tight ? ":tight" : "");
        // Every table waits for its last plate, so half orders of many tables fill the pass and nothing gets through.
        internal static bool Tight(int unplated, int party, int free) => unplated + Math.Max(1, party) > free;
        // First guess only: a table that orders later is free later, and the queue pays for it.
        internal static double[] DoorPrior(int door, bool tight = false, int openTables = 0) => new double[] { tight ? 4 * Math.Min(3, openTables) : 0, 5 * door };
        internal static bool BlocksNextDecision(bool admitted, bool firstDone, bool prompting)
            => prompting || (!admitted && !firstDone);
        internal static bool ExternalAdmission(bool admitted, bool prompting, bool ready)
            => !admitted && !prompting && !ready;
        internal static bool LearnForcedWait(int action, bool admitted, bool firstDone)
            => action == Wait && !admitted && !firstDone;
        internal static bool HasOutcome(bool admitted, bool completed, bool expired)
            => expired || (admitted && completed);
        internal static float Score(float first, float second, float minimumFirst, float minimumSecond,
            bool admitted, bool completed, bool expired)
        {
            if (expired) return -1f;
            float loss = Math.Max(0, first - minimumFirst) / Math.Max(.01f, first)
                + Math.Max(0, second - minimumSecond) / Math.Max(.01f, second);
            return Math.Max(-1f, Math.Min(1f, (completed ? 1f : 0)
                - loss - Math.Max(0, .4f - Math.Min(minimumFirst, minimumSecond))));
        }
    }
}
