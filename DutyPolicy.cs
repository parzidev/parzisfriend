using System;

namespace ChefBot
{
    // The model schedules jobs. Moving, interacting and checking the plate
    // are still the game's normal actions, with the existing safety checks.
    internal static class DutyPolicy
    {
        internal const int Order = 0, Serve = 1, Clear = 2, Wash = 3;

        internal static int Options(int service, bool washerAvailable, bool urgent, bool serviceFailed, bool washedLast)
        {
            int front = service < 0 ? 0 : 1 << service;
            if (washerAvailable) return front;
            if (front == 0 || serviceFailed) return 1 << Wash;
            if (urgent || washedLast) return front;
            return front | (1 << Wash);
        }

        internal static float Outcome(int action, bool succeeded, float[] state, float elapsed, float blocked)
        {
            if (!succeeded) return -.55f;
            float timeCost = Math.Min(.6f, Math.Max(0f, elapsed) * .025f + Math.Max(0f, blocked) * .06f);
            float urgency = state[4];
            // A plate is valuable when supplies run low, but tying up the
            // waiter while an order is running out of time costs service.
            float benefit = action == Wash
                ? .12f + .68f * (1 - state[2]) + .25f * state[3] - .65f * urgency
                : .32f + .34f * urgency + .22f * state[0] + .18f * state[1];
            return Math.Max(-1f, Math.Min(1f, benefit - timeCost));
        }
    }
}
