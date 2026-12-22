using System;
using System.Collections.Generic;

namespace ChefBot
{
    // A single chef supplies several autonomous appliances. All durations are
    // synthetic workload seconds from Menu, not measurements of the game.
    internal sealed class Kitchen
    {
        sealed class TimingChoice
        {
            internal float[] State;
            internal int Action, At;
        }
        sealed class Batch
        {
            internal int Variant, Prep, Cook, Age, Portions, Stage;
            internal float[] Decision;
            internal int Action, Started;
            internal readonly List<TimingChoice> Timing = new List<TimingChoice>();
        }
        readonly Menu menu;
        readonly TrainingNet[] nets;
        readonly Random random;
        readonly List<SimSample> samples;
        readonly bool explore;
        readonly int capacity, speed;
        readonly int[] demand;
        readonly int[] requestedAt;
        int requestSequence;
        readonly List<Batch> batches = new List<Batch>();
        readonly List<Batch> ready = new List<Batch>();
        internal int Time { get; private set; }
        internal int Waste { get; private set; }
        internal int Burned => Waste;
        internal int Completed { get; private set; }
        internal int Produced { get; private set; }
        internal int Discarded { get; private set; }
        internal int RemainingFood
        {
            get
            {
                int n = 0;
                foreach (var b in batches) n += b.Portions;
                foreach (var b in ready) n += b.Portions;
                return n;
            }
        }
        internal int ReadyCapacity => Math.Max(8, menu.Batch * menu.Variants);
        internal int ReadyFood => ready.Count;
        void TimingOutcome(Batch b, bool pickedUp, int portions)
        {
            foreach (var c in b.Timing)
            {
                float result = pickedUp ? 1f - Math.Min(2f, (Time - c.At) / 120f) : -1f;
                samples.Add(new SimSample(6, c.State, c.Action, result * portions / menu.Batch));
            }
        }
        void Discard(Batch b)
        {
            TimingOutcome(b, false, b.Portions);
            samples.Add(new SimSample(3, b.Decision, b.Action, -(float)b.Portions / menu.Batch));
            Discarded += b.Portions;
        }
        internal int DiscardRemainder()
        {
            int count = RemainingFood;
            foreach (var b in batches) Discard(b);
            foreach (var b in ready) Discard(b);
            batches.Clear(); ready.Clear();
            Array.Clear(demand, 0, demand.Length);
            return count;
        }
        internal int LaborSeconds { get; private set; }
        internal int Queue { get { int n = 0; foreach (int d in demand) n += d; return n; } }

