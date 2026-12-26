using System;
using System.Collections.Generic;
using System.IO;

namespace ChefBot
{
    // Observe only the original waiting phase. Serving a plate can reset the timer.
    internal sealed class HobWait
    {
        float initial, last;
        bool closed;
        public float Spent { get; private set; }
        public bool Expired { get; private set; }
        public void Sample(float remaining, bool samePhase)
        {
            if (closed) return;
            if (!samePhase || float.IsNaN(remaining) || float.IsInfinity(remaining)
                || (initial > 0 && remaining > last + .001f)) { closed = true; return; }
            if (initial == 0)
            {
                if (remaining > 0) initial = last = remaining;
                return;
            }
            last = Math.Max(0, remaining);
            Spent = Math.Max(Spent, 1f - last / initial);
            if (last == 0) Expired = closed = true;
        }
    }

    internal static class HobService
    {
        public static bool DemandLive<T>(IList<T> orders, IEnumerable<T> open, ISet<int> handedOff, Func<T, T, bool> same)
        {
            var live = new List<T>(open);
            for (int i = 0; i < orders.Count; i++)
            {
                if (handedOff.Contains(i)) continue;
                int index = live.FindIndex(o => same(o, orders[i]));
                if (index < 0) return false;
                live.RemoveAt(index);
            }
            return true;
        }

        public static bool Waiting(float elapsed, float limit)
            => elapsed >= 0 && elapsed < limit && !float.IsInfinity(limit);
    }

    internal static class HobReplan
    {
        // Compare useful recipe pairs from the first waiting table. Two representatives
        // preserve duplicate orders without multiplying equivalent layouts.
        public static List<int[]> PriorityPairs(IList<int> groups, IList<string> variants)
        {
            var pairs = new List<int[]>();
            if (groups.Count < 2 || variants.Count != groups.Count) return pairs;
            var representatives = new List<List<int>>();
            var keys = new List<string>();
            int sameTable = 0;
            for (int i = 0; i < groups.Count; i++)
            {
                if (groups[i] != groups[0]) continue;
                sameTable++;
                int kind = keys.IndexOf(variants[i]);
                if (kind < 0)
                {
                    if (keys.Count == 8) continue;
                    keys.Add(variants[i]); representatives.Add(new List<int>()); kind = keys.Count - 1;
                }
                if (representatives[kind].Count < 2) representatives[kind].Add(i);
            }
            if (sameTable == 1) { pairs.Add(new[] { 0, 1 }); return pairs; }
            for (int i = 0; i < representatives.Count; i++)
                for (int j = i; j < representatives.Count; j++)
                {
                    if (i == j && representatives[i].Count < 2) continue;
                    pairs.Add(new[] { representatives[i][0], representatives[j][i == j ? 1 : 0] });
                }
            return pairs;
        }
        public static bool CanPark(bool raw, bool servicePass, bool cookingSurface = false) => !raw || (!servicePass && !cookingSurface);
        public static bool StageSecond(bool parallel, bool firstStarted, bool staged, bool canceled, bool direct = false)
            => parallel && !direct && !firstStarted && !staged && !canceled;
        public static T RawSource<T>(IEnumerable<T> looseByDistance, T provider)
        {
            foreach (var source in looseByDistance) return source;
            return provider;
        }
        public static bool CanOverlap(float remaining, float trip, float margin)
            => remaining > trip + margin;
        public static bool PairSafe(float firstDuration, float secondDuration, float trip, float gap)
            => CanOverlap(firstDuration, trip, 1.5f) && secondDuration > gap + 1.5f;
        public static bool ReverseSafe(float firstDuration, float secondDuration, float startTrip, float evacuateAndReturn)
            => firstDuration > 0 && secondDuration > 0 && startTrip >= 0 && evacuateAndReturn >= 0
                && !float.IsInfinity(firstDuration + secondDuration + startTrip + evacuateAndReturn)
                && CanOverlap(firstDuration, startTrip + secondDuration + evacuateAndReturn, 1.5f);
        public static bool LaunchSafe(float remaining, float returnTrip, bool direct, float abortTrip)
            => CanOverlap(remaining, returnTrip, 1.5f)
                && (!direct || CanOverlap(remaining, abortTrip, 1.5f));
        public static bool FinishFirst(bool sameSession, bool sameItem, bool stillOrdered, bool canceled)
            => canceled && sameSession && sameItem && stillOrdered;

