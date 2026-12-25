using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
namespace ChefBot
{
    static class WashStartTests
    {
        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
        static void Main(string[] args)
        {
            var three = new WashView { Loaded = 3, Capacity = 4, Clean = 5, Demand = 1, Dirty = 1, Eating = 2, Gather = 3, Cycle = 10 };
            Check(WashStart.Rule(three) == WashStart.Wait, "the old rule never started 3/4 while a dish was left");
            Check(!WashStart.Choice(new WashView { Loaded = 4, Capacity = 4 }) && !WashStart.Choice(new WashView { Capacity = 4 }), "full and empty are not choices");
            foreach (int cap in new[] { 1, 2, 4, 8, 12 })
            {
                var x = WashStart.Features(new WashView { Loaded = 1, Capacity = cap, Clean = 90, Demand = 40, Dirty = 30, Eating = 50, Gather = 99, Cycle = 99 });
                Check(x.Length == 2 && x.All(f => f.Length == JobPolicy.Inputs && f.All(v => v >= -1 && v <= 1)), "bounded features");
            }
            // Same network, two kitchens: it must be able to learn opposite answers from reward alone.
            var far = three; far.Gather = 9; far.Clean = 0; var near = three; near.Gather = 1; near.Clean = 8;
            var p = new JobPolicy(4) { Rate = .003f }; var r = new Random(9);
            for (int round = 0; round < 80; round++)
            {
                var batch = new List<JobPolicy.Step>();
                for (int i = 0; i < 128; i++)
                {
                    bool f = i % 2 == 0; var s = p.Choose(WashStart.Features(f ? far : near), r.NextDouble());
                    s.Reward = s.Action == (f ? WashStart.Start : WashStart.Wait) ? 1 : 0; s.Seconds = 1; JobPolicy.Finish(new[] { s }); batch.Add(s);
                }
                p.Update(batch, round);
            }
            Check(p.Choose(WashStart.Features(far), -1).Action == WashStart.Start, "learns to start a partial load");
            Check(p.Choose(WashStart.Features(near), -1).Action == WashStart.Wait, "learns to wait for a close dish");
            if (args.Length > 0) using (var f = File.OpenRead(args[0])) Check(JobPolicy.Load(f).Updates > 0, "shipped model loads");
            Console.WriteLine("wash start tests passed");
        }
    }
}
