// JobTrainer.exe train recipes.tsv output.bin rounds seed [start.bin]   |   JobTrainer.exe compare recipes.tsv policy.bin days
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
namespace ChefBot
{
    internal static class JobTrainer
    {
        // Every fourth dish is never trained on, so the gate measures dishes the policy has not seen.
        static bool HeldOut(string name) { uint h = 17; foreach (char c in name) h = unchecked(h * 31 + c); return h % 4 == 0; }
        static DaySetup Setup(List<Recipe> all, int seed, bool held, int stations = 0)
        {
            var r = new Random(unchecked(seed * 7919 + 13)); var names = all.Select(x => x.Name).Distinct().Where(n => HeldOut(n) == held).ToList();
            var menu = Enumerable.Range(0, 1 + r.Next(3)).Select(_ => names[r.Next(names.Count)]).Distinct().ToList();
            return new DaySetup { Seed = seed, Stations = stations, Groups = 6 + r.Next(8), Load = .8f + 1.3f * (float)r.NextDouble(), Menu = all.Where(x => menu.Contains(x.Name)).ToList() };
        }
        static JobPolicy.Step Fixed(int a, float[][] x) => new JobPolicy.Step { X = x, Action = a };
        static Func<List<JobOption>, float[][], JobPolicy.Step> Player(string kind, JobPolicy p, int seed)
        {
            var r = new Random(seed);
            switch (kind)
            {
                case "rule": return (o, x) => Fixed(JobPolicy.Rule(o), x);
                case "random": return (o, x) => Fixed(r.Next(o.Count), x);
                // What the mod did before: finish one plate at a time, most impatient table first.
                case "serial": return (o, x) => Fixed(Enumerable.Range(0, o.Count).OrderBy(i => o[i].Kind == JobKind.Finish ? 0 : 1).ThenBy(i => o[i].Patience).First(), x);
                case "sample": return (o, x) => p.Choose(x, r.NextDouble());
                default: return (o, x) => p.Choose(x, -1);
            }
        }
        sealed class Total { internal double Win, Served, Burned, Wait; }
        static Total Measure(List<Recipe> all, string kind, JobPolicy p, int from, int days, bool held, int stations = 0)
        {
            var s = new DayScore[days];
            Parallel.For(0, days, i => s[i] = JobKitchenSim.Run(Setup(all, from + i, held, stations), Player(kind, p, i)));
            return new Total { Win = 100.0 * s.Count(x => x.Won) / days, Served = 100.0 * s.Sum(x => x.Served) / s.Sum(x => x.Plates), Burned = s.Average(x => x.Burned), Wait = s.Sum(x => x.Waited) / Math.Max(1, s.Sum(x => x.Served)) };
        }
        static void Show(string name, Total t) => Console.WriteLine("{0,-10} won {1,5:F1}%  served {2,5:F1}%  burned/day {3:F2}  wait/plate {4:F0}s", name, t.Win, t.Served, t.Burned, t.Wait);
        static int Main(string[] a)
        {
            var all = Recipe.Load(a[1]);
            if (a[0] == "compare")
            {
                JobPolicy p; using (var f = File.OpenRead(a[2])) p = JobPolicy.Load(f); int days = int.Parse(a[3]);
                foreach (bool held in new[] { false, true })
                {
                    Console.WriteLine(held ? "-- dishes never used in training" : "-- training dishes, new days");
                    foreach (var k in new[] { "random", "serial", "rule", "policy" }) Show(k, Measure(all, k, p, 50000000, days, held));
                }
                foreach (int hobs in new[] { 1, 2, 3, 4 })
                {
                    Console.WriteLine("-- unseen dishes, " + hobs + " station(s)");
                    foreach (var k in new[] { "serial", "rule", "policy" }) Show(k, Measure(all, k, p, 50000000, days, true, hobs));
                }
                // Gate: unseen dishes, unseen days, must beat the better of the two fixed methods.
                double rule = Math.Max(Measure(all, "rule", p, 50000000, days, true).Win, Measure(all, "serial", p, 50000000, days, true).Win), mine = Measure(all, "policy", p, 50000000, days, true).Win;
                Console.WriteLine(mine > rule ? "ACCEPT" : "REJECT"); return mine > rule ? 0 : 3;
            }
            int rounds = int.Parse(a[3]), seed = int.Parse(a[4]); var policy = new JobPolicy(seed) { Rate = .002f };
            var shown = new List<JobPolicy.Step>();
            for (int i = 0; i < 400; i++) JobKitchenSim.Run(Setup(all, 1000000 + i, false), Player("rule", null, i), shown);
            var rng = new Random(seed); bool tune = a.Length > 5;   // keep what an accepted model already knows
            if (tune) using (var f = File.OpenRead(a[5])) policy = JobPolicy.Load(f);
            else for (int e = 0; e < 1500; e++) policy.Imitate(Enumerable.Range(0, 128).Select(_ => shown[rng.Next(shown.Count)]).ToList());
            Show(tune ? "start" : "imitation", Measure(all, "policy", policy, 20000000, 300, false));
            policy.Rate = .0004f; double best = -1;
            for (int n = 1; n <= rounds; n++)
            {
                const int days = 192; var traces = new List<JobPolicy.Step>[days]; int start = 2000000 + n * 1000 + seed * 7; 
                Parallel.For(0, days, i => { traces[i] = new List<JobPolicy.Step>(); JobKitchenSim.Run(Setup(all, start + i, false), Player("sample", policy, start + i), traces[i]); JobPolicy.Finish(traces[i]); });
                policy.Rate = (tune ? .0002f : .0004f) * (1 - .8f * n / rounds); policy.Entropy = (tune ? .004f : .01f) * (1 - .9f * n / rounds);
                float kl = policy.Update(traces.SelectMany(t => t).ToList(), n);
                if (n % 20 != 0 && n != rounds) continue;
                var v = Measure(all, "policy", policy, 20000000, 1200, false); string mark = "";
                if (v.Win + v.Served * .1 > best) { best = v.Win + v.Served * .1; policy.Save(a[2]); mark = " *"; }
                Console.WriteLine("round {0} kl {1:F4} won {2:F1}% served {3:F1}% burned {4:F2}{5}", n, kl, v.Win, v.Served, v.Burned, mark);
            }
            return 0;
        }
    }
}
