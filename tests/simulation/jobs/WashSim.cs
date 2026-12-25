// WashSim.exe train out.bin rounds seed [old|full] | compare model.bin days
// One kitchen, one machine, a limited set of plates. Sizes and speeds change every day so no single
// loading threshold can be memorised. Times are estimates, not a replay of the game.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
namespace ChefBot
{
    internal sealed class WashScore { internal bool Won; internal float Blocked; internal int Meals, Starts, Partial; }
    internal sealed class WashSim
    {
        sealed class Group { internal float At, Left, Eats; internal int Size, Unmade; internal bool Eating, Gone; }
        readonly Random r; readonly List<Group> groups = new List<Group>();
        readonly int cap; readonly float cycle, gather, unload, press, pace, patience;
        int clean, dirty, loaded, washed; float now, run = -1, meal, reward; bool held, lost; readonly WashScore score = new WashScore();
        WashSim(int seed)
        {
            r = new Random(seed); float U(float a, float b) => a + (b - a) * (float)r.NextDouble();
            cap = new[] { 2, 3, 4, 4, 4, 4, 6, 8 }[r.Next(8)]; cycle = U(5, 16); gather = U(1.5f, 7); unload = U(.6f, 2.2f); press = U(.4f, 1.8f);
            pace = U(3, 11); patience = U(55, 110); clean = 3 + r.Next(14); float t = 2, load = U(.7f, 1.35f);
            for (int i = 8 + r.Next(10); i > 0; i--) { int n = 1 + r.Next(5); groups.Add(new Group { At = t, Size = n, Unmade = n, Left = patience, Eats = U(8, 22) }); t += n * pace / load * U(.5f, 1.5f); }
        }
        int Demand => groups.Where(g => !g.Gone && !g.Eating && g.At <= now).Sum(g => g.Unmade);
        void Pass(float s)
        {
            for (float end = now + s; now < end && !lost;)
            {
                float d = Math.Min(.25f, end - now); now += d;
                if (run >= 0 && (run -= d) < 0) { washed = loaded; loaded = 0; }
                bool blocked = false;
                foreach (var g in groups.Where(g => !g.Gone && g.At <= now))
                {
                    if (g.Eating) { if ((g.Eats -= d) <= 0) { g.Gone = true; dirty += g.Size; } continue; }
                    if ((g.Left -= d) <= 0) { lost = true; reward -= 3; return; }
                }
                var next = groups.FirstOrDefault(g => !g.Gone && !g.Eating && g.At <= now && g.Unmade > 0);
                if (next == null) continue;
                if (meal < pace) meal += d;
                if (meal < pace) continue;
                if (clean == 0) blocked = true;
                else { clean--; meal = 0; score.Meals++; next.Left = Math.Min(patience, next.Left + .15f * patience); if (--next.Unmade == 0) next.Eating = true; }
                if (blocked) { score.Blocked += d; reward -= .04f * d; }
            }
        }
        internal static WashScore Run(int seed, Func<WashView, JobPolicy.Step> decide, List<JobPolicy.Step> trace = null)
        {
            var k = new WashSim(seed); JobPolicy.Step last = null; float at = 0;
            void Settle() { if (last != null) { last.Reward = k.reward; last.Seconds = k.now - at; } k.reward = 0; at = k.now; }
            while (!k.lost && k.groups.Any(g => !g.Gone && !g.Eating) && k.now < 2000)
            {
                if (k.washed > 0) { k.Pass(k.unload); k.washed--; k.clean++; continue; }
                if (k.run >= 0) { if (!k.held && k.dirty > 0) { k.Pass(k.gather); if (k.dirty > 0) { k.dirty--; k.held = true; } } else k.Pass(.25f); continue; }
                if (k.held) { k.Pass(.3f); k.held = false; k.loaded++; continue; }
                bool start = k.loaded >= k.cap;
                var v = new WashView { Loaded = k.loaded, Capacity = k.cap, Clean = k.clean, Demand = k.Demand, Dirty = k.dirty, Gather = k.gather, Cycle = k.cycle, Eating = k.groups.Where(g => g.Eating && !g.Gone).Sum(g => g.Size) };
                if (WashStart.Choice(v)) { Settle(); var s = decide(v); trace?.Add(s); last = s; start = s.Action == WashStart.Start; }
                if (start) { k.score.Starts++; if (k.loaded < k.cap) k.score.Partial++; k.Pass(k.press); k.run = k.cycle; }
                else if (k.dirty > 0) { k.Pass(k.gather); if (k.dirty > 0) { k.dirty--; k.held = true; } }
                else k.Pass(1);
            }
            if (!k.lost) k.reward += .5f;
            Settle(); k.score.Won = !k.lost; return k.score;
        }
        static JobPolicy.Step Fixed(int a, WashView v) => new JobPolicy.Step { X = WashStart.Features(v), Action = a };
        static Func<WashView, JobPolicy.Step> Player(string kind, JobPolicy p, int seed)
        {
            var r = new Random(seed);
            switch (kind)
            {
                case "old": return v => Fixed(WashStart.Rule(v), v);
                case "always": return v => Fixed(WashStart.Start, v);
                case "full": return v => Fixed(v.Dirty == 0 && v.Eating == 0 || v.Clean == 0 && v.Dirty == 0 ? WashStart.Start : WashStart.Wait, v);
                case "sample": return v => p.Choose(WashStart.Features(v), r.NextDouble());
                default: return v => p.Choose(WashStart.Features(v), -1);
            }
        }
        static (double win, double blocked, double partial) Measure(string kind, JobPolicy p, int from, int days, bool show)
        {
            var s = new WashScore[days]; Parallel.For(0, days, i => s[i] = Run(from + i, Player(kind, p, i)));
            var m = (100.0 * s.Count(x => x.Won) / days, (double)s.Sum(x => x.Blocked) / Math.Max(1, s.Sum(x => x.Meals)), 100.0 * s.Sum(x => x.Partial) / Math.Max(1, s.Sum(x => x.Starts)));
            if (show) Console.WriteLine("{0,-8} won {1,5:F1}%  plate wait/meal {2:F2}s  partial starts {3:F0}%", kind, m.Item1, m.Item2, m.Item3);
            return m;
        }
        static int Main(string[] a)
        {
            if (a[0] == "compare")
            {
                JobPolicy p; using (var f = File.OpenRead(a[1])) p = JobPolicy.Load(f); int days = int.Parse(a[2]);
                var fixedOnes = new[] { "old", "always", "full" }.Select(k => Measure(k, p, 70000000, days, true)).ToList(); var mine = Measure("policy", p, 70000000, days, true);
                bool ok = fixedOnes.All(f => mine.win >= f.win && mine.blocked <= f.blocked); Console.WriteLine(ok ? "ACCEPT" : "REJECT"); return ok ? 0 : 3;
            }
            int rounds = int.Parse(a[2]), seed = int.Parse(a[3]); var net = new JobPolicy(seed) { Rate = .002f }; var rng = new Random(seed); var shown = new List<JobPolicy.Step>();
            for (int i = 0; i < 400; i++) Run(1000000 + i, Player(a.Length > 4 ? a[4] : "old", null, i), shown);
            for (int e = 0; e < 600; e++) net.Imitate(Enumerable.Range(0, 128).Select(_ => shown[rng.Next(shown.Count)]).ToList());
            double best = double.NegativeInfinity;
            for (int n = 1; n <= rounds; n++)
            {
                const int days = 256; var t = new List<JobPolicy.Step>[days]; int start = 2000000 + n * 1000 + seed * 7;
                Parallel.For(0, days, i => { t[i] = new List<JobPolicy.Step>(); Run(start + i, Player("sample", net, start + i), t[i]); JobPolicy.Finish(t[i]); });
                net.Rate = .0012f * (1 - .8f * n / rounds); net.Entropy = .01f * (1 - .9f * n / rounds); net.Update(t.SelectMany(x => x).ToList(), n);
                if (n % 20 != 0 && n != rounds) continue;
                var v = Measure("policy", net, 20000000, 1200, false); double value = v.win - 4 * v.blocked; string mark = "";
                if (value > best) { best = value; net.Save(a[1]); mark = " *"; }
                Console.WriteLine("round {0} won {1:F1}% plate wait/meal {2:F2}s partial {3:F0}%{4}", n, v.win, v.blocked, v.partial, mark);
            }
            return 0;
        }
    }
}
