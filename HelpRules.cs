namespace ChefBot
{
    // When free hands may join the cooking. No dish is named here; whether it pays off is measured.
    internal static class HelpRules
    {
        internal static readonly string[] Ways = { "help", "leave" };
        internal static string Context(float patience, bool cookBusy) => "help:" + (patience < .35f ? "urgent" : "calm") + ":" + (cookBusy ? "busy" : "free");
        // First guess only, in guest seconds: a cook with full hands gains more.
        internal static double[] Prior(bool cookBusy) => new double[] { 0, cookBusy ? 15 : 5 };
        // Guests wait longer in a full shop whoever helps: quiet and busy moments are judged apart.
        internal static string PartsContext(int openOrders) => "help:parts:" + (openOrders <= 0 ? "quiet" : openOrders <= 3 ? "some" : "many");
        // Two of each part lie ready; with orders open more, but never a counter full.
        internal static int PartsWanted(int openOrders) => System.Math.Min(3, 2 + openOrders);
        internal const float Longest = 16, LongestPart = 30;   // nobody waits for a part made ahead
        internal static bool PotMayTake(int freePasses, bool ordered) => freePasses >= 2 || (freePasses == 1 && ordered);
        internal static bool Near(int steps) => steps <= 12;   // from further away the time is over before the pot is on
        // A second pot may go only when the others still cover what is ordered.
        internal static bool SparePot(int copies, int portions, int ordered) => copies > 1 && (copies - 1) * portions >= ordered;
        internal static bool Sooner(int helperSteps, int cookSteps) => helperSteps < cookSteps;
        // Food that can burn stays with the one who watches it.
        internal static bool Safe(float burn) => burn <= 0;
        internal static readonly string[] PotWays = { "one-each", "double" };
        internal static string PotContext(double chance) => "pots:" + (chance >= .6 ? "one-dish" : chance >= .4 ? "favourite" : "mixed");
        // First guess in guest seconds a minute: the more guests want the same dish, the sooner one pot runs dry.
        internal static double[] PotPrior(double chance) => chance >= .5 ? new[] { 40 * (chance - .4), 0 } : new[] { 0, 40 * (.6 - chance) };
        // The order is exactly what comes out of the pot: nothing on it, nothing beside it.
        internal static bool NoPlating(int item, int extra, System.Collections.Generic.ICollection<int> parts, System.Collections.Generic.ICollection<int> sides)
        {
            if (extra != 0 || (sides != null && sides.Count > 0)) return false;
            if (parts != null) foreach (int p in parts) if (p != 0 && p != item) return false;
            return true;
        }
        internal static int FromPot(int wanted, int plates, int left) => System.Math.Max(0, System.Math.Min(wanted - plates, left));
        // Who steps aside: the helper always does, except when it carries food and the cook's hands are empty.
        internal static bool HelperLeaves(bool helperLoaded, bool cookLoaded) => !helperLoaded || cookLoaded;
    }
}
