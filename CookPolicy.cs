using System;
namespace ChefBot
{
    internal static class CookPolicy
    {
        internal static float Outcome(bool success, float elapsed)
            => (success ? 1f : -.6f) - Math.Min(.4f, Math.Max(0f, elapsed) * .005f);
    }
}