        // Indices identify portions, not recipes. Prefer a safe overlap to a serial fallback.
        public static bool Pick(IList<float> remaining, IList<float> second, float trip, float gap,
            out int firstIndex, out int secondIndex, out bool safe)
        {
            firstIndex = secondIndex = -1;
            safe = false;
            for (int i = 0; i < remaining.Count; ++i)
            {
                if (!(remaining[i] > 0)) continue; // already done or past the requested stage
                for (int j = 0; j < second.Count; ++j)
                {
                    if (i == j || !(second[j] > 0)) continue;
                    bool overlap = PairSafe(remaining[i], second[j], trip, gap);
                    if (firstIndex >= 0 && !overlap) continue;
                    firstIndex = i; secondIndex = j; safe = overlap;
                    if (safe) return true;
                }
            }
            return firstIndex >= 0;
        }
    }

    // Cost is in seconds. Occupying two passes for a second costs two pass-seconds.
    internal sealed class HobHandling
    {
        public float RawDistance { get; private set; }
        public float PassSeconds { get; private set; }
        public static float Penalty(float distance, float blocked)
            => Math.Min(60f, .4f * distance + 2f * blocked);
        public float Cost => Penalty(RawDistance, PassSeconds);
        public void Sample(float distance, int occupied, float elapsed)
        {
            if (!(elapsed > 0) || elapsed > .25f) return;
            if (distance > 0 && distance <= 2f) RawDistance += distance;
            PassSeconds += Math.Max(0, occupied) * elapsed;
        }
    }

    internal static class HobRanking
    {
        public static float Cost(float observed, float predicted)
            => !float.IsNaN(observed) && !float.IsInfinity(observed) && observed > 0 ? observed : predicted;
        public static bool Better(bool safe, float cost, bool hasBest, bool bestSafe, float bestCost)
            => !float.IsNaN(cost) && !float.IsInfinity(cost) && cost > 0
                && (!hasBest || (safe != bestSafe ? safe : cost < bestCost));
    }

    // A deadline is the requested stage, never the later burn threshold.
    internal static class HobPlating
    {
        // Reserve arrival handling and use only explicitly measured target tolerance.
        // Speed is already included in remaining and tolerance.
        public static bool FetchSafe(float remaining, float trip, float speed, float tolerance = 0)
            => speed > 0 && remaining >= 0 && trip >= 0 && tolerance >= 0
                && Covers(remaining + tolerance, trip + .7f);
        public static bool RetryMerge(int attempt, bool plateHeld, bool exactStage, bool burning, bool live)
            => attempt < 3 && plateHeld && exactStage && !burning && live;
        public static float LegSeconds(float steps) => steps * .4f + .3f;
        public static float Gap(float delivery, float nextPlateApproach) => delivery + nextPlateApproach + 3f;
        // The budget already contains the handling/safety margins. Accept its boundary,
        // allowing only float roundoff rather than requiring another implicit margin.
        public static bool Covers(float remaining, float budget)
            => remaining >= 0 && budget >= 0 && !float.IsInfinity(remaining + budget)
                && remaining + .001f >= budget;
        public static int TimingMask(bool tightOtherHob, bool safeLoose) => tightOtherHob && safeLoose ? 9 : 8;
        public static bool ReturnSafe(float remaining, float delivery, float plateReturn, float rescueReturn)
            => Covers(remaining, delivery + Math.Min(plateReturn, rescueReturn) + 1.5f);
        public static bool PairSafe(float firstDuration, float secondDuration, float startTrip, float firstPlateApproach, float gap)
            => startTrip >= 0 && firstPlateApproach >= 0 && gap >= 0
                && !float.IsInfinity(firstDuration + secondDuration + startTrip + firstPlateApproach + gap)
                && HobReplan.CanOverlap(firstDuration, startTrip + firstPlateApproach, 1.5f)
                && secondDuration > gap + firstPlateApproach + 1.5f;
    }

