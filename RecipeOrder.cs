using System;
using System.Collections.Generic;
using System.Linq;

namespace ChefBot
{
    // Assigns a customer's components to the ingredient sets of one recipe step.
    // Repeated items are separate requests: a giant sandwich may ask for lettuce twice.
    internal static class RecipeOrder
    {
        internal sealed class Slot { internal int Need, Max; internal List<int> Members; }

        // Returns the chosen members per slot, or null when this step cannot meet the order.
        // Requests that belong to another step (a topping baked earlier) are left alone.
        internal static List<int>[] Allocate(IList<Slot> slots, IList<int> wanted, Func<int, int, bool> same,
            Func<int, float> cost, float impossible)
        {
            var picked = slots.Select(_ => new List<int>()).ToArray();
            var tokens = (wanted ?? new List<int>()).Where(w => slots.Any(s => s.Members.Any(m => same(m, w)))).ToList();
            // The most constrained request first keeps the search short.
            tokens = tokens.OrderBy(w => slots.Count(s => s.Members.Any(m => same(m, w)))).ToList();
            List<int>[] best = null; float bestCost = float.PositiveInfinity; int steps = 0;

            bool Left(int slot, int member) => picked[slot].Count(p => p == member) < slots[slot].Members.Count(m => m == member);
            int Member(int slot, int token)
            {
                int found = 0; float least = impossible;
                // Raw and cooked forms of one ingredient share a set; only one of them fills a request.
                foreach (int m in slots[slot].Members.Distinct())
                {
                    if (!same(m, token) || !Left(slot, m)) continue;
                    float c = cost(m); if (c >= impossible) continue;
                    if (m == token) return m;
                    if (c < least) { least = c; found = m; }
                }
                return found;
            }
            bool Fill(out List<int>[] full, out float total, out int extra)
            {
                full = picked.Select(p => p.ToList()).ToArray(); total = 0; extra = 0;
                for (int i = 0; i < slots.Count; i++)
                {
                    var spare = slots[i].Members.ToList();
                    foreach (int p in full[i]) spare.Remove(p);
                    foreach (int m in spare.Where(m => cost(m) < impossible).OrderBy(cost))
                    {
                        if (full[i].Count >= slots[i].Need) break;
                        full[i].Add(m); extra++;
                    }
                    if (full[i].Count < slots[i].Need) return false;
                    total += full[i].Sum(cost);
                }
                return true;
            }
            void Search(int t)
            {
                if (++steps > 20000) return;
                if (t == tokens.Count)
                {
                    if (!Fill(out var full, out float total, out int extra)) return;
                    total += extra * 1000f;   // never add something nobody asked for when an exact split exists
                    if (total < bestCost) { bestCost = total; best = full; }
                    return;
                }
                for (int i = 0; i < slots.Count; i++)
                {
                    if (picked[i].Count >= slots[i].Max) continue;
                    int m = Member(i, tokens[t]); if (m == 0) continue;
                    picked[i].Add(m); Search(t + 1); picked[i].RemoveAt(picked[i].Count - 1);
                }
            }
            Search(0);
            return best;
        }

        // Does stocked food hold exactly the choices this order made? Fixed ingredients need no check.
        internal static bool ContentsFit(IList<Slot> slots, IList<int> chosen, IList<int> actual, Func<int, int, bool> same)
        {
            if (actual.Count <= 1) return true;
            foreach (var s in slots)
            {
                if (s.Need >= s.Members.Count) continue;
                foreach (int m in s.Members.Distinct())
                    if (chosen.Any(c => same(c, m)) != actual.Any(c => same(c, m))) return false;
            }
            return true;
        }
    }
}
