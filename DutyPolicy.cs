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
            if (front == 0) return 1 << Wash;
            if (serviceFailed) return front | (1 << Wash);
            if (urgent || washedLast) return front;
            return front | (1 << Wash);
        }

        // A dirty dish can block the next serving even when the door queue is empty.
        internal static int WithTable(int service, bool urgent, bool serviceFailed, bool washedLast,
            bool blockedMeal, bool queue, bool lastPlate, bool justCleared)
        {
            int front = service < 0 ? 0 : 1 << service;
            int clear = 1 << Clear;
            if (blockedMeal || front == 0) return clear;
            if (serviceFailed) return front | clear;
            if (urgent || justCleared) return front;
            if (queue && lastPlate && washedLast) return clear;
            if (washedLast && !queue) return front;
            return front | clear;
        }

        // The cost is patience actually spent while a viable alternative was waiting.
        // A later delivery does not erase that cost. No cost for a paused timer.
        internal static float PatienceCost(float initial, float lost)
        {
            if (initial <= 0 || lost <= 0) return 0;
            return Math.Min(2f, 2f * lost / initial);
        }

        internal static float NetOutcome(float benefit, float cost) =>
            Math.Max(-1f, Math.Min(1f, benefit - cost));

        internal static float ClearOutcome(bool pickedUp, bool freed, bool blockedMeal, bool queue, float elapsed)
        {
            if (!pickedUp) return -.55f;
            float benefit = freed ? (blockedMeal ? 1f : queue ? .95f : .55f) : queue ? .36f : .18f;
            return benefit - Math.Min(.4f, Math.Max(0, elapsed) * .018f);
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
