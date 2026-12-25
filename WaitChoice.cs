using System;
using System.Collections.Generic;

namespace ChefBot
{
    // Describes "stand here or do something else meanwhile" without naming a dish.
    internal static class WaitChoice
    {
        internal static string Context(float wait, float hands, float patience, bool plate)
            => "idle:" + (wait < 6 ? "short" : wait < 14 ? "middle" : "long") + ":" + (hands <= wait ? "fits" : hands <= wait + 8 ? "late" : "far")
                + ":" + (patience < .35f ? "urgent" : "calm") + ":" + (plate ? "plate" : "stock");
        internal const float Fetch = 3f;   // time to bring what goes into a pot
        // A pot that needs the cook now ends the wait. One that was already done when the wait was chosen does not.
        internal static bool Due(float leftBefore, float leftNow) => leftBefore > Fetch && leftNow <= Fetch;
        // First guess in guest seconds: work makes this table late, standing wastes work that must be done anyway.
        internal static IList<double> Prior(float wait, float hands, float patience)
            => new List<double> { Math.Max(0, hands - wait) * (patience < .35f ? 3 : 1), .5 * Math.Min(wait, hands) };
    }
}
