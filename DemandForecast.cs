using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ChefBot
{
    // Learns what guests of this restaurant actually order and how large their groups are.
    // An idle cook uses it to have the likeliest plates ready before the next order.
    internal sealed class DemandForecast
    {
        const float Memory = .95f;   // about twenty groups; follows a changing menu
        readonly Dictionary<string, float> counts = new Dictionary<string, float>();
        float groups, guests;
        internal float Guests => guests;
        internal float GroupSize => groups <= 0 ? 0 : guests / groups;
        internal float Share(string variant) => guests <= 0 || !counts.TryGetValue(variant, out float n) ? 0 : n / guests;

        internal void Observe(IEnumerable<string> orders)
        {
            var list = orders.ToList(); if (list.Count == 0) return;
            foreach (var key in counts.Keys.ToList()) { counts[key] *= Memory; if (counts[key] < .02f) counts.Remove(key); }
            groups = groups * Memory + 1; guests = guests * Memory + list.Count;
            foreach (var v in list) counts[v] = (counts.TryGetValue(v, out float n) ? n : 0) + 1;
        }
        // Chance that the next group orders this dish in any form. A dish nobody saw yet gets an even share of the menu.
        internal double Chance(int item, int menuSize)
        {
            string head = item + ":"; double seen = counts.Where(p => p.Key.StartsWith(head, StringComparison.Ordinal)).Sum(p => p.Value);
            double p1 = Math.Min(1, (seen + 1) / (guests + Math.Max(1, menuSize)));
            return 1 - Math.Pow(1 - p1, Math.Max(1, Math.Round(GroupSize)));
        }
        // Chance that the next group orders at least this many plates of one variant.
        internal double AtLeast(string variant, int wanted)
        {
            int n = Math.Max(1, (int)Math.Round(GroupSize)); double p = Math.Min(1, Share(variant)), miss = 0, term = Math.Pow(1 - p, n);
            if (wanted <= 0) return 1; if (wanted > n) return 0; if (p >= 1) return 1;
            for (int k = 0; k < wanted; k++) { miss += term; term *= (n - k) / (k + 1.0) * p / (1 - p); }
            return Math.Max(0, 1 - miss);
        }
        // The plate most likely to be used next, given what is already waiting on the counters.
        internal string Next(IEnumerable<string> possible, IDictionary<string, int> ready, double worth)
        {
            if (guests < 4) return null;
            string best = null; double chance = worth;
            foreach (var v in possible)
            {
                double c = AtLeast(v, (ready.TryGetValue(v, out int have) ? have : 0) + 1);
                if (c > chance) { chance = c; best = v; }
            }
            return best;
        }
        internal IEnumerable<string> Variants => counts.OrderByDescending(p => p.Value).Select(p => p.Key).ToList();

        internal void Save(string path)
        {
            var lines = new List<string> { "demand1\t" + Text(groups) + "\t" + Text(guests) };
            lines.AddRange(counts.Select(p => p.Key + "\t" + Text(p.Value)));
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
                f.counts[c[0]] = n;
            }
            return f;
        }
        static string Text(float v) => v.ToString("R", CultureInfo.InvariantCulture);
        static bool Number(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 0 && !float.IsInfinity(v);
    }
}
