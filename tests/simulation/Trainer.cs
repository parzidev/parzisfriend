using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;

namespace ChefBot
{
    internal sealed class SimSample
    {
        internal readonly int Role, Action;
        internal readonly float[] State;
        internal readonly float Reward;
        internal SimSample(int role, float[] state, int action, float reward)
        { Role = role; State = (float[])state.Clone(); Action = action; Reward = reward; }
    }
    internal sealed class SimResult
    {
        internal int Served, Requested, Lost, Burned, Washed;
        internal float WaitSeconds;
        internal readonly List<SimSample> Samples = new List<SimSample>();
    }
    internal static class Trainer
    {
        const int Restaurants = 20;
        static readonly string[] Names = { "rookie-cook-v1.bin", "order-window-v2.bin", "washer-batches-v1.bin" };
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        sealed class Metrics
        {
            internal long Served, Requested, Lost, Burned, Washed, CompletedDays, Days;
            internal double Wait;
            internal readonly long[] Samples = new long[3];
            // Full-day success contributes up to 100 objective points, alongside per-request penalties.
            internal double Score => Requested == 0 ? -1e9 :
                (100.0 * Served - 200.0 * (Requested - Served) - 50.0 * Lost - 10.0 * Burned - .25 * Wait) / Requested + 100.0 * CompletedDays / Days;
        }
        static int Main(string[] args)
        {
            try { Run(args); return 0; }
            catch (Exception e) { Console.Error.WriteLine("FAILED: " + e); return 1; }
        }
        static void Run(string[] args)
        {
            if (args.Length != 5) throw new ArgumentException("Usage: Trainer inputModelDir freshOutputDir rounds seed parallelism");
            int rounds = int.Parse(args[2], Invariant), seed = int.Parse(args[3], Invariant), parallelism = int.Parse(args[4], Invariant);
            if (rounds < 1 || rounds > 10000 || parallelism < 1 || parallelism > 256)
                throw new ArgumentException("rounds must be 1..10000; parallelism 1..256");
            if (seed < 0 || seed > 1000000000) throw new ArgumentException("seed must be 0..1000000000");
            if (Menu.Count != Restaurants) throw new InvalidDataException("Menu.Count must be 20");
            seed = unchecked(seed - ((seed % Restaurants + Restaurants) % Restaurants));
            string input = Path.GetFullPath(args[0]), output = Path.GetFullPath(args[1]);
            if (Directory.Exists(output) || File.Exists(output)) throw new IOException("Output path already exists: " + output);
            // Validate all source models before creating any output. Never save into inputModelDir.
            var nets = Load(input);
            Directory.CreateDirectory(output);
            string baseline = Path.Combine(output, "baseline");
            Save(nets, baseline);
            string best = baseline, final = baseline;
            int bestRound = 0;
            long[] counts = new long[3];
            using (var days = new StreamWriter(Path.Combine(output, "training-days.csv")))
            using (var csv = new StreamWriter(Path.Combine(output, "results.csv")))
            {
                csv.WriteLine("phase,round,menu,restaurants,seed_namespace,served,requested,lost,burned,washed,served_wait_seconds,mean_served_wait_seconds,objective,cook_samples,waiter_samples,washer_samples,completed_days");
                days.WriteLine("seed,round,menu,start_snapshot,served,requested,lost,burned,washed,served_wait_seconds,mean_served_wait_seconds,objective,cook_samples,waiter_samples,washer_samples,completed");
                var baselineValidation = Report(csv, "baseline_validation", 0, baseline, seed, 1, parallelism);
                double bestScore = baselineValidation.Score;
                for (int round = 1; round <= rounds; round++)
                {
                    // All workers infer from the same frozen checkpoint. Only this thread learns.
                    var results = Batch(final, seed, 0, round, parallelism, true);
                    var metrics = Aggregate(results);
                    for (int i = 0; i < results.Length; i++)
                    {
                        int daySeed = Seed(seed, 0, round, i);
                        var day = Aggregate(new[] { results[i] });
                        days.WriteLine(string.Join(",", daySeed.ToString(Invariant), round.ToString(Invariant), Menu.ForSeed(daySeed).Name,
                            Path.GetFileName(final), day.Served.ToString(Invariant), day.Requested.ToString(Invariant), day.Lost.ToString(Invariant),
                            day.Burned.ToString(Invariant), day.Washed.ToString(Invariant), day.Wait.ToString("R", Invariant),
                            (day.Served == 0 ? 0 : day.Wait / day.Served).ToString("R", Invariant), day.Score.ToString("R", Invariant),
                            day.Samples[0].ToString(Invariant), day.Samples[1].ToString(Invariant), day.Samples[2].ToString(Invariant), day.CompletedDays.ToString(Invariant)));
                    }
                    days.Flush();
                    for (int i = 0; i < results.Length; i++)
                        foreach (var sample in results[i].Samples)
                        {
                            if (sample.Role < 0 || sample.Role >= 3) throw new InvalidDataException("Invalid sample role");
                            nets[sample.Role].LearnChoice(0, sample.State, sample.Action, sample.Reward);
                            counts[sample.Role]++;
                        }
                    final = Path.Combine(output, "checkpoint-" + round.ToString("D5", Invariant));
                    Save(nets, final);
                    Write(csv, "training", round, 0, metrics);
                    var validation = Report(csv, "checkpoint_validation", round, final, seed, 1, parallelism);
                    if (validation.Score > bestScore) { best = final; bestRound = round; bestScore = validation.Score; }
                    Console.WriteLine("round={0}/{1} validation={2:F6} best_round={3} samples={4}/{5}/{6}",
                        round, rounds, validation.Score, bestRound, counts[0], counts[1], counts[2]);
                }
                for (int role = 0; role < 3; role++)
                    if (counts[role] == 0) throw new InvalidDataException("No training observations for role " + role);
                Copy(best, Path.Combine(output, "best"));
                Copy(final, Path.Combine(output, "final"));
                // Namespace 2 is first used only after checkpoint selection is complete.
                Report(csv, "baseline_test", 0, baseline, seed, 2, parallelism);
                Report(csv, "best_test", bestRound, best, seed, 2, parallelism);
                Report(csv, "final_test", rounds, final, seed, 2, parallelism);
            }
            File.WriteAllText(Path.Combine(output, "run.csv"),
                "seed,rounds,restaurants_per_batch,max_degree,best_round,cook_samples,waiter_samples,washer_samples,load_save_verified\n" +
                string.Join(",", seed, rounds, Restaurants, Math.Min(Restaurants, parallelism), bestRound, counts[0], counts[1], counts[2], "true") + "\n");
            Console.WriteLine("completed results=" + Path.Combine(output, "results.csv"));
        }
        static int Seed(int seed, int domain, int round, int index)
        {
            // Distinct seed namespaces (modulo 2^32) for training, validation and final test.
            unchecked { return seed + domain * 100000000 + round * Restaurants + index; }
        }
        static SimResult[] Batch(string snapshot, int seed, int domain, int round, int parallelism, bool explore, int count = Restaurants)
        {
            var results = new SimResult[count];
            int workers = Math.Min(Restaurants, parallelism);
            Parallel.For(0, workers, new ParallelOptions { MaxDegreeOfParallelism = workers }, worker =>
            {
                var copies = Load(snapshot);
                for (int i = worker; i < count; i += workers)
                {
                    foreach (var net in copies) net.StartDay();
                    int c = copies[0].Updates, w = copies[1].Updates, b = copies[2].Updates;
                    results[i] = Restaurant.Run(Seed(seed, domain, round, i), copies[0], copies[1], copies[2], explore);
                    if (copies[0].Updates != c || copies[1].Updates != w || copies[2].Updates != b)
                        throw new InvalidDataException("Restaurant mutated inference model");
                }
            });
            return results;
        }
        static Metrics Aggregate(SimResult[] results)
        {
            var m = new Metrics();
            foreach (var r in results)
            {
                if (r == null || r.Requested <= 0 || r.Served < 0 || r.Served > r.Requested || r.Lost < 0 || (long)r.Served + r.Lost != r.Requested ||
                    r.Burned < 0 || r.Washed < 0 || float.IsNaN(r.WaitSeconds) || float.IsInfinity(r.WaitSeconds) || r.WaitSeconds < 0)
                    throw new InvalidDataException("Invalid restaurant outcome");
                m.Days++;
                if (r.Served == r.Requested && r.Lost == 0) m.CompletedDays++;
                m.Served += r.Served; m.Requested += r.Requested; m.Lost += r.Lost;
                m.Burned += r.Burned; m.Washed += r.Washed; m.Wait += r.WaitSeconds;
                foreach (var sample in r.Samples)
                {
                    if (sample.Role < 0 || sample.Role > 2) throw new InvalidDataException("Invalid role");
                    m.Samples[sample.Role]++;
                }
            }
            return m;
        }
        static Metrics Report(StreamWriter csv, string phase, int round, string snapshot, int seed, int domain, int parallelism)
        {
            int count = domain == 2 ? 400 : 100;
            var results = Batch(snapshot, seed, domain, 0, parallelism, false, count);
            var total = Aggregate(results);
            Write(csv, phase, round, domain, total, "all", count);
            for (int menu = 0; menu < Restaurants; menu++)
            {
                var cases = new List<SimResult>();
                for (int i = menu; i < count; i += Restaurants) cases.Add(results[i]);
                Write(csv, phase, round, domain, Aggregate(cases.ToArray()), Menu.ForSeed(Seed(seed, domain, 0, menu)).Name, cases.Count);
            }
            return total;
        }
        static void Write(StreamWriter csv, string phase, int round, int domain, Metrics m, string menu = "all", int restaurants = Restaurants)
        {
            csv.WriteLine(string.Join(",", phase, round.ToString(Invariant), menu, restaurants.ToString(Invariant), domain.ToString(Invariant),
                m.Served.ToString(Invariant), m.Requested.ToString(Invariant), m.Lost.ToString(Invariant), m.Burned.ToString(Invariant),
                m.Washed.ToString(Invariant), m.Wait.ToString("R", Invariant), (m.Served == 0 ? 0 : m.Wait / m.Served).ToString("R", Invariant),
                m.Score.ToString("R", Invariant), m.Samples[0].ToString(Invariant), m.Samples[1].ToString(Invariant), m.Samples[2].ToString(Invariant), m.CompletedDays.ToString(Invariant)));
            csv.Flush();
        }
        static TrainingNet[] Load(string directory)
        {
            var nets = new TrainingNet[3];
            for (int role = 0; role < 3; role++)
            {
                nets[role] = new TrainingNet();
                string path = Path.Combine(directory, Names[role]);
                if (!nets[role].Load(path)) throw new InvalidDataException("Cannot load " + path);
            }
            return nets;
        }
        static void Save(TrainingNet[] nets, string directory)
        {
            Directory.CreateDirectory(directory);
            for (int role = 0; role < 3; role++) nets[role].Save(Path.Combine(directory, Names[role]));
            var restored = Load(directory);
            for (int role = 0; role < 3; role++)
            {
                if (restored[role].Updates != nets[role].Updates || restored[role].Remembered != nets[role].Remembered || restored[role].Replays != nets[role].Replays)
                    throw new InvalidDataException("Model counters changed on save/load");
                // Biases, ordinary inputs and context all participate in verification.
                for (int probe = 0; probe < 8; probe++)
                {
                    var state = new float[6];
                    if (probe > 0 && probe < 7) state[probe - 1] = 1;
                    if (probe == 7) for (int i = 0; i < state.Length; i++) state[i] = .5f;
                    nets[role].Preview(state, 0); restored[role].Preview(state, 0);
                    for (int action = 0; action < 4; action++)
                        if (nets[role].Outputs[action] != restored[role].Outputs[action])
                            throw new InvalidDataException("Inference changed on save/load");
                }
            }
        }
        static void Copy(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (string name in Names) File.Copy(Path.Combine(source, name), Path.Combine(destination, name), false);
            Load(destination);
        }
    }
}
