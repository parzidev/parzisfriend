using System;
using System.Collections.Generic;

namespace ChefBot
{
    internal static class LiveKitchenPolicy
    {
        // Same feature order and scaling as campaign/Kitchen.State.
        internal static float[] State(int queue, int occupied, int capacity, int prepped, int cooked, float risk, int stock)
            => new[] { Math.Min(1, queue / 12f), capacity > 0 ? (float)occupied / capacity : 0,
                Math.Min(1, prepped / 4f), Math.Min(1, cooked / 3f), Math.Min(1, risk), Math.Min(1, stock / 8f) };

        // Input order is request age order; numeric variant order resolves the last action.
        internal static int[] Production(IList<int> variants, out int mask)
        {
            var counts = new Dictionary<int, int>();
            foreach (int v in variants) { counts.TryGetValue(v, out int n); counts[v] = n + 1; }
            if (variants.Count == 0) { mask = 0; return new int[0]; }
            int most = variants[0], least = most;
            foreach (int v in variants)
            {
                if (counts[v] > counts[most]) most = v;
                if (v < least) least = v;
            }
            int[] choices = { variants[0], most, variants[variants.Count - 1], least };
            mask = 0;
            for (int a = 0; a < choices.Length; a++)
            {
                bool duplicate = false;
                for (int b = 0; b < a; b++) if (choices[b] == choices[a]) duplicate = true;
                if (!duplicate) mask |= 1 << a;
            }
            return choices;
        }
    }
}
