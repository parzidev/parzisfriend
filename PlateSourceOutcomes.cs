using System.Collections.Generic;

namespace ChefBot
{
    // A failed grab is evidence about this source in this stock state, not a
    // permanent ranking. Restocking or a short retry interval makes it eligible.
    public sealed class PlateSourceOutcomes<T>
    {
        readonly Dictionary<T, (int count, float retry)> failures = new Dictionary<T, (int, float)>();
        public bool Available(T source, int count, float now) => count > 0
            && (!failures.TryGetValue(source, out var f) || f.count != count || now >= f.retry);
        public void Observe(T source, int count, bool success, float now)
        {
            if (success) failures.Remove(source);
            else failures[source] = (count, now + 3f);
        }
    }
}
