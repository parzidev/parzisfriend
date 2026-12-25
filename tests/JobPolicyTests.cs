using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
namespace ChefBot
{
    static class JobPolicyTests
    {
        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
        static int Main()
        {
            // --- order allocation
            Func<int, int, bool> same = (a, b) => a == b || (a == 11 && b == 1) || (a == 1 && b == 11);   // 11 = cooked form of 1
            Func<int, float> cost = i => i >= 90 ? 1e9f : i;
            RecipeOrder.Slot Slot(int need, int max, params int[] m) => new RecipeOrder.Slot { Need = need, Max = max, Members = m.ToList() };
            var twice = RecipeOrder.Allocate(new[] { Slot(1, 3, 1, 2, 3), Slot(1, 3, 1, 2, 3) }, new List<int> { 2, 2 }, same, cost, 1e9f);
            Check(twice[0].SequenceEqual(new[] { 2 }) && twice[1].SequenceEqual(new[] { 2 }), "a repeated topping fills both layers");
            var once = RecipeOrder.Allocate(new[] { Slot(0, 1, 1, 11) }, new List<int> { 11 }, same, cost, 1e9f);
            Check(once[0].Count == 1, "raw and cooked forms are one request");
            Check(RecipeOrder.Allocate(new[] { Slot(1, 1, 95) }, new List<int>(), same, cost, 1e9f) == null, "missing mandatory ingredient");
            Check(RecipeOrder.Allocate(new[] { Slot(0, 1, 5) }, new List<int> { 7 }, same, cost, 1e9f)[0].Count == 0, "requests for another step are ignored");
            var slots = new[] { Slot(2, 2, 1, 2), Slot(0, 1, 3, 4) };
            Check(!RecipeOrder.ContentsFit(slots, new[] { 1, 2 }, new[] { 1, 2, 3 }, same), "unwanted topping rejected");
            Check(RecipeOrder.ContentsFit(slots, new[] { 1, 2, 3 }, new[] { 1, 2, 3 }, same), "matching topping accepted");
            // --- policy
            var finish = new JobOption { Kind = JobKind.Finish, Hands = 10, Patience = 60, PatienceShare = .6f, Missing = 2, Useful = 1, Urgent = true };
            var start = new JobOption { Kind = JobKind.Start, Hands = 4, Cook = 20, Burn = 10, Patience = 60, PatienceShare = .6f, Missing = 2, Useful = 1 };
            var rescue = new JobOption { Kind = JobKind.Rescue, Hands = 2, Burn = 3, Patience = 60, PatienceShare = 1 };
            Check(JobPolicy.Rule(new[] { finish, start }) == 1, "rule fills a free hob"); Check(JobPolicy.Rule(new[] { finish, start, rescue }) == 2, "rule saves burning food");
            var kitchen = new JobKitchen { Stations = 2, FreeStations = 1, Running = 1, Open = 2, NextBurn = 3 };
            var x = JobPolicy.Features(new[] { finish, start, rescue }, kitchen); Check(x.All(f => f.Length == JobPolicy.Inputs && f.All(v => v >= -1 && v <= 1)), "bounded features");
            var p = new JobPolicy(3) { Rate = .003f }; var r = new Random(5);
            for (int round = 0; round < 60; round++)
            {
                var batch = new List<JobPolicy.Step>();
                for (int i = 0; i < 128; i++) { var s = p.Choose(x, r.NextDouble()); s.Reward = s.Action == 2 ? 1 : 0; s.Seconds = 1; JobPolicy.Finish(new[] { s }); batch.Add(s); }
                p.Update(batch, round);
            }
            Check(p.Choose(x, -1).Action == 2, "learns the rewarded job");
            string path = Path.Combine(Path.GetTempPath(), "jobs-" + Guid.NewGuid().ToString("N"));
            try
            {
                p.Save(path); JobPolicy q; using (var f = File.OpenRead(path)) q = JobPolicy.Load(f);
                Check(q.Updates == p.Updates && q.Choose(x, .5).LogP == p.Choose(x, .5).LogP, "checkpoint round trip");
                File.WriteAllBytes(path, new byte[12]); bool refused = false; try { using (var f = File.OpenRead(path)) JobPolicy.Load(f); } catch (Exception) { refused = true; } Check(refused, "damaged checkpoint refused");
            }
            finally { File.Delete(path); }
            string waiting = path + ".waiting";
            try
            {
                var kept = new List<JobPolicy.Step>(); for (int i = 0; i < 5; i++) { var s = p.Choose(x, r.NextDouble()); s.Reward = i; s.Seconds = 2; kept.Add(s); }
                JobPolicy.Finish(kept); p.SaveWaiting(waiting, kept); var back = p.LoadWaiting(waiting);
                Check(back.Count == 5 && back[4].Reward == 4 && back[2].LogP == kept[2].LogP && back[1].Return == kept[1].Return && back[3].X[1].SequenceEqual(kept[3].X[1]), "waiting decisions survive closing the game");
                Check(new JobPolicy(9).LoadWaiting(waiting).Count == 0, "waiting decisions of another model are ignored");
                File.WriteAllBytes(waiting, File.ReadAllBytes(waiting).Take(60).ToArray()); Check(p.LoadWaiting(waiting).Count == 0, "damaged waiting decisions are ignored");
                p.SaveWaiting(waiting, new List<JobPolicy.Step>()); Check(!File.Exists(waiting), "an update clears the waiting decisions");
            }
            finally { File.Delete(waiting); }
            Console.WriteLine("job policy and recipe order tests passed"); return 0;
        }
    }
}
