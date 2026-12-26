using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ChefBot
{
    // A table orders more than once: soup first, the main course after it. Every course counts, each one only once.
    internal sealed class OrderRounds<T>
    {
        readonly HashSet<T> counted = new HashSet<T>();
        readonly Dictionary<T, int> courses = new Dictionary<T, int>();
        // Tables with open orders now. Returns those whose course was not counted yet.
        internal List<T> Fresh(IEnumerable<T> open)
        {
            var now = new HashSet<T>(open); counted.RemoveWhere(t => !now.Contains(t));   // all served: the next order is a new course
            var fresh = now.Where(t => counted.Add(t)).ToList();
            foreach (var t in fresh) courses[t] = Course(t) + 1;
            return fresh;
        }
        internal int Course(T table) => courses.TryGetValue(table, out int n) ? n : 0;
        // Tables that ordered once so far: whatever comes next, comes from them.
        internal List<T> OnFirst => courses.Where(p => p.Value == 1).Select(p => p.Key).ToList();
        internal void Clear() { counted.Clear(); courses.Clear(); }
    }

    // Learns what guests of this restaurant actually order and how large their groups are.
    // An idle cook uses it to have the likeliest plates ready before the next order.
    internal sealed class DemandForecast
    {
        const float Memory = .95f;   // about twenty groups; follows a changing menu
        readonly Dictionary<string, float> counts = new Dictionary<string, float>();
        // Guests seen since a dish came onto the menu. A new dish is not rare just because nobody could order it before.
        readonly Dictionary<int, float> offered = new Dictionary<int, float>();
        float groups, guests, starters;
        internal float Guests => guests;
        internal float GroupSize => groups <= 0 ? 0 : guests / groups;
        internal float Share(string variant) => guests <= 0 || !counts.TryGetValue(variant, out float n) ? 0 : n / guests;

        internal void Observe(IEnumerable<string> orders, IEnumerable<int> menu = null)
        {
            var list = orders.ToList(); if (list.Count == 0) return;
            foreach (var key in counts.Keys.ToList()) { counts[key] *= Memory; if (counts[key] < .02f) counts.Remove(key); }
            foreach (int dish in (menu ?? new int[0]).Distinct()) offered[dish] = Offered(dish) * Memory + list.Count;
            groups = groups * Memory + 1; guests = guests * Memory + list.Count;
            foreach (var v in list) counts[v] = (counts.TryGetValue(v, out float n) ? n : 0) + 1;
        }
        // Used for what comes after the first course: how many guests started, and how many of them ordered again.
        internal void Started(int party) => starters = starters * Memory + party;
        internal double Again => Math.Min(1, (guests + 1) / (starters + 2));
        internal double Later(string variant, int wanted, int eating) => AtLeast(Share(variant) * Again, wanted, eating);
        internal string NextLater(IEnumerable<string> possible, IDictionary<string, int> ready, int eating, double worth)
            => Best(possible, ready, worth, (v, n) => Later(v, n, eating));
        double Seen(int item) { string head = item + ":"; return counts.Where(p => p.Key.StartsWith(head, StringComparison.Ordinal)).Sum(p => p.Value); }
        float Offered(int item) => offered.TryGetValue(item, out float n) ? n : Seen(item) > 0 ? guests : 0;
        // Chance that the next group orders this dish in any form. A dish nobody saw yet gets an even share of the menu.
        internal double Chance(int item, int menuSize)
        {
            double p1 = Math.Min(1, (Seen(item) + 1) / ((offered.Count == 0 ? guests : Offered(item)) + Math.Max(1, menuSize)));
            return 1 - Math.Pow(1 - p1, Math.Max(1, Math.Round(GroupSize)));
        }
        // Chance that the next group orders at least this many plates of one variant.
        internal double AtLeast(string variant, int wanted) => AtLeast(Share(variant), wanted, Math.Max(1, (int)Math.Round(GroupSize)));
        static double AtLeast(double share, int wanted, int n)
        {
            double p = Math.Min(1, share), miss = 0, term = Math.Pow(1 - p, n);
            if (wanted <= 0) return 1; if (wanted > n) return 0; if (p >= 1) return 1;
            for (int k = 0; k < wanted; k++) { miss += term; term *= (n - k) / (k + 1.0) * p / (1 - p); }
            return Math.Max(0, 1 - miss);
        }
        // The plate most likely to be used next, given what is already waiting on the counters.
        internal string Next(IEnumerable<string> possible, IDictionary<string, int> ready, double worth) => Best(possible, ready, worth, AtLeast);
        string Best(IEnumerable<string> possible, IDictionary<string, int> ready, double worth, Func<string, int, double> chanceOf)
        {
            if (guests < 4) return null;
            string best = null; double chance = worth;
            foreach (var v in possible)
            {
                double c = chanceOf(v, (ready.TryGetValue(v, out int have) ? have : 0) + 1);
                if (c > chance) { chance = c; best = v; }
            }
            return best;
        }
        internal IEnumerable<string> Variants => counts.OrderByDescending(p => p.Value).Select(p => p.Key).ToList();

        internal void Save(string path)
        {
            var lines = new List<string> { "demand1\t" + Text(groups) + "\t" + Text(guests) };
            lines.AddRange(counts.Select(p => p.Key + "\t" + Text(p.Value)));
            lines.AddRange(offered.Select(p => "@" + p.Key + "\t" + Text(p.Value)));
            if (starters > 0) lines.Add("@0\t" + Text(starters));
            string temp = path + ".tmp"; File.WriteAllLines(temp, lines);
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }
        internal static DemandForecast Load(string path)
        {
            var f = new DemandForecast(); if (!File.Exists(path)) return f;
            var lines = File.ReadAllLines(path); var head = lines.Length == 0 ? new string[0] : lines[0].Split('\t');
            if (head.Length != 3 || head[0] != "demand1" || !Number(head[1], out f.groups) || !Number(head[2], out f.guests)) return new DemandForecast();
            foreach (var line in lines.Skip(1))
            {
                var c = line.Split('\t');
                if (c.Length != 2 || !Number(c[1], out float n)) return new DemandForecast();
                if (!c[0].StartsWith("@", StringComparison.Ordinal)) f.counts[c[0]] = n;
                else if (c[0] == "@0") f.starters = n;
                else if (int.TryParse(c[0].Substring(1), out int dish)) f.offered[dish] = n;
            }
            return f;
        }
        static string Text(float v) => v.ToString("R", CultureInfo.InvariantCulture);
        static bool Number(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 0 && !float.IsInfinity(v);
    }
}
