using System;
using System.Collections.Generic;

namespace ChefBot
{
    // Rebuild from live demand and uniquely allocated stock on each planning pass.
    public sealed class PortionPlan<T>
    {
        readonly Dictionary<T, int> demand = new Dictionary<T, int>();
        readonly Dictionary<T, int> stock = new Dictionary<T, int>();
        static int Add(int a, int b) => (int)Math.Min(int.MaxValue, (long)a + b);
        static void Record(Dictionary<T, int> values, T key, int count)
        {
            if (count < 0) throw new ArgumentOutOfRangeException(nameof(count));
            int previous;
            values.TryGetValue(key, out previous);
            values[key] = Add(previous, count);
        }
        public void Demand(T key, int count = 1) => Record(demand, key, count);
        public void Supply(T key, int portions = 1) => Record(stock, key, portions);
        public int Needed(T key) { int value; return demand.TryGetValue(key, out value) ? value : 0; }
        public int Missing(T key)
        {
            int value; stock.TryGetValue(key, out value);
            return Math.Max(0, Needed(key) - value);
        }
        public int Batches(T key, int capacity) => BatchCount(Missing(key), 0, capacity);
        public bool Covered
        {
            get { foreach (var key in demand.Keys) if (Missing(key) > 0) return false; return true; }
        }
        public int BatchesNeeded(int capacity)
        {
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            int total = 0;
            foreach (var key in demand.Keys) total = Add(total, Batches(key, capacity));
            return total;
        }
        public static int BatchCount(int demand, int stock, int capacity)
        {
            if (demand < 0) throw new ArgumentOutOfRangeException(nameof(demand));
            if (stock < 0) throw new ArgumentOutOfRangeException(nameof(stock));
            if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
            long missing = Math.Max(0L, (long)demand - stock);
            return (int)((missing + capacity - 1L) / capacity);
        }
    }
}
