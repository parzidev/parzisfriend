using System;
using System.Collections.Generic;

namespace ChefBot
{
    // A discrete-time, synthetic environment. No game state or saved training is read.
    internal static class Restaurant
    {
        sealed class Party
        {
            internal int Size, Served, Cooking, X, Y, Arrive, Patience, Variant;
            internal bool Done, StartedIncomplete, Admitted;
            internal int AdmissionAt;
        }
        sealed class Window
        {
            internal Party First, Second;
            internal float[] State;
            internal int Action;
            internal float A, B, MinA, MinB;
            internal bool Admitted;
        }
        static float Patience(Party p, int t) => Math.Max(0, 1 - (t-p.Arrive)/(float)p.Patience);
        sealed class Meal
        {
            internal Party Party;
            internal int Finish, BurnAt, Portions;
        }
        sealed class Pass
        {
            internal int X, Y;
            internal Party Party;
            internal bool Reserved;
        }
        static int Distance(int x, int y, int xx, int yy) => Math.Abs(x - xx) + Math.Abs(y - yy);
        static int Walk(int steps) => (int)Math.Ceiling(steps * .35f);
        static double Roll(Random random, bool explore) => explore ? random.NextDouble() : .999999;

        internal static SimResult Run(int seed, TrainingNet cook, TrainingNet waiter, TrainingNet washer, bool explore)
        {
            var rng = new Random(seed);
            var actions = new Random(unchecked(seed * 397 ^ 0x47a219));
            bool relaxed = rng.Next(3) != 0;
            var menu = Menu.ForSeed(seed);
            var windows = new List<Window>();
            var decided = new HashSet<Party>();
            var result = new SimResult();
            var parties = new List<Party>();
            int width = rng.Next(4, 10), count = rng.Next(7, 15);
            int arrival = 0;
            for (int i = 0; i < count; i++)
            {
                var p = new Party { Size = rng.Next(1, 5), X = rng.Next(width), Y = rng.Next(4, 9),
                    Arrive = arrival, Patience = relaxed ? rng.Next(145, 221) : rng.Next(55, 101), Variant = rng.Next(Math.Max(1,menu.Variants)) };
                parties.Add(p); result.Requested += p.Size;
                arrival += relaxed ? rng.Next(35, 61) : rng.Next(5, 15);
            }
            var passes = new List<Pass>();
            int passCount = rng.Next(1, 5);
            // Distinct, physically reachable counters along the kitchen/dining boundary.
            for (int i = 0; i < passCount; i++) passes.Add(new Pass { X = i * (width - 1) / Math.Max(1, passCount - 1), Y = 2 });
            var hobs = new Meal[rng.Next(1, Math.Max(2, menu.Stations + 1))];
            int hobSeconds = menu.PrepTicks + menu.CookTicks, burnWindow = menu.BurnTicks == 0 ? 100000 : menu.BurnTicks;
            int capacity = rng.Next(2, 5), clean = rng.Next(7, 15), loaded = 0, dirty = 0;
            int washEnd = -1, washStarted = 0, washCount = 0, collectEnd = -1;
            bool shortage = false;
            var washStates = new List<float[]>();
            var washActions = new List<int>();
            var washExecuted = new List<bool>();
            int washChoice = -1;
            int washDuration = rng.Next(10, 20);
            int optionalAt = -1, optionalAction = 0;
            int cookFreeAt = -1;
            int cookUntil = -1, cookX = 0, cookY = 0, cookPass = -1;
            Party cookParty = null;
            float[] cookState = null; int cookAction = 0, cookStarted = 0;
            int serveUntil = -1, serveX = width / 2, serveY = 4;
            Party serving = null;
            var dirtyDue = new List<int>();
            int last = arrival + 260;
            for (int t = 0; t <= last; t++)
            {
                for (int d = dirtyDue.Count - 1; d >= 0; d--)
                    if (dirtyDue[d] <= t) { dirty++; dirtyDue.RemoveAt(d); }
                int demand = 0, open = 0;
                foreach (var p in parties)
                {
                    if (p.Done || t < p.Arrive) continue;
                    if (t - p.Arrive >= p.Patience)
                    {
                        p.Done = true; result.Lost += p.Size - p.Served;

                        foreach (var pass in passes)
                            if (pass.Party == p) { pass.Party = null; dirty++; }
                        continue;
                    }
                    if (p.Admitted) open += p.Size - p.Served;
                    int ready = 0;
                    foreach (var pass in passes) if (pass.Party == p) ready++;
                    if (p.Admitted) demand += Math.Max(0, p.Size - p.Served - ready - (cookParty == p ? 1 : 0) - (serving == p ? 1 : 0));
                }
                if (serving != null && serveUntil == t)
                {
                    if (!serving.Done)
                    {
                        serving.Served++; result.Served++; result.WaitSeconds += t - serving.Arrive;
                        if (serving.Served == serving.Size)
                        {
                            serving.Done = true;

                        }
                    }
                    dirtyDue.Add(t + 10); serving = null;
                }
                if (cookUntil == t)
                {
                    var pass = passes[cookPass]; pass.Reserved = false;
                    bool success = !cookParty.Done;
                    cookParty.Cooking--;
                    if (success) pass.Party = cookParty; else dirty++;
                    result.Samples.Add(new SimSample(0, cookState, cookAction, CookPolicy.Outcome(success, t - cookStarted)));
                    cookParty = null;
                }
                if (collectEnd == t) { loaded++; collectEnd = -1; optionalAt = -1; washChoice = -1; }
                if (washEnd == t)
                {
                    clean += washCount; result.Washed += washCount;
                    float reward = WasherBatchPolicy.Reward(washCount, capacity, shortage, t - washStarted);
                    for (int j = 0; j < washStates.Count; j++)
                        if (washExecuted[j]) result.Samples.Add(new SimSample(2, washStates[j], washActions[j], reward));
                    washStates.Clear(); washActions.Clear(); washExecuted.Clear(); washChoice = -1;
                    optionalAt = -1; loaded = 0; washEnd = -1; shortage = false;
                }
                if (washStates.Count > 0) shortage |= clean == 0 || clean < demand;
                if (menu.UsesPlates && washEnd < 0)
                {
                    if (dirty > 0 && loaded < capacity && collectEnd < 0)
                    { dirty--; collectEnd = t + 1 + Walk(width); }
                    bool moreDirty = dirty > 0 || collectEnd >= 0;
                    bool mandatory = PlatePolicy.StartDishwasher(loaded, capacity, clean, demand);
                    bool optionalWindow = loaded > 0 && !mandatory && !moreDirty && !(loaded == 1 && clean >= capacity);
                    if (!optionalWindow) optionalAt = -1;
                    else
                    {
                        if (washChoice < 0)
                        {
                            var state = WasherBatchPolicy.State(loaded, capacity, clean, demand);
                            optionalAction = washer.Choose(state, 3, Roll(actions, explore), actions.NextDouble());
                            washChoice = washStates.Count;
                            washStates.Add(state); washActions.Add(optionalAction); washExecuted.Add(false);
                        }
                        optionalAction = washActions[washChoice];
                        if (optionalAt < 0) optionalAt = t;
                        // A hold is experience only after an optional tick actually elapses.
                        if (optionalAction == 0 && t > optionalAt) washExecuted[washChoice] = true;
                    }
                    bool optionalStart = optionalWindow && (optionalAction == 1 || t - optionalAt >= 6);
                    if (loaded > 0 && collectEnd < 0 && (mandatory || optionalStart))
                    {
                        if (optionalStart && optionalAction == 1) washExecuted[washChoice] = true;
                        washStarted = t; washCount = loaded; washEnd = t + washDuration;
                        shortage |= clean == 0 || clean < demand;
                    }
                }

                for (int w = windows.Count - 1; w >= 0; w--)
                {
                    var trial = windows[w];
                    if (!trial.First.Done) trial.MinA = Math.Min(trial.MinA, Patience(trial.First,t));
                    if (!trial.Second.Done) trial.MinB = Math.Min(trial.MinB, Patience(trial.Second,t));
                    bool expired = (trial.First.Done && trial.First.Served < trial.First.Size) || (trial.Second.Done && trial.Second.Served < trial.Second.Size);
                    if (expired || (trial.Admitted && trial.First.Done && trial.Second.Done))
                    {
                        result.Samples.Add(new SimSample(1,trial.State,trial.Action,OrderWindowPolicy.Score(trial.A,trial.B,trial.MinA,trial.MinB,trial.Admitted,!expired,expired)));
                        windows.RemoveAt(w);
                    }
                }
                if (serving == null && t >= serveUntil)
                {
                    Party first = null, candidate = null; bool safe = true; int workload = 0, stock = 0, freeSlots = 0;
                    foreach (var pass in passes) { if (pass.Party != null) stock++; else if (!pass.Reserved) freeSlots++; }
                    foreach (var p in parties)
                    {
                        if (p.Done || t < p.Arrive) continue;
                        if (p.Admitted)
                        {
                            if (first == null) first = p; workload += p.Size-p.Served;
                            safe &= OrderWindowPolicy.SafeUnfinishedGroup(Patience(p,t) <= .25f,p.Served>0,p.Patience-(t-p.Arrive));
                        }
                        else if (candidate == null) candidate = p;
                    }
                    if (candidate != null)
                    {
                        bool waitedFirstDone = false;
                        foreach (var trial in windows) if (trial.Second == candidate && !trial.Admitted && trial.First.Done) waitedFirstDone = true;
                        bool admit = first == null || waitedFirstDone || Patience(candidate,t) <= .25f;
                        if (!admit && safe && !decided.Contains(candidate)
                            && !(menu.UsesPlates && OrderWindowPolicy.DeferForPass(workload-stock,candidate.Size,freeSlots,Patience(candidate,t),false)))
                        {
                            int steps = Distance(serveX,serveY,candidate.X,candidate.Y);
                            var state = OrderWindowPolicy.State(Patience(first,t),Patience(candidate,t),first.Size-first.Served,candidate.Size,steps,stock,workload);
                            int action = OrderWindowPolicy.Choose(waiter,state,Roll(actions,explore),actions.NextDouble());
                            admit = action == OrderWindowPolicy.Open;
                            windows.Add(new Window { First=first,Second=candidate,State=state,Action=action,A=Patience(first,t),B=Patience(candidate,t),MinA=Patience(first,t),MinB=Patience(candidate,t),Admitted=admit });
                            decided.Add(candidate);
                        }
                        if (admit)
                        {
                            for (int w = windows.Count-1; w >= 0; w--)
                            {
                                var trial = windows[w];
                                if (trial.Second != candidate || trial.Admitted) continue;
                                if (!trial.First.Done)
                                {
                                    result.Samples.Add(new SimSample(1,trial.State,trial.Action,OrderWindowPolicy.Score(trial.A,trial.B,Math.Min(trial.MinA,Patience(trial.First,t)),Math.Min(trial.MinB,Patience(candidate,t)),false,false,false)));
                                    windows.RemoveAt(w);
                                }
                                else trial.Admitted = true;
                            }
                            candidate.Admitted=true; candidate.AdmissionAt=t+1+Walk(Distance(serveX,serveY,candidate.X,candidate.Y));
                            serveUntil=candidate.AdmissionAt; serveX=candidate.X; serveY=candidate.Y;
                        }
                    }
                }
                // Hobs continue independently, including while the chef walks to a counter.
                for (int h = 0; h < hobs.Length; h++)
                    if (hobs[h] != null && (hobs[h].Party.Done || t >= hobs[h].BurnAt))
                    {
                        if (!hobs[h].Party.Done) result.Burned += hobs[h].Portions;
                        hobs[h].Party.Cooking -= hobs[h].Portions; hobs[h] = null;
                    }
                if (cookParty == null && t >= cookFreeAt)
                {
                    int waitingHob = -1;
                    for (int h = 0; h < hobs.Length; h++)
                        if (hobs[h] != null && (waitingHob < 0 || hobs[h].BurnAt < hobs[waitingHob].BurnAt
                            || (hobs[h].BurnAt == hobs[waitingHob].BurnAt && hobs[h].Finish < hobs[waitingHob].Finish))) waitingHob = h;
                    // Return during cooking when another preparation would miss the pickup.
                    // Positions represent the destination only while cookFreeAt blocks further work.
                    bool imminent = waitingHob >= 0 && hobs[waitingHob].Finish <= t + Walk(Distance(cookX,cookY,waitingHob,0)) + menu.PrepTicks;
                    if (imminent && Distance(cookX,cookY,waitingHob,0) > 0)
                    {
                        cookFreeAt = t + Walk(Distance(cookX,cookY,waitingHob,0));
                        cookX = waitingHob; cookY = 0;
                    }
                    if (t >= cookFreeAt)
                    {
                        int readyHob = -1;
                        for (int h = 0; h < hobs.Length; h++)
                            if (hobs[h] != null && hobs[h].Finish <= t && Distance(cookX,cookY,h,0) == 0) { readyHob = h; break; }
                        if (readyHob >= 0 && (!menu.UsesPlates || clean > 0))
                        {
                            var meal = hobs[readyHob];
                            var eligible = new List<int>(); float best = float.MaxValue;
                            for (int i = 0; i < passes.Count; i++)
                            {
                                var p = passes[i]; if (p.Reserved || p.Party != null) continue;
                                float cost = .35f * (Distance(readyHob, 0, p.X, p.Y)
                                    + Distance(serveX, serveY, p.X, p.Y) + Distance(p.X, p.Y, meal.Party.X, meal.Party.Y));
                                if (cost < best) best = cost;
                            }
                            for (int i = 0; i < passes.Count; i++)
                            {
                                var p = passes[i]; if (p.Reserved || p.Party != null) continue;
                                float cost = .35f * (Distance(readyHob, 0, p.X, p.Y)
                                    + Distance(serveX, serveY, p.X, p.Y) + Distance(p.X, p.Y, meal.Party.X, meal.Party.Y));
                                if (cost <= best + .25f) eligible.Add(i);
                            }
                            if (eligible.Count > 0)
                            {
                                int[] choices = { eligible[0], eligible[0], eligible[0], eligible[0] };
                                int[] minima = { int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue };
                                foreach (int i in eligible)
                                {
                                    var p = passes[i]; int crowd = 0;
                                    foreach (var other in passes) if (other.Party != null && Distance(p.X,p.Y,other.X,other.Y) <= 2) crowd++;
                                    int[] score = { Distance(readyHob,0,p.X,p.Y), Distance(serveX,serveY,p.X,p.Y), Distance(p.X,p.Y,meal.Party.X,meal.Party.Y), crowd };
                                    for (int a = 0; a < 4; a++) if (score[a] < minima[a]) { minima[a] = score[a]; choices[a] = i; }
                                }
                                int mask = 0;
                                for (int a = 0; a < 4; a++) { bool duplicate = false; for (int b = 0; b < a; b++) duplicate |= choices[a] == choices[b]; if (!duplicate) mask |= 1 << a; }
                                var near = passes[choices[0]];
                                int free = 0; foreach (var p in passes) if (!p.Reserved && p.Party == null) free++;
                                cookState = new[] { Math.Min(1, open / 8f), Math.Min(1, free / 8f), Math.Min(1, Distance(readyHob,0,near.X,near.Y)/15f), Math.Min(1,Distance(serveX,serveY,near.X,near.Y)/15f), Math.Min(1,Distance(near.X,near.Y,meal.Party.X,meal.Party.Y)/15f) };
                                cookAction = cook.Choose(cookState, mask, Roll(actions, explore), actions.NextDouble());
                                cookPass = choices[cookAction]; var chosen = passes[cookPass];
                                cookStarted = t; cookUntil = t + 1 + Walk(Distance(cookX,cookY,readyHob,0) + Distance(readyHob,0,chosen.X,chosen.Y));
                                cookX = chosen.X; cookY = chosen.Y; chosen.Reserved = true;
                                cookParty = meal.Party; if (menu.UsesPlates) clean--;
                                // Removing a cooked batch takes it off heat. Remaining portions occupy
                                // this station as finite preparation stock until individually dispatched.
                                meal.BurnAt = int.MaxValue;
                                if (--meal.Portions == 0) hobs[readyHob] = null;
                            }
                        }
                        else if (readyHob < 0 && !imminent)
                        {
                            for (int h = 0; h < hobs.Length; h++) if (hobs[h] == null)
                            {
                                Party target = null;
                                foreach (var p in parties)
                                {
                                    if (p.Done || !p.Admitted || t < p.AdmissionAt || t < p.Arrive) continue;
                                    int stock = 0; foreach (var pass in passes) if (pass.Party == p) stock++;
                                    if (p.Served + p.Cooking + stock + (serving == p ? 1 : 0) < p.Size) { target = p; break; }
                                }
                                if (target != null)
                                {
                                    int stock = 0; foreach (var pass in passes) if (pass.Party == target) stock++;
                                    int portions = Math.Min(Math.Max(1,menu.Batch),target.Size-target.Served-target.Cooking-stock-(serving==target?1:0));
                                    int travel = Walk(Distance(cookX,cookY,h,0));
                                    int finish = t + hobSeconds + target.Variant * Math.Max(1,menu.CookTicks/3) + travel;
                                    cookFreeAt = t + travel + menu.PrepTicks;
                                    hobs[h] = new Meal { Party = target, Finish = finish, BurnAt = finish + burnWindow, Portions = portions };
                                    target.Cooking += portions; cookX = h; cookY = 0;
                                }
                                break;
                            }
                        }
                    }
                }
                if (serving == null && t >= serveUntil)
                {
                    foreach (var p in parties)
                    {
                        if (p.Done || t < p.Arrive) continue;
                        int ready = 0, free = 0, occupied = 0, index = -1;
                        for (int i = 0; i < passes.Count; i++)
                        {
                            if (passes[i].Party == p) { ready++; if (index < 0) index = i; }
                            if (passes[i].Party != null) occupied++; else if (!passes[i].Reserved) free++;
                        }
                        if (ready == 0) continue;
                        int needed = p.Size - p.Served;
                        bool blocked = free == 0 && occupied == ready;
                        string release = MealTimingPolicy.ReleaseReason(p.Served > 0, needed, ready, true, p.Patience - (t-p.Arrive), blocked);
                        if (release == null)
                        {

                            continue;
                        }
                        p.StartedIncomplete |= p.Served == 0 && ready < needed;
                        var pass = passes[index]; pass.Party = null;
                        serveUntil = t + 1 + Walk(Distance(serveX,serveY,pass.X,pass.Y) + Distance(pass.X,pass.Y,p.X,p.Y));
                        serveX = p.X; serveY = p.Y; serving = p; break;
                    }
                }
            }
            return result;
        }
    }
}