    internal static class HobSchedule
    {
        // Ignition order stays fixed; only draining order and ignition delays vary.
        // Route inputs exclude the 1.5-second handling/safety reserve used here.
        public static bool PlanFlexible(float[] durations, float[] startLegs, float[,] drains,
            float[] returnLegs, out float[] starts, out int[] finishOrder, float[] tolerances = null)
        {
            starts = new float[0]; finishOrder = new int[0];
            if (durations == null || startLegs == null || drains == null || returnLegs == null) return false;
            int n = durations.Length;
            if (n < 2 || startLegs.Length != n || returnLegs.Length != n
                || drains.GetLength(0) != n || drains.GetLength(1) != n
                || (tolerances != null && tolerances.Length != n)) return false;
            if (tolerances == null) tolerances = new float[n];
            for (int i = 0; i < n; i++)
            {
                if (!FiniteNonnegative(durations[i]) || durations[i] == 0
                    || !FiniteNonnegative(startLegs[i]) || !FiniteNonnegative(returnLegs[i])
                    || !FiniteNonnegative(tolerances[i])) return false;
                for (int j = 0; j < n; j++) if (!FiniteNonnegative(drains[i,j])) return false;
            }
            float[] best = null;
            int[] bestOrder = null;
            double cost = double.PositiveInfinity;
            var candidates = new int[n];
            for (int i = 0; i < n; i++) candidates[i] = i;
            Array.Sort(candidates, (a,b) => durations[a].CompareTo(durations[b]));
            int budget = 4096;
            SearchOrders(durations, startLegs, drains, returnLegs, tolerances, new int[n], new bool[n], candidates, 0,
                ref budget, ref best, ref bestOrder, ref cost);
            if (best == null) return false;
            starts = best; finishOrder = bestOrder;
            return true;
        }

        static bool FiniteNonnegative(float value) => value >= 0 && !float.IsInfinity(value);

        static void SearchOrders(float[] durations, float[] legs, float[,] drains, float[] returns, float[] tolerances,
            int[] order, bool[] used, int[] candidates, int depth, ref int budget,
            ref float[] best, ref int[] bestOrder, ref double bestCost)
        {
            int n = order.Length;
            if (budget == 0) return;
            if (depth < n)
            {
                for (int position = 0; position < n && budget > 0; position++)
                {
                    int i = candidates[position];
                    if (used[i]) continue;
                    order[depth] = i; used[i] = true;
                    SearchOrders(durations, legs, drains, returns, tolerances, order, used, candidates, depth + 1,
                        ref budget, ref best, ref bestOrder, ref bestCost);
                    used[i] = false;
                }
                return;
            }
            budget--;
            // Each portion has one ignition variable and one pickup variable.
            // The pickup's upper bound spends its tolerance once, irrespective of
            // how many routes precede it. Positive cycles mean an infeasible order.
            var times = new double[2*n];
            for (int pass = 0; pass < times.Length; pass++)
            {
                bool changed = false;
                for (int i = 1; i < n; i++)
                    changed |= Raise(times, i-1, i, legs[i]);
                for (int i = 0; i < n; i++)
                {
                    changed |= Raise(times, i, n+i, durations[i]);
                    changed |= Raise(times, n+i, i, -(double)durations[i] - tolerances[i]);
                }
                for (int i = 1; i < n; i++)
                {
                    int from = order[i-1], to = order[i];
                    changed |= Raise(times, n+from, n+to, drains[from,to] + 1.5);
                }
                // Keep a small strict reserve beyond the existing return margin.
                changed |= Raise(times, n-1, n+order[0], returns[order[0]] + 1.51);
                if (!changed) break;
                if (pass == times.Length-1) return;
            }
            double offset = times[0];
            double cost = times[n+order[n-1]] - offset;
            if (cost >= bestCost || cost > float.MaxValue) return;
            var candidate = new float[n];
            for (int i = 0; i < n; i++) candidate[i] = (float)(times[i] - offset);
            // Reconstruct earliest possible pickups using the rounded public starts.
            // Delaying an earlier pickup cannot help a subsequent pickup deadline.
            double pickup = candidate[n-1] + (double)returns[order[0]] + 1.51;
            for (int i = 0; i < n; i++)
            {
                if (i > 0 && (double)candidate[i] - candidate[i-1] + .001 < legs[i]) return;
                int portion = order[i];
                if (i > 0) pickup += drains[order[i-1],portion] + 1.5;
                double stage = (double)candidate[portion] + durations[portion];
                pickup = Math.Max(pickup, stage);
                if (pickup > stage + tolerances[portion] + .001) return;
            }
            best = candidate; bestOrder = (int[])order.Clone(); bestCost = cost;
        }

