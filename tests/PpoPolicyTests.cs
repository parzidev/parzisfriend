using System;
using System.Collections.Generic;
using System.IO;
namespace ChefBot
{
    static class PpoPolicyTests
    {
        static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
        static void Main()
        {
            Check(PpoPolicy.PolicyDerivative(1.3f, 1) == 0, "positive upper clipping");
            Check(PpoPolicy.PolicyDerivative(.7f, -1) == 0, "negative lower clipping");
            Check(PpoPolicy.PolicyDerivative(.7f, 1) > 0, "positive lower ratio remains trainable");
            Check(PpoPolicy.PolicyDerivative(1.3f, -1) < 0, "negative upper ratio remains trainable");
            var p = new PpoPolicy(42); var random = new Random(123);
            float logp, value;
            for (int mask = 1; mask < 16; mask++)
                for (int i = 0; i < 80; i++)
                {
                    int a = p.Choose(i % 8, new float[5], mask, random.NextDouble(), out logp, out value);
                    Check((mask & (1 << a)) != 0 && logp <= 0 && !float.IsNaN(value), "masked finite sample");
                }
            double initial = Score(p);
            for (int iteration = 0; iteration < 90; iteration++)
            {
                var episodes = new List<List<PpoPolicy.Step>>();
                for (int i = 0; i < 256; i++)
                {
                    int role = i % 8; var state = new float[6];
                    int a = p.Choose(role, state, 15, random.NextDouble(), out logp, out value);
                    episodes.Add(new List<PpoPolicy.Step> { new PpoPolicy.Step { Role = role, State = state, Mask = 15, Action = a, LogP = logp, Value = value, Reward = a == role % 4 ? 1 : -1 } });
                }
                p.Update(episodes, iteration);
            }
            Check(Score(p) > initial + .3, "experience improves role-conditioned action probability");
            Check(p.Updates == 90, "update counter");
            string path = Path.GetTempFileName();
            try
            {
                p.Save(path); var loaded = PpoPolicy.Load(path);
                Check(Score(loaded) == Score(p) && loaded.Updates == p.Updates, "checkpoint exact round trip");
                File.WriteAllBytes(path, new byte[] { 1, 2 });
                bool rejected = false;
                try { PpoPolicy.Load(path); } catch (InvalidDataException) { rejected = true; }
                Check(rejected, "truncated checkpoint rejected");
                p.Save(path); var bytes = File.ReadAllBytes(path); bytes[20] ^= 16; File.WriteAllBytes(path, bytes);
                rejected = false;
                try { PpoPolicy.Load(path); } catch (InvalidDataException) { rejected = true; }
                Check(rejected, "corrupted checkpoint rejected");
            }
            finally { File.Delete(path); }
            Console.WriteLine("PPO checks passed; probability " + initial.ToString("F3") + " -> " + Score(p).ToString("F3"));
        }
        static double Score(PpoPolicy p)
        {
            double total = 0;
            for (int role = 0; role < 8; role++)
            {
                // Find the interval assigned to the target action by deterministic sampling.
                int hits = 0; float lp, v;
                for (int i = 0; i < 1000; i++) if (p.Choose(role, new float[6], 15, (i + .5) / 1000, out lp, out v) == role % 4) hits++;
                total += hits / 1000.0;
            }
            return total / 8;
        }
    }
}
