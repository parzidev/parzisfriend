// Kitchen day built from the game's own recipes (recipes.tsv). Walking speed, stations, patience and
// arrivals vary per day so a policy cannot memorise one kitchen. Times are estimates, not a replay.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
namespace ChefBot
{
    internal sealed class Recipe
    {
        internal sealed class Part { internal int Walks, Portions; internal float Work, Cook, Burn; internal int[] Needs; internal uint Key; }
        internal string Name; internal Part[] Parts;
        internal static List<Recipe> Load(string path) => File.ReadAllLines(path).Select(l => l.Split('\t')).Select(c => new Recipe
        {
            Name = c[0],
            Parts = c[1].Split('|').Select(s => s.Split(';')).Select(f => new Part
            {
                Walks = int.Parse(f[0]), Work = F(f[1]), Cook = F(f[2]), Burn = F(f[3]), Portions = int.Parse(f[4]),
                Needs = f[5] == "" ? new int[0] : f[5].Split(',').Select(int.Parse).ToArray(), Key = uint.Parse(f[6])
            }).ToArray()
        }).ToList();
        static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);
    }
    internal sealed class DaySetup
    {
        internal List<Recipe> Menu; internal int Seed, Groups = 10, Stations; internal float Load = 1;   // Stations 0 = any of 1 to 4
    }
    internal sealed class DayScore { internal bool Won; internal int Plates, Served, Burned, Groups, Finished, Decisions; internal float Clock, Waited; }
    internal sealed class JobKitchenSim
    {
        sealed class Table { internal float Arrival, Start, Left; internal List<Recipe> Missing = new List<Recipe>(); internal bool Done; internal int Size; }
        sealed class Job { internal Recipe.Part Part; internal float Ready, Burns; }   // Burns = +inf when it never does
        sealed class Choice { internal JobOption View; internal Action Do; }
        readonly Random r; readonly float walk, speed; readonly int stations;
        readonly List<Table> tables = new List<Table>(); readonly List<Job> running = new List<Job>();
        readonly Dictionary<uint, int> stock = new Dictionary<uint, int>();
        float now, reward; bool lost; readonly DayScore score = new DayScore();

        JobKitchenSim(DaySetup d)
        {
            r = new Random(d.Seed); walk = .9f + 1.1f * (float)r.NextDouble(); stations = d.Stations > 0 ? d.Stations : 1 + r.Next(4);
            speed = new[] { .75f, 1f, 1f, 1.5f, 2f }[r.Next(5)];
            float t = 0; float effort = d.Menu.Average(m => Hands(m)) ;
            for (int i = 0; i < d.Groups; i++)
            {
                int size = 1 + r.Next(4); var table = new Table { Arrival = t, Size = size, Start = 70 + 60 * (float)r.NextDouble() + effort * .8f };
                table.Left = table.Start;
                for (int n = 0; n < size; n++) table.Missing.Add(d.Menu[r.Next(d.Menu.Count)]);
                tables.Add(table); score.Plates += size;
                t += (.5f + (float)r.NextDouble()) * 2.5f * effort / Math.Max(.2f, d.Load);
            }
            score.Groups = d.Groups;
        }
        float Hands(Recipe m) => m.Parts.Sum(p => (p.Walks * walk + p.Work) / Math.Max(1, Math.Min(3, p.Portions)));
        int Stock(uint k) => stock.TryGetValue(k, out int n) ? n : 0;

        // Clock, patience and food on the hob all move together; nothing pauses while the chef is busy.
        void Pass(float s)
        {
            float end = now + s;
            while (now < end && !lost)
            {
                float step = Math.Min(.5f, end - now); now += step;
                for (int i = running.Count - 1; i >= 0; i--)
                    if (now > running[i].Burns) { running.RemoveAt(i); score.Burned++; reward -= .4f; }
                foreach (var t in tables)
                {
                    if (t.Done || t.Arrival > now) continue;
                    t.Left -= step; score.Waited += step; reward -= .0015f * step;
                    if (t.Left <= 0) { lost = true; reward -= 3; return; }
                }
            }
        }
        // Without asking for new work: how long until this part is in hand, and what the chef does meanwhile.
        void Obtain(Recipe m, int i)
        {
            if (lost) return;
            var p = m.Parts[i];
            if (Stock(p.Key) > 0) { stock[p.Key]--; return; }
            var hot = running.Where(j => j.Part.Key == p.Key).OrderBy(j => j.Ready).FirstOrDefault();
            if (hot == null)
            {
                foreach (int n in p.Needs) Obtain(m, n);
                while (p.Cook > 0 && running.Count >= stations && !lost) { TakeOff(running.OrderBy(j => j.Ready).First()); }
                Pass(p.Walks * walk + p.Work);
                if (p.Cook > 0) { hot = Put(p); }
                else { stock[p.Key] = Stock(p.Key) + p.Portions - 1; return; }
            }
            if (hot.Ready > now) Pass(hot.Ready - now);
            if (lost || !running.Remove(hot)) { if (!lost) Obtain(m, i); return; }
            stock[p.Key] = Stock(p.Key) + p.Portions - 1;
        }
        Job Put(Recipe.Part p)
        {
            var j = new Job { Part = p, Ready = now + p.Cook / speed, Burns = p.Burn <= 0 ? float.PositiveInfinity : now + (p.Cook + p.Burn) / speed };
            running.Add(j); return j;
        }
        void TakeOff(Job j)
        {
            Pass(Math.Max(0, j.Ready - now)); Pass(1.5f * walk);
            if (running.Remove(j)) stock[j.Part.Key] = Stock(j.Part.Key) + j.Part.Portions;
        }
        // Same estimate the mod makes before it commits: hands plus waiting, given what is stocked or cooking.
        float Estimate(Recipe m, int i, Dictionary<uint, int> used, ref float wait)
        {
            var p = m.Parts[i]; used.TryGetValue(p.Key, out int taken);
            if (Stock(p.Key) > taken) { used[p.Key] = taken + 1; return 0; }
            var hot = running.Where(j => j.Part.Key == p.Key).OrderBy(j => j.Ready).FirstOrDefault();
            if (hot != null) { float left = Math.Max(0, hot.Ready - now); wait = Math.Max(wait, left); return 0; }
            float s = p.Walks * walk + p.Work; foreach (int n in p.Needs) s += Estimate(m, n, used, ref wait);
            if (p.Cook > 0) wait += p.Cook / speed;
            return s;
        }
        List<Choice> Choices()
        {
            var open = tables.Where(t => !t.Done && t.Arrival <= now).OrderBy(t => t.Left).ToList(); var list = new List<Choice>();
            var need = new Dictionary<uint, int>(); var first = new Dictionary<uint, (Table t, Recipe m, int i)>();
            void Count(Table t, Recipe m, int i)
            {
                var p = m.Parts[i]; need.TryGetValue(p.Key, out int n); need[p.Key] = n + 1;
                if (!first.ContainsKey(p.Key)) first[p.Key] = (t, m, i);
                int have = Stock(p.Key) + running.Where(j => j.Part.Key == p.Key).Sum(j => j.Part.Portions);
                if (n >= have) foreach (int k in p.Needs) Count(t, m, k);
            }
            foreach (var t in open)
            {
                foreach (var m in t.Missing.Distinct())
                {
                    float wait = 0, hands = 0; var used = new Dictionary<uint, int>(); hands = Estimate(m, m.Parts.Length - 1, used, ref wait);
                    var table = t; var meal = m;
                    list.Add(new Choice { View = new JobOption { Kind = JobKind.Finish, Hands = hands + wait, Wait = wait, Patience = t.Left, PatienceShare = t.Left / t.Start,
                        Missing = t.Missing.Count, Useful = 1, Urgent = t == open[0] }, Do = () => Serve(table, meal) });
                }
                foreach (var m in t.Missing) Count(t, m, m.Parts.Length - 1);
            }
            if (running.Count < stations)
                foreach (var kv in need)
                {
                    var (t, m, i) = first[kv.Key]; var p = m.Parts[i]; if (p.Cook <= 0) continue;
                    int have = Stock(p.Key) + running.Where(j => j.Part.Key == p.Key).Sum(j => j.Part.Portions); if (have >= kv.Value) continue;
                    float wait = 0, hands = p.Walks * walk + p.Work; var used = new Dictionary<uint, int>();
                    foreach (int n in p.Needs) hands += Estimate(m, n, used, ref wait);
                    if (wait > 0) continue;   // something it needs is still cooking
                    list.Add(new Choice { View = new JobOption { Kind = JobKind.Start, Hands = hands, Cook = p.Cook / speed, Burn = p.Burn / speed, Patience = t.Left, PatienceShare = t.Left / t.Start,
                        Missing = t.Missing.Count, Useful = Math.Min(p.Portions, kv.Value - have), Urgent = t == open[0] },
                        Do = () => { foreach (int n in p.Needs) Obtain(m, n); Pass(p.Walks * walk + p.Work); if (!lost && running.Count < stations) Put(p); } });
                }
            foreach (var j in running.Where(j => j.Ready <= now && !float.IsInfinity(j.Burns)))
            {
                var job = j; need.TryGetValue(j.Part.Key, out int wanted); var t = first.TryGetValue(j.Part.Key, out var f) ? f.t : null;
                list.Add(new Choice { View = new JobOption { Kind = JobKind.Rescue, Hands = 1.5f * walk, Burn = Math.Max(.1f, j.Burns - now), Patience = t?.Left ?? 120, PatienceShare = t == null ? 1 : t.Left / t.Start,
                    Missing = t?.Missing.Count ?? 0, Useful = Math.Min(j.Part.Portions, wanted), Urgent = t != null && t == open[0] }, Do = () => TakeOff(job) });
            }
            return list;
        }
        void Serve(Table t, Recipe m)
        {
            Obtain(m, m.Parts.Length - 1); if (lost) return;
            t.Missing.Remove(m); score.Served++; reward += .25f; t.Left = Math.Min(t.Start, t.Left + .25f * t.Start);
            if (t.Missing.Count == 0) { t.Done = true; score.Finished++; reward += .5f; }
        }
        JobKitchen View(List<Choice> c)
        {
            var burn = running.Where(j => !float.IsInfinity(j.Burns)).Select(j => j.Burns - now).DefaultIfEmpty(0).Min();
            return new JobKitchen { Stations = stations, FreeStations = stations - running.Count, Running = running.Count, Open = tables.Where(t => !t.Done && t.Arrival <= now).Sum(t => t.Missing.Count), NextBurn = burn };
        }
        // decide: (options, kitchen, features) -> action. Steps are recorded when trace is given.
        internal static DayScore Run(DaySetup d, Func<List<JobOption>, float[][], JobPolicy.Step> decide, List<JobPolicy.Step> trace = null)
        {
            var k = new JobKitchenSim(d); JobPolicy.Step last = null; float at = 0;
            void Settle() { if (last != null) { last.Reward = k.reward; last.Seconds = k.now - at; } k.reward = 0; at = k.now; }
            while (!k.lost && k.tables.Any(t => !t.Done))
            {
                var c = k.Choices();
                if (c.Count == 0) { k.Pass(.5f); continue; }
                var view = k.View(c); var options = c.Select(x => x.View).ToList();
                if (c.Count == 1) { c[0].Do(); continue; }   // nothing to learn from a forced move
                Settle();
                var s = decide(options, JobPolicy.Features(options, view)); k.score.Decisions++;
                trace?.Add(s); last = s; c[s.Action].Do();
            }
            if (!k.lost) k.reward += 2;
            Settle(); k.score.Won = !k.lost; k.score.Clock = k.now; return k.score;
        }
    }
}
