using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
namespace ChefBot
{
    // With learning switched off nothing a bot sees may change what it knows, and it never tries something for practice.
    static class LearningSwitchTests
    {
        static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }
        static int Main()
        {
            string dir = Path.Combine(Path.GetTempPath(), "switch-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
            var ways = new[] { "a", "b" }; var x = new[] { .1f, .2f, .3f, .4f, .5f }; var guess = new double[] { 1, 5 };
            try
            {
                byte[] Bytes(TrainingNet n) { string f = Path.Combine(dir, "net"); n.Save(f); return File.ReadAllBytes(f); }
                var m = new MethodMemory(); for (int i = 0; i < 5; i++) { m.Observe("c", "a", 9, true); m.Observe("c", "b", 2, true); }
                var net = new TrainingNet(); for (int i = 0; i < 20; i++) net.LearnChoice(0, x, 2, 1);
                net.Observe(0, x, 1, 5);   // still open when learning is switched off
                var dish = new DishPolicy(); dish.Complete("s", "b", 1); int dishBefore = dish.Updates;
                var before = Bytes(net);
                LearningSwitch.On = false;
                double tries = m.Tries("c", "a"), cost = m.Cost("c", "b", 1);
                for (int i = 0; i < 50; i++)
                {
                    m.Observe("c", "a", 0, true); m.Blame("c", "b", 100); net.LearnChoice(0, x, 0, 1); net.Observe(0, x, 0, 5); net.ShowEvent(x, 0, 3); dish.Complete("s", "a", 1);
                    Check(ways[m.ChooseMeasured("c", ways, guess)] == "b", "uses the best known way");
                    Check(m.ChooseMeasured("new", ways, guess) == 0, "an unknown question gets the first guess, not a try");
                    Check(net.Choose(x, 15, 0, i / 50.0) == 2, "a net never explores");
                    Check(dish.Choose("s", ways, 0, i / 50.0) == "b", "the dishwasher never explores");
                }
                net.EndDay();
                Check(m.Tries("c", "a") == tries && m.Cost("c", "b", 1) == cost, "measured ways stay as they were");
                Check(Bytes(net).SequenceEqual(before) && dish.Updates == dishBefore, "weights stay as they were");
                Check(!new DutyMemory().Observe(1, 3, 0, 1) && !new HobPolicy().Observe("c", true, 5, true), "no other model learns");
                var routes = new RoutePolicy(); Check(!routes.Observe("l", "r", "a", 5, 9, true) && routes.Updates == 0, "routes stay as they were");
                for (int i = 0; i < 6; i++) m.Observe("step:Cook:1", "do", 5, false);
                Check(m.Trouble("step:Cook:1", "do") > 0, "a step that keeps failing is still avoided");
                LearningSwitch.On = true;
                net.LearnChoice(0, x, 0, 1); m.Observe("c", "a", 1, true);
                Check(!Bytes(net).SequenceEqual(before) && m.Tries("c", "a") != tries, "learning goes on after it is switched on again");
                // How long the end of a day costs on this computer.
                var p = new PpoPolicy(1); var r = new Random(1); var day = new List<PpoPolicy.Step>();
                for (int i = 0; i < 256; i++)
                {
                    var s = Enumerable.Range(0, 5).Select(k => (float)r.NextDouble()).ToArray(); int role = i % 8; int a = p.Choose(role, s, 15, r.NextDouble(), out float lp, out float v);
                    day.Add(new PpoPolicy.Step { Role = role, State = s, Mask = 15, Action = a, LogP = lp, Value = v, Reward = .1f });
                }
                var clock = System.Diagnostics.Stopwatch.StartNew(); p.Update(new List<List<PpoPolicy.Step>> { day }, 1);
                Console.WriteLine("learning switch tests passed; end of day PPO update " + clock.ElapsedMilliseconds + " ms"); return 0;
            }
            finally { LearningSwitch.On = true; Directory.Delete(dir, true); }
        }
    }
}
