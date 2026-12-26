using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ChefBot
{
    // What worked, how long it took, and what else could be tried. Nothing here is final: every new
    // result fades the old ones, and a way that was not used for a while becomes worth another try.
    internal sealed class MethodMemory
    {
        const double Keep = .97, PriorWeight = 2;   // about thirty results; two real results outweigh the first guess
        const float FailCost = 10;
        sealed class Way { internal double N, Sum, Square, Good, GoodTime; }
        readonly Dictionary<string, Dictionary<string, Way>> all = new Dictionary<string, Dictionary<string, Way>>();

        Way Find(string context, string way) => all.TryGetValue(context, out var ways) && ways.TryGetValue(way, out var w) ? w : null;
        internal double Tries(string context, string way) => Find(context, way)?.N ?? 0;
        internal double Success(string context, string way) { var w = Find(context, way); return w == null || w.N <= 0 ? 1 : w.Good / w.N; }
        internal double Seconds(string context, string way) { var w = Find(context, way); return w == null || w.Good < .5 ? -1 : w.GoodTime / w.Good; }
        internal double Cost(string context, string way, double prior)
        { var w = Find(context, way); return w == null ? prior : (prior * PriorWeight + w.Sum) / (PriorWeight + w.N); }

        internal void Observe(string context, string way, double seconds, bool ok)
        {
            if (!LearningSwitch.On && !context.StartsWith("step:", StringComparison.Ordinal)) return;
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return;
            if (!all.TryGetValue(context, out var ways)) all[context] = ways = new Dictionary<string, Way>();
            foreach (var old in ways.Values) { old.N *= Keep; old.Sum *= Keep; old.Square *= Keep; old.Good *= Keep; old.GoodTime *= Keep; }
            if (!ways.TryGetValue(way, out var w)) ways[way] = w = new Way();
            double cost = seconds + (ok ? 0 : FailCost);
            w.N++; w.Sum += cost; w.Square += cost * cost;
            if (ok) { w.Good++; w.GoodTime += seconds; }
        }
        // Something that came out later: this way was part of what went wrong. No new try, only a worse result for the old one.
        internal void Blame(string context, string way, double cost)
        {
            if (!LearningSwitch.On) return;
            if (double.IsNaN(cost) || double.IsInfinity(cost) || cost <= 0) return;
            var w = Find(context, way); if (w == null || w.N <= 0) { Observe(context, way, cost, true); return; }
            double old = w.Sum / w.N; w.Sum += cost; w.Square += 2 * old * cost + cost * cost;
        }
        // A choice right before a table was lost had more to do with it than one long before.
        internal static double Share(double age, double reach) => age < 0 || age >= reach ? 0 : 1 - age / reach;
        // Waiting is not the same for everybody: a guest who is about to leave weighs several fresh ones.
        internal static float Urgency(float patience) => 1 + 3 * (1 - Math.Max(0, Math.Min(1, patience))) * (1 - Math.Max(0, Math.Min(1, patience)));

        // The cheapest way, giving credit to ways that are still uncertain. prior = best guess before anything was seen.
        internal int Choose(string context, IList<string> ways, IList<double> prior, double curiosity = 1)
        {
            if (ways.Count < 2) return 0;
            if (!LearningSwitch.On) curiosity = 0;
            double total = ways.Sum(x => Tries(context, x)), spread = curiosity * Spread(context); int best = 0; double low = double.MaxValue;
            for (int i = 0; i < ways.Count; i++)
            {
                double value = Cost(context, ways[i], prior[i]) - spread * Math.Sqrt(Math.Log(1 + total) / (PriorWeight + Tries(context, ways[i])));
                if (value < low - 1e-9) { low = value; best = i; }
            }
            return best;
        }
        // Both ways are cheap to try: measure each one before trusting any guess. A way whose results have faded is measured again.
        internal int ChooseMeasured(string context, IList<string> ways, IList<double> prior, double curiosity = 1)
        {
            if (!LearningSwitch.On) return Choose(context, ways, prior, 0);
            int untried = -1;
            for (int i = 0; i < ways.Count; i++) if (Tries(context, ways[i]) < .5 && (untried < 0 || prior[i] < prior[untried])) untried = i;
            return untried >= 0 ? untried : Choose(context, ways, prior, curiosity);
        }
        // A prior may only say how much worse one way is than another. The level both share (a busy day, slow guests)
        // is learned from whatever was tried, so a tried way does not look bad next to an untried one.
        internal IList<double> OnSameLevel(string context, IList<string> ways, IList<double> prior)
        {
            double n = 0, above = 0;
            for (int i = 0; i < ways.Count; i++) { var w = Find(context, ways[i]); if (w == null) continue; n += w.N; above += w.Sum - w.N * prior[i]; }
            return n <= 0 ? prior : prior.Select(p => Math.Max(0, p + above / n)).ToList();
        }
        // How much results of one way differ between tries.
        double Spread(string context)
        {
            if (!all.TryGetValue(context, out var ways)) return 0;
            double n = 0, sum = 0;
            foreach (var w in ways.Values) if (w.N > 0) { n += w.N; sum += Math.Max(0, w.Square - w.Sum * w.Sum / w.N); }
            return n <= 0 ? 0 : Math.Max(.3, Math.Sqrt(sum / n));
        }
        // Extra cost for a recipe step that keeps failing, so the planner looks for another route. Fades with every load.
        internal float Trouble(string context, string way)
        {
            var w = Find(context, way); if (w == null) return 0;
            double failed = w.N - w.Good;
            return failed < 2 || w.Good / w.N > .4 ? 0 : (float)Math.Min(12, 3 * failed);
        }
        internal IEnumerable<string> Lines(string start) => all.Where(c => c.Key.StartsWith(start, StringComparison.Ordinal)).OrderBy(c => c.Key, StringComparer.Ordinal)
            .Select(c => c.Key + " " + string.Join(" ", c.Value.OrderByDescending(w => w.Value.N).Select(w => w.Key + "=" + (w.Value.Sum / Math.Max(.001, w.Value.N)).ToString("F1", CultureInfo.InvariantCulture)
                + "s/n" + w.Value.N.ToString("F1", CultureInfo.InvariantCulture) + "/ok" + (100 * w.Value.Good / Math.Max(.001, w.Value.N)).ToString("F0", CultureInfo.InvariantCulture) + "%")));

        // After a day that was not finished. The best way of each question keeps its result in full. A new way that was slower or
        // mostly failed is not kept as experience: only a faint note stays, so it is neither used nor tried again at once.
        // before = the memory of that morning; what was known then keeps following the measurements.
        internal int KeepEfficient(MethodMemory before)
        {
            const double Note = .6; int faded = 0;
            foreach (var c in all)
            {
                double best = c.Value.Values.Where(w => w.N >= .5 && w.Good / w.N >= .5).Select(w => w.Sum / w.N).DefaultIfEmpty(double.MaxValue).Min();
                foreach (var p in c.Value)
                {
                    var w = p.Value; if (w.N <= Note || before.Find(c.Key, p.Key) != null) continue;
                    if (w.Good / w.N >= .5 && w.Sum / w.N <= best + 1e-9) continue;
                    double s = Note / w.N; w.N *= s; w.Sum *= s; w.Square *= s; w.Good *= s; w.GoodTime *= s; faded++;
                }
            }
            return faded;
        }
        internal MethodMemory Copy()
        {
            var m = new MethodMemory();
            foreach (var c in all) m.all[c.Key] = c.Value.ToDictionary(w => w.Key, w => new Way { N = w.Value.N, Sum = w.Value.Sum, Square = w.Value.Square, Good = w.Value.Good, GoodTime = w.Value.GoodTime });
            return m;
        }
        // Experience from another kitchen counts for less, so new results overrule it quickly.
        internal void Weaken(double share)
        { foreach (var ways in all.Values) foreach (var w in ways.Values) { w.N *= share; w.Sum *= share; w.Square *= share; w.Good *= share; w.GoodTime *= share; } }
        internal void Save(string path)
        {
            var lines = new List<string> { "methods1" };
            foreach (var c in all) foreach (var w in c.Value)
                if (w.Value.N > .05) lines.Add(string.Join("\t", new[] { c.Key, w.Key }.Concat(new[] { w.Value.N, w.Value.Sum, w.Value.Square, w.Value.Good, w.Value.GoodTime }.Select(v => v.ToString("R", CultureInfo.InvariantCulture)))));
            string temp = path + ".tmp"; File.WriteAllLines(temp, lines);
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }
        internal static MethodMemory Load(string path)
        {
            var m = new MethodMemory(); if (!File.Exists(path)) return m;
            var lines = File.ReadAllLines(path); if (lines.Length == 0 || lines[0] != "methods1") return m;
            foreach (var line in lines.Skip(1))
            {
                var c = line.Split('\t'); var v = new double[5];
                if (c.Length != 7 || Enumerable.Range(0, 5).Any(i => !double.TryParse(c[i + 2], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]) || !(v[i] >= 0) || double.IsInfinity(v[i]))) return new MethodMemory();
                // A failure from an earlier day counts half: the kitchen may have changed since.
                double failed = Math.Max(0, v[0] - v[3]), forget = failed / 2;
                if (!m.all.TryGetValue(c[0], out var ways)) m.all[c[0]] = ways = new Dictionary<string, Way>();
                double left = v[0] <= 0 ? 0 : (v[0] - forget) / v[0];
                ways[c[1]] = new Way { N = v[0] - forget, Sum = v[1] * left, Square = v[2] * left, Good = v[3], GoodTime = v[4] };
            }
            return m;
        }
    }
}
