using System;
using System.Collections.Generic;

namespace ChefBot
{
    // What the washer can see when a dishwasher is partly loaded. Times are seconds.
    internal struct WashView
    {
        internal int Loaded, Capacity;
        internal int Clean;       // plates the kitchen can still take
        internal int Demand;      // open meals that still need a plate
        internal int Dirty;       // dishes that could join this load now
        internal int Eating;      // plates that will come back dirty
        internal float Gather;    // time to bring one more dish
        internal float Cycle;     // running time, whatever the load
    }

    // Start now or keep loading. No threshold is written here; the network is trained in
    // tests/simulation/jobs and keeps learning in each restaurant.
    internal static class WashStart
    {
        internal const int Start = 0, Wait = 1;
        // Only a full or an empty machine has a single sensible answer.
        internal static bool Choice(WashView v) => v.Loaded > 0 && v.Loaded < v.Capacity;

        static float Unit(float v, float scale) => Math.Max(-1, Math.Min(1, v / scale));
        internal static float[][] Features(WashView v) => new[] { Features(v, true), Features(v, false) };
        static float[] Features(WashView v, bool start)
        {
            int space = Math.Max(0, v.Capacity - v.Loaded), more = Math.Min(space, v.Dirty);
            var x = new float[JobPolicy.Inputs]; int i = 0;
            float side = start ? 1 : -1;
            x[i++] = side;
            // The two options share a view, so each fact is signed by the option it speaks for.
            foreach (float f in new[]
            {
                (float)v.Loaded / Math.Max(1, v.Capacity), Unit(space, 4), Unit(v.Clean, 8), Unit(v.Demand, 8), Unit(v.Demand - v.Clean, 4),
                v.Clean == 0 ? 1f : 0, more > 0 ? 1f : 0, Unit(more, 4), Unit(v.Eating, 8), Unit(v.Gather, 10), Unit(v.Cycle, 20),
                Unit(v.Gather * more, 20), Unit(v.Gather - v.Cycle / Math.Max(1, v.Loaded), 10), Unit(v.Clean + v.Eating, 16), Unit(v.Capacity, 8)
            }) x[i++] = side * f;
            return x;
        }

        // The fixed behaviour this replaces; kept as the training baseline and as a fallback without a model.
        internal static int Rule(WashView v)
            => v.Loaded >= v.Capacity || v.Clean == 0 || v.Clean < v.Demand || v.Dirty == 0 ? Start : Wait;
    }
}