        internal Kitchen(Menu menu, TrainingNet[] nets, Random random,
            List<SimSample> samples, bool explore, int upgradeLevel)
        {
            this.menu = menu; this.nets = nets; this.random = random;
            this.samples = samples; this.explore = explore;
            demand = new int[menu.Variants];
            requestedAt = new int[menu.Variants];
            capacity = Math.Max(1, menu.Stations - 1) + Math.Min(2, Math.Max(0, upgradeLevel) / 2);
            speed = 1 + Math.Min(2, Math.Max(0, upgradeLevel) / 3);
        }
        internal void Request(int variant)
        {
            Validate(variant);
            if (demand[variant] == 0) requestedAt[variant] = ++requestSequence;
            demand[variant]++;
        }
        void Validate(int variant)
        {
            if (variant < 0 || variant >= demand.Length) throw new ArgumentOutOfRangeException(nameof(variant));
        }
        internal bool CanPickup(int variant)
        {
            Validate(variant);
            if (demand[variant] == 0) return false;
            foreach (var b in ready) if (b.Variant == variant && b.Portions > 0) return true;
            return false;
        }
        internal bool TryPickup(int variant)
        {
            Validate(variant);
            if (demand[variant] == 0) return false;
            foreach (var b in ready)
                if (b.Variant == variant && b.Portions > 0)
                {
                    b.Portions--; demand[variant]--; Completed++;
                    TimingOutcome(b, true, 1);
                    // Credit follows a portion actually collected by the waiter.
                    samples.Add(new SimSample(3, b.Decision, b.Action,
                        (1f - Math.Min(2f, (Time - b.Started) / 120f)) / menu.Batch));
                    if (b.Portions == 0) ready.Remove(b);
                    return true;
                }
            return false;
        }
        int Supply(int variant)
        {
            int n = 0;
            foreach (var b in batches) if (b.Variant == variant) n += b.Portions;
            foreach (var b in ready) if (b.Variant == variant) n += b.Portions;
            return n;
        }
        int ReadyCount(int variant)
        {
            int n = 0; foreach (var b in ready) if (b.Variant == variant) n += b.Portions; return n;
        }
        int Appliances()
        {
            int n = 0; foreach (var b in batches) if (b.Stage == 2) n++; return n;
        }
        float[] State()
        {
            int cooked = 0, prepped = 0, stock = 0; float risk = 0;
            foreach (var b in batches)
            {
                if (b.Stage == 1) prepped++;
                if (b.Stage == 2 && b.Cook <= 0)
                {
                    cooked++; if (menu.BurnTicks > 0) risk = Math.Max(risk, (float)b.Age / menu.BurnTicks);
                }
            }
            foreach (var b in ready) stock += b.Portions;
            return new[] { Math.Min(1, Queue / 12f), (float)Appliances() / capacity,
                Math.Min(1, prepped / 4f), Math.Min(1, cooked / 3f), Math.Min(1, risk), Math.Min(1, stock / 8f) };
        }
        int Choose(int role, float[] state, int mask) => nets[role].Choose(state, mask,
            explore ? random.NextDouble() : .999999, random.NextDouble());
        internal void Advance(int seconds)
        { Advance(seconds, true); }
        internal void Advance(int seconds, bool chefAvailable)
        {
            if (seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
            for (int s = 0; s < seconds; s++) Tick(chefAvailable);
        }
        void Tick(bool chefAvailable)
        {
            Time++;
            for (int i = batches.Count - 1; i >= 0; i--)
            {
                var b = batches[i];
                if (b.Stage != 2) continue;
                if (b.Cook > 0) b.Cook--;
                else if (menu.BurnTicks > 0 && ++b.Age > menu.BurnTicks)
                {
                    Waste += b.Portions;
                    samples.Add(new SimSample(3, b.Decision, b.Action, -1));
                    TimingOutcome(b, false, b.Portions);
                    batches.RemoveAt(i);
                }
            }
            if (!chefAvailable) return;
            Batch retrieve = null, prep = null, load = null, portion = null;
            foreach (var b in batches)
            {
                if (b.Stage == 0 && prep == null) prep = b;
                if (b.Stage == 1 && load == null && Appliances() < capacity) load = b;
                if (b.Stage == 2 && b.Cook <= 0 && (retrieve == null || b.Age > retrieve.Age)) retrieve = b;
                if (b.Stage == 3 && (portion == null ||
                    (demand[b.Variant] > ReadyCount(b.Variant) && demand[portion.Variant] <= ReadyCount(portion.Variant)))) portion = b;
            }
            Batch surplus = null;
            foreach (var b in ready)
                if (ReadyCount(b.Variant) > demand[b.Variant]) { surplus = b; break; }
            if (ready.Count >= ReadyCapacity && surplus == null) portion = null;
            int missing = 0;
            for (int v = 0; v < demand.Length; v++) missing += Math.Max(0, demand[v] - Supply(v));
            // Bound prep storage as well as appliances; no unlimited free staging.
            bool canStart = missing > 0 && batches.Count < capacity + 2;
            int mask = (retrieve != null ? 1 : 0) | (prep != null || canStart ? 2 : 0)
                | (load != null ? 4 : 0) | (portion != null ? 8 : 0);
            if (mask == 0) return;
            var state = State(); int action = Choose(6, state, mask);
            foreach (var b in batches)
                if (b.Stage == 2 && b.Cook <= 0 && !(action == 0 && b == retrieve))
                    b.Timing.Add(new TimingChoice { State = state, Action = action, At = Time });
            LaborSeconds++;
            if (action == 0)
            {
                retrieve.Timing.Add(new TimingChoice { State = state, Action = action, At = Time });
                retrieve.Stage = 3;
            }
            else if (action == 1)
            {
                if (prep == null) { prep = StartBatch(); batches.Add(prep); }
                prep.Timing.Add(new TimingChoice { State = state, Action = action, At = Time });
                prep.Prep -= speed;
                if (prep.Prep <= 0) prep.Stage = menu.CookTicks > 0 ? 1 : 3;
            }
            else if (action == 2)
            {
                load.Timing.Add(new TimingChoice { State = state, Action = action, At = Time });
                load.Stage = 2;
            }
            else
            {
                // Clearing surplus uses this labor tick; portioning waits for the next.
                if (ready.Count >= ReadyCapacity)
                {
                    surplus.Timing.Add(new TimingChoice { State = state, Action = action, At = Time });
                    Discard(surplus); ready.Remove(surplus); return;
                }
                portion.Timing.Add(new TimingChoice { State = state, Action = action, At = Time });
                // Portioning and handoff preparation each consume chef labor.
                var served = new Batch { Variant = portion.Variant, Portions = 1,
                    Decision = portion.Decision, Action = portion.Action, Started = portion.Started };
                served.Timing.AddRange(portion.Timing);
                ready.Add(served); Produced++; portion.Portions--;
                if (portion.Portions == 0) batches.Remove(portion);
            }
        }
        Batch StartBatch()
        {
            var candidates = new List<int>();
            for (int v = 0; v < demand.Length; v++) if (demand[v] > Supply(v)) candidates.Add(v);
            candidates.Sort((a, b) => requestedAt[a].CompareTo(requestedAt[b]));
            int most = candidates[0], least = most;
            foreach (int v in candidates)
            {
                if (demand[v] - Supply(v) > demand[most] - Supply(most)) most = v;
                if (v < least) least = v;
            }
            // Different sequencing choices compete on actual pickups and burns.
            int[] choices = { candidates[0], most, candidates[candidates.Count - 1], least };
            int mask = 0;
            for (int a = 0; a < 4; a++)
            {
                bool duplicate = false;
                for (int b = 0; b < a; b++) if (choices[b] == choices[a]) duplicate = true;
                if (!duplicate) mask |= 1 << a;
            }
            var state = State(); int action = Choose(3, state, mask), variant = choices[action];
            // Steak doneness is cooking time; other variants require assembly.
            int extraPrep = menu.Name == "steak" ? 0 : variant;
            int extraCook = menu.Name == "steak" ? variant * 2 : 0;
            return new Batch { Variant = variant, Prep = menu.PrepTicks + extraPrep,
                Cook = Math.Max(0, menu.CookTicks + extraCook - speed + 1),
                Portions = menu.Batch, Decision = state, Action = action, Started = Time };
        }
    }
}