        static bool Raise(double[] times, int from, int to, double weight)
        {
            double value = times[from] + weight;
            if (value <= times[to] + .0000001) return false;
            times[to] = value;
            return true;
        }

        public static bool Plan(float[] durations, float[] startLegs, float[] drainLegs,
            float returnToFirst, out float[] starts)
        {
            starts = new float[durations.Length];
            if (durations.Length < 2 || startLegs.Length != durations.Length || drainLegs.Length != durations.Length) return false;
            float deadline = 0;
            for (int i = 0; i < durations.Length; i++)
            {
                if (!(durations[i] > 0) || float.IsInfinity(durations[i]) || !(startLegs[i] >= 0)
                    || float.IsInfinity(startLegs[i]) || !(drainLegs[i] >= 0) || float.IsInfinity(drainLegs[i])) return false;
                starts[i] = i == 0 ? 0 : Math.Max(starts[i-1] + startLegs[i], deadline + drainLegs[i] + 1.5f - durations[i]);
                deadline = starts[i] + durations[i];
            }
            return returnToFirst >= 0 && starts[starts.Length-1] + returnToFirst + 1.5f < durations[0];
        }
    }

    // Shared continuous features deliberately exclude entity, recipe and tile identifiers.
    internal sealed class HobOutcomeModel
    {
        // A missed normal pickup deadline is not evidence against an off-heat finish,
        // or against serial service. Share timing evidence only within an execution mode.
        const int LegacyFeatureCount = 10, FeatureCount = 24, ModeCount = 8;
        readonly float[] weights = new float[FeatureCount * ModeCount];
        readonly int[] modeSamples = new int[ModeCount];
        public int Samples(float[] features) => modeSamples[Offset(features) / FeatureCount];
        public float RankingEstimate(float predicted, float[] features)
        {
            // Legacy weights carry no mode-specific support. Retain them, but let
            // physical timing anchor uncertain modes until actual executions add evidence.
            float n = Samples(features);
            return Math.Max(.1f, predicted + (Estimate(predicted, features) - predicted) * n / (n + 4f));
        }
        static int Offset(float[] features) => (features.Length == FeatureCount && features[10] > 0
            ? 4 + (features[4] > 0 ? 1 : 0) + (features[5] > 0 ? 2 : 0)
            : (features[4] > 0 ? 1 : 0) + (features[6] > 0 ? 2 : 0)) * FeatureCount;
        public int Updates { get; private set; }
        public static float[] Features(float first, float second, float travel, bool parallel,
            bool direct, bool reverse, bool plates, int assembly)
            => new[] { 1f, Math.Min(3, first / 20), Math.Min(3, second / 20),
                Math.Min(3, travel / 20), parallel ? 1f : 0f, direct ? 1f : 0f,
                reverse ? 1f : 0f, plates ? 1f : 0f, assembly / 2f, parallel ? assembly / 2f : 0f };
        public static float[] ScheduleFeatures(float[] durations, float travel, bool parallel,
            bool direct, int[] finishOrder, int assembly)
        {
            if (durations == null || finishOrder == null || durations.Length < 2
                || finishOrder.Length != durations.Length || !(travel >= 0) || float.IsInfinity(travel))
                throw new ArgumentException("Invalid schedule features");
            int n = durations.Length;
            var features = new float[FeatureCount];
            Array.Copy(Features(durations[0], durations[1], travel, parallel, direct, false, direct, assembly), features, LegacyFeatureCount);
            features[10] = 1; features[19] = n / 4f;
            var seen = new bool[n];
            for (int i = 0; i < n; i++)
            {
                int finished = finishOrder[i];
                if (!(durations[i] > 0) || float.IsInfinity(durations[i])
                    || finished < 0 || finished >= n || seen[finished]) throw new ArgumentException("Invalid schedule features");
                seen[finished] = true;
            }
            for (int i = 0; i < n; i++)
            {
                float duration = durations[i] / 20f, finished = durations[finishOrder[i]] / 20f;
                if (i < 4) { features[11+i] = duration; features[15+i] = finished; }
                // Every portion contributes, including widths greater than four.
                features[20] += duration / n;
                features[21] += duration * ((i + 1f) / n) / n;
                features[22] += finished * ((i + 1f) / n) / n;
                features[23] += duration * duration / n;
            }
            return features;
        }
        public float Estimate(float predicted, float[] features)
        {
            float correction = 0;
            int offset = Offset(features);
            for (int i = 0; i < features.Length; i++) correction += weights[offset + i] * features[i];
            return Math.Max(.1f, predicted + correction);
        }
        public bool Observe(float predicted, float[] features, float elapsed, bool success)
        {
            if (!LearningSwitch.On) return false;
            if (features == null || (features.Length != FeatureCount && features.Length != LegacyFeatureCount) || !(elapsed >= .05f && elapsed <= 600)
                || !(predicted > 0) || float.IsInfinity(predicted)) return false;
            float target = elapsed + (success ? 0 : 60);
            float error = Math.Max(-120, Math.Min(120, target - Estimate(predicted, features)));
            float norm = 1;
            foreach (float f in features) { if (float.IsNaN(f) || float.IsInfinity(f)) return false; norm += f*f; }
            int offset = Offset(features);
            for (int i = 0; i < features.Length; i++) weights[offset + i] += .25f * error * features[i] / norm;
            modeSamples[offset / FeatureCount]++;
            Updates++;
            return true;
        }
        public void Save(string path)
        {
            string temp = path + ".tmp";
            using (var w = new BinaryWriter(File.Create(temp)))
            { w.Write(4); w.Write(Updates); foreach (float v in weights) w.Write(v);
                foreach (int n in modeSamples) w.Write(n); }
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp,path);
        }
        public void Load(string path)
        {
            try
            {
                using (var r = new BinaryReader(File.OpenRead(path)))
                {
                    int version = r.ReadInt32();
                    if (version < 1 || version > 4) return;
                    int count = r.ReadInt32();
                    int storedFeatures = version == 4 ? FeatureCount : LegacyFeatureCount;
                    int storedModes = version == 1 ? 1 : version == 4 ? ModeCount : 4;
                    var values = new float[storedFeatures * storedModes];
                    if (count < 0) return;
                    for (int i = 0; i < values.Length; i++)
                    { values[i] = r.ReadSingle(); if (float.IsNaN(values[i]) || float.IsInfinity(values[i])) return; }
                    var samples = new int[ModeCount];
                    if (version >= 3)
                        for (int i = 0; i < storedModes; i++)
                        { samples[i] = r.ReadInt32(); if (samples[i] < 0 || samples[i] > count) return; }
                    if (r.BaseStream.Position != r.BaseStream.Length) return;
                    Array.Clear(weights, 0, weights.Length);
                    // Historical pair/offheat evidence must not seed the new schedule modes.
                    for (int mode = 0; mode < (version == 1 ? 4 : storedModes); mode++)
                        Array.Copy(values, version == 1 ? 0 : mode * storedFeatures,
                            weights, mode * FeatureCount, storedFeatures);
                    Array.Copy(samples, modeSamples, ModeCount);
                    Updates = count;
                }
            }
            catch (IOException) { }
        }
        public static bool Close(float best, float candidate) => candidate <= best + Math.Min(2f, best * .08f);
    }

    // Evidence is the actual completion time of both portions; failed pairs
    // (including burns) pay a substantial cost. Selection never adds evidence.
    internal sealed class HobPolicy
    {
        sealed class Arm
        {
            public int Count, Failures, AvoidUntil;
            public float Cost;
        }
        sealed class Pair { public readonly Arm[] Arms = { new Arm(), new Arm() }; }
        readonly Dictionary<string, Pair> data = new Dictionary<string, Pair>();
        const int Capacity = 4096;
        public int Updates { get; private set; }
        static bool Valid(string context) => !string.IsNullOrEmpty(context) && context.Length <= 512;
        static bool Duration(float seconds) => !float.IsNaN(seconds) && !float.IsInfinity(seconds) && seconds >= .05f && seconds <= 600f;
        static int Total(Pair pair) => pair.Arms[0].Count + pair.Arms[1].Count;
        public int Samples(string context, bool parallel)
            => Valid(context) && data.TryGetValue(context, out var p) ? p.Arms[parallel ? 1 : 0].Count : 0;
        public float Estimate(string context, bool parallel)
            => Valid(context) && data.TryGetValue(context, out var p) && p.Arms[parallel ? 1 : 0].Count > 0 ? p.Arms[parallel ? 1 : 0].Cost : float.NaN;

        public bool ChooseParallel(string context, bool safe, bool explore)
        {
            if (!safe || !Valid(context)) return false;
            // Try overlap on the first safe opportunity. Only Observe supplies evidence.
            if (!data.TryGetValue(context, out var p)) return explore;
            var serial = p.Arms[0]; var parallel = p.Arms[1];
            int total = Total(p);
            bool available = total >= parallel.AvoidUntil;
            if (LearningSwitch.On && explore && available)
            {
                if (parallel.Count < 2 && parallel.Count < serial.Count) return true;
                if (serial.Count < 2) return false;
                if (total % 16 == 0) return parallel.Count <= serial.Count;
            }
            return available && parallel.Count > 0 && serial.Count > 0 && parallel.Failures == 0 && parallel.Cost < serial.Cost;
        }

        public bool Observe(string context, bool parallel, float seconds, bool success, float spent = 0, float handling = 0)
        {
            if (!LearningSwitch.On) return false;
            if (!Valid(context) || !Duration(seconds) || !(spent >= 0 && spent <= 1) || !(handling >= 0 && handling <= 60)) return false;
            if (!data.TryGetValue(context, out var p))
            {
                if (data.Count >= Capacity) return false;
                data.Add(context, p = new Pair());
            }
            var arm = p.Arms[parallel ? 1 : 0];
            // Reliability can outweigh a short failed attempt; recovery is gradual.
            // Relative to the patience left at dispatch, so the same delay costs more late in service.
            float cost = Math.Min(660f, seconds + (success ? 30f * spent : 60f) + handling);
            if (arm.Count == 0) arm.Cost = cost;
            else arm.Cost += (cost > arm.Cost ? .8f : .25f) * (cost - arm.Cost);
            arm.Count = Math.Min(1000000, arm.Count + 1);
            arm.Failures = success ? 0 : Math.Min(1000000, arm.Failures + 1);
            if (success) arm.AvoidUntil = 0;
            else if (arm.Failures >= 2) arm.AvoidUntil = Total(p) + Math.Min(64, arm.Failures * 4);
            Updates = Math.Min(int.MaxValue - 1, Updates) + 1;
            return true;
        }

        public void Save(string path)
        {
            string temp = path + ".tmp";
            try
            {
                using (var w = new BinaryWriter(File.Create(temp)))
                {
                    w.Write(1); w.Write(Updates); w.Write(data.Count);
                    foreach (var entry in data)
                    {
                        w.Write(entry.Key);
                        foreach (var a in entry.Value.Arms)
                        { w.Write(a.Count); w.Write(a.Cost); w.Write(a.Failures); w.Write(a.AvoidUntil); }
                    }
                }
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public bool Load(string path)
        {
            try
            {
                using (var stream = File.OpenRead(path))
                using (var r = new BinaryReader(stream))
                {
                    if (stream.Length > 8 * 1024 * 1024 || r.ReadInt32() != 1) return false;
                    int updates = r.ReadInt32(), count = r.ReadInt32();
                    if (updates < 0 || count < 0 || count > Capacity || count > updates) return false;
                    var loaded = new Dictionary<string, Pair>();
                    long samples = 0;
                    for (int i = 0; i < count; i++)
                    {
                        string context = r.ReadString();
                        if (!Valid(context)) return false;
                        var p = new Pair();
                        foreach (var a in p.Arms)
                        {
                            a.Count = r.ReadInt32(); a.Cost = r.ReadSingle(); a.Failures = r.ReadInt32(); a.AvoidUntil = r.ReadInt32();
                            if (a.Count < 0 || a.Count > 1000000 || a.Failures < 0 || a.Failures > a.Count || a.AvoidUntil < 0 || a.AvoidUntil > 2000064 || float.IsNaN(a.Cost) || float.IsInfinity(a.Cost)) return false;
                            if (a.Count == 0 ? a.Cost != 0 || a.Failures != 0 || a.AvoidUntil != 0 : a.Cost < .05f || a.Cost > 660f) return false;
                            samples += a.Count;
                        }
                        if (Total(p) == 0) return false;
                        loaded.Add(context, p);
                    }
                    if (stream.Position != stream.Length || samples > updates) return false;
                    data.Clear();
                    foreach (var entry in loaded) data.Add(entry.Key, entry.Value);
                    Updates = updates;
                    return true;
                }
            }
            catch (Exception) { return false; }
        }
    }
}
