using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kitchen;
using KitchenData;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    // Lets a cook start unattended cooking for any dish and come back for it. The solver lists what is
    // legal, JobPolicy decides what comes first. Steaks and shared pots keep their own schedulers.
    public partial class ChefBotSystem
    {
        sealed class AheadJob
        {
            internal int Owner, Source, Target, Stock;   // Stock = item this was started for without an order
            internal Entity Holder;
            internal Node Made;             // how it was built, to tell two fillings apart
            internal float Started, Cook, Burn;
            internal bool Oven, Parked;
            internal float Left(float now) => Parked ? 0 : Math.Max(0, Started + Cook - now);
            internal float BurnsIn(float now) => Parked || Burn <= 0 ? 0 : Math.Max(.1f, Started + Cook + Burn - now);
        }
        sealed class LiveJob { internal JobOption View; internal int Order = -1; internal Node Start, Root; internal Appl Station; internal AheadJob Rescue; }
        readonly List<AheadJob> aheadJobs = new List<AheadJob>();
        readonly Dictionary<Entity, Vector2> jobPatience = new Dictionary<Entity, Vector2>();   // last share, share per second
        readonly Dictionary<Entity, float> jobPatienceAt = new Dictionary<Entity, float>();
        float jobPace = 1;       // measured seconds per estimated second of hand work
        readonly Dictionary<int, float> jobRetry = new Dictionary<int, float>();
        string jobLast = "none"; int jobStarted, jobBurned, jobRescued;

        AheadJob AheadAt(Entity holder) => aheadJobs.FirstOrDefault(j => j.Holder == holder);
        bool AheadCooking(Appl a) => aheadJobs.Any(j => j.Holder == a.E && (a.HeldId != j.Target || j.Oven));
        void DropAhead(AheadJob job) { aheadJobs.Remove(job); ReleasePot(job.Holder, job.Owner); }
        void TrackAhead()
        {
            foreach (var job in aheadJobs.ToList())
            {
                int id = EntityManager.Exists(job.Holder) ? HeldIdOf(job.Holder) : 0;
                bool stage = id == job.Target || id == job.Source || (!job.Parked && AheadStage(job.Source, job.Target, id));
                if (stage && !OnFire(job.Holder)) continue;
                if (id != 0 && (OnFire(job.Holder) || !ServedEmpty(job.Target, id))) { jobBurned++; JobReward(job.Owner, -.4f); Log("JOB lost " + Dump.Name(job.Target) + " now " + Dump.Name(id)); }
                DropAhead(job);
            }
        }
        // The last portion was taken: an empty pot is a job well done, not food that went bad.
        bool ServedEmpty(int target, int now) => Data.TryGet<Item>(target, out var item)
            && ((item.DisposesTo != null && item.DisposesTo.ID == now) || (item.SplitDepletedItems != null && item.SplitDepletedItems.Any(d => d != null && d.ID == now)));
        // Rare meat on its way to well done is still the same job.
        bool AheadStage(int from, int target, int id)
        {
            for (int n = 0; n < 6 && from != target && Data.TryGet<Item>(from, out var item) && item.DerivedProcesses != null; n++)
            {
                var next = item.DerivedProcesses.Where(p => !p.IsBad && !p.RequiresWrapper && p.Result != null).Select(p => p.Result.ID).FirstOrDefault();
                if (next == id) return true;
                if (next == 0) return false;
                from = next;
            }
            return false;
        }
        // The customer's own choices decide whether a filled pan or pie can be theirs.
        bool AheadFits(AheadJob job)
        {
            var made = job.Made;
            while (made != null && made.Kind == NK.Process) made = made.Child;
            if (made == null || made.Kind != NK.Compose || orderTokens == null || !Data.TryGet<ItemGroup>(made.Item, out var g)) return true;
            foreach (var slot in Slots(g))
            {
                if (slot.Need >= slot.Members.Count) continue;
                if (slot.Need > 0 && !slot.Members.Any(m => orderTokens.Any(t => OrderMember(m, t)))) continue;
                foreach (int m in slot.Members.Distinct())
                    if (made.Parts.Any(p => OrderMember(p.Item, m)) != orderTokens.Any(t => OrderMember(m, t))) return false;
            }
            return true;
        }
        void AheadLeaves(Dictionary<int, Opt> awaited)
        {
            if (abstractMode || cur == null) return;
            foreach (var job in aheadJobs.OrderBy(j => j.Left(Now)))
                if (job.Owner == WorksFor && !awaited.ContainsKey(job.Target) && !Reserved.Contains(job.Holder) && AheadFits(job))
                    awaited[job.Target] = new Opt { Kind = NK.Await, Cost = 1 + job.Left(Now) * .1f, Ent = job.Holder };
        }

        IEnumerable<int> AwaitAhead(Node n)
        {
            R = false;
            var job = AheadAt(n.Holder);
            if (job == null || job.Target != n.Item || MyHeld() != Entity.Null) yield break;
            foreach (var step in CookGo(job.Holder)) yield return step;
            if (!R) yield break;
            float beside = Now, paused = pausedTotal;
            foreach (var step in WaitFor(() => HeldIdOf(job.Holder) == job.Target || !aheadJobs.Contains(job) || OnFire(job.Holder), job.Left(Now) + 15f))
            { TrackAhead(); yield return step; }
            AddStanding(Now - beside - (pausedTotal - paused));
            if (HeldIdOf(job.Holder) != job.Target) { R = false; yield break; }
            if (job.Oven) foreach (var step in StopOven(job.Holder)) yield return step;
            foreach (var step in TakeFrom(job.Holder, job.Target)) yield return step;
            if (R) DropAhead(job);
        }
        // An oven only gives food back while it is switched off.
        IEnumerable<int> StopOven(Entity oven)
        {
            for (int tries = 0; tries < 5 && !EntityManager.HasComponent<CIsInactive>(oven); tries++)
            {
                foreach (var step in Work(oven, () => EntityManager.HasComponent<CIsInactive>(oven), 1f)) yield return step;
                foreach (var step in Pause(.15f)) yield return step;
            }
            Log("oven stopped: " + EntityManager.HasComponent<CIsInactive>(oven));
        }

        // ---------- estimates, the same model the simulation uses ----------
        float JobWalk => 1.5f * jobPace;
        float ProcessTime(int item, int process, bool bad, int result = 0)
        {
            if (!Data.TryGet<Item>(item, out var it) || it.DerivedProcesses == null) return 0;
            foreach (var p in it.DerivedProcesses)
                if (p.Process != null && p.Process.ID == process && !p.RequiresWrapper && (bad ? p.IsBad || result == 0 : !p.IsBad && p.Result != null && p.Result.ID == result)) return p.Duration;
            return 0;
        }
        static float StationSpeed(Appl a, int process)
        {
            if (a != null && a.Def != null && a.Def.Processes != null)
                foreach (var p in a.Def.Processes) if (p.Process != null && p.Process.ID == process && p.Speed > 0) return p.Speed;
            return 1;
        }
        // Hand work before this plan comes back to what stands on that hob.
        bool BackAt(Node n, Entity holder, out float seconds)
        {
            seconds = 0; if (n == null) return false; float unused = 0;
            if (n.Kind == NK.Await && n.Holder == holder) { seconds = JobWalk; return true; }
            if (n.Child != null && BackAt(n.Child, holder, out seconds)) return true;
            float before = 0;
            foreach (var p in n.Parts)
            {
                if (BackAt(p, holder, out float at)) { seconds = before + at; return true; }
                before += JobHands(p, ref unused) + JobWalk;
            }
            return false;
        }
        float JobHands(Node n, ref float wait)
        {
            if (n == null) return 0;
            float s;
            switch (n.Kind)
            {
                case NK.Fetch: case NK.Pickup: return JobWalk;
                case NK.Empty: return JobHands(n.Child, ref wait) + 2 * JobWalk;   // to the bin and back
                case NK.Await: { var job = AheadAt(n.Holder); if (job != null) wait = Math.Max(wait, job.Left(Now)); return JobWalk; }
                case NK.Process:
                {
                    s = JobHands(n.Child, ref wait) + JobWalk;
                    var ws = FindWorkstation(n.Child.Item, n.Process, out bool auto);
                    float time = ProcessTime(n.Child.Item, n.Process, false, n.Item) / StationSpeed(ws, n.Process);
                    if (auto) wait += time;
                    return auto ? s : s + time;
                }
                default:
                    s = JobHands(n.Child, ref wait) + (n.Child == null ? 0 : JobWalk);
                    foreach (var p in n.Parts) s += JobHands(p, ref wait);
                    return s + Math.Max(0, n.Parts.Count - 1) * JobWalk;
            }
        }
        bool Waits(Node n) => n != null && ((n.Kind == NK.Await && (AheadAt(n.Holder)?.Left(Now) ?? 0) > 3f) || Waits(n.Child) || n.Parts.Any(Waits));
        // The deepest unattended step whose ingredients can be finished right now.
        IEnumerable<Node> StartNodes(Node n) => StartNodes(n, n != null && Closure(n).Contains(MushroomPolicy.CookedPot));
        IEnumerable<Node> StartNodes(Node n, bool sauce)
        {
            if (n == null) yield break;
            bool inner = false;
            foreach (var child in n.Parts.Concat(n.Child == null ? new Node[0] : new[] { n.Child }))
                foreach (var found in StartNodes(child, sauce)) { inner = true; yield return found; }
            if (inner || n.Kind != NK.Process || Waits(n.Child) || OwnScheduler(n.Item, sauce) || OwnScheduler(n.Child.Item, sauce)) yield break;
            if (IsAutoProcess(n.Child.Item, n.Process)) yield return n;
        }

        // Patience is a share of a table's budget; its speed is measured because decor and cards change it.
        float JobSeconds(Entity group, out float share)
        {
            share = 1;
            if (!EntityManager.Exists(group) || !EntityManager.HasComponent<CPatience>(group)) return 120;
            var p = EntityManager.GetComponentData<CPatience>(group);
            if (!p.Active || p.StartTime <= 0) return 120;
            share = Math.Max(0, Math.Min(1, p.RemainingTime / p.StartTime));
            float rate = 1f / 90;
            if (jobPatience.TryGetValue(group, out var old))
            {
                rate = old.y; float dt = Now - jobPatienceAt[group], drop = old.x - share;
                if (dt < 1f) return share / rate;
                if (drop > 0 && dt < 30) rate = Math.Max(1f / 400, Math.Min(1f / 10, rate + .5f * (drop / dt - rate)));
            }
            jobPatience[group] = new Vector2(share, rate); jobPatienceAt[group] = Now;
            return share / rate;
        }

        // R = a job was started or saved. Otherwise first is the order to plate next, or -1 to keep the usual sequence.
        int jobFirst = -1; Dictionary<int, Entity> jobPlates;
        IEnumerable<int> CookAhead(List<Order> orders, Dictionary<int, Entity> allocated)
        {
            R = false; jobFirst = -1; jobPlates = allocated;
            if (cur == null || cur.Role != BotRole.Cook || MyHeld() != Entity.Null || orders.Count == 0) yield break;
            TrackAhead();
            var mine = aheadJobs.Where(j => j.Owner == cur.Index).ToList();
            // Plates already promised to a customer are not ingredients for another order.
            var promised = new HashSet<Entity>(allocated.Values);
            var kept = Appls.Where(a => a.HasHolder && promised.Contains(HeldBy(a.E)) && Reserved.Add(a.E)).Select(a => a.E).ToList();
            List<LiveJob> jobs; JobKitchen kitchen;
            try { jobs = JobOptions(orders, allocated, mine, out kitchen); }
            finally { foreach (var holder in kept) Reserved.Remove(holder); }
            // With nothing to start or save, the existing service order is already the whole decision.
            if (!jobs.Any(j => j.View.Kind != JobKind.Finish))
            {
                if (jobs.Count == 0) { foreach (var step in SaveFood(8)) yield return step; yield break; }
                var next = jobs[JobPolicy.Rule(jobs.Select(j => j.View).ToList())];
                foreach (var step in SaveFood(next.View.Hands, next.Root)) yield return step;
                if (R) yield break;
                if (mine.Count > 0) jobFirst = next.Order;
                foreach (var step in FillWait(jobs, next)) yield return step;
                yield break;
            }
            var job = jobs[DecideJob(jobs, kitchen)];
            foreach (var step in SaveFood(job.View.Hands + job.View.Wait, job.Root, job.Rescue)) yield return step;
            if (R) yield break;
            if (job.View.Kind == JobKind.Finish)
            {
                jobFirst = job.Order;
                // Its own cooking has not begun: that comes before any other work, and nobody has to watch it.
                var begin = job.View.Wait > IdleWait ? jobs.FirstOrDefault(j => j.View.Kind == JobKind.Start && j.Order == job.Order) : null;
                if (begin != null)
                {
                    Reserved.Clear();
                    foreach (var step in StartAhead(begin.Start, begin.Station, begin.View.Hands, 0)) yield return step;
                    R = true; yield break;
                }
                foreach (var step in FillWait(jobs, job)) yield return step;
                yield break;
            }
            Reserved.Clear();
            if (job.View.Kind == JobKind.Rescue)
            {
                foreach (var step in ParkAhead(job.Rescue)) yield return step;
                R = true; yield break;
            }
            foreach (var step in StartAhead(job.Start, job.Station, job.View.Hands, 0)) yield return step;
            // Whatever is still in hand is put away by the main loop.
            R = true;
        }
        // Prepare the ingredients, put them on and walk away.
        IEnumerable<int> StartAhead(Node node, Appl station, float hands, int stock)
        {
            float began = Now; var source = node.Child.Item; Claim(CookingClaim(node.Item));   // nobody else starts the same
            var pot = PotToFill(node, out var extras);
            // Pour into the pot on the hob, or lift the pot and carry it to the ingredient: the measured time decides.
            string mixing = pot == null ? null : "pot:" + source; bool fill = false; float leftPaused = pausedTotal;
            if (pot != null)
            {
                var guess = new double[] { 3 * JobWalk, 3 * JobWalk };   // no opinion before both were timed
                fill = Methods().ChooseMeasured(mixing, PotWays, guess) == 0;
                if (fill) station = AppOf(pot.Holder) ?? station;
            }
            Reserved.Add(station.E);
            { var pickups = new HashSet<Entity>(); CollectPickups(node, pickups); foreach (var e in pickups) Reserved.Add(e); }
            Status = "Starting " + Dump.Name(node.Item);
            bool filled = false;
            if (fill) { foreach (var step in FillPot(pot, extras, source, node.Item)) yield return step; filled = R; }
            else foreach (var step in ExecHand(node.Child, 1)) yield return step;
            if (filled || (R && ItemId(MyHeld()) == source && HeldBy(station.E) == Entity.Null))
            {
                if (!filled) foreach (var step in PutOn(station.E)) yield return step;
                if (mixing != null) { PotTimed(mixing, fill, Now - began - (pausedTotal - leftPaused), R); mixing = null; }
                if (R && station.NeedsActivation)
                    foreach (var step in Work(station.E, () => !EntityManager.HasComponent<CIsInactive>(station.E), 1.5f)) yield return step;
                if (R)
                {
                    float speed = StationSpeed(station, node.Process);
                    var added = new AheadJob { Owner = WorksFor, Source = source, Target = node.Item, Stock = stock, Holder = station.E, Made = node, Oven = station.NeedsActivation,
                        Started = Now, Cook = ProcessTime(source, node.Process, false, node.Item) / speed, Burn = ProcessTime(node.Item, node.Process, true) / speed };
                    aheadJobs.Add(added); ClaimPot(station.E); jobStarted++;
                    if (hands > 1) jobPace = Math.Max(.5f, Math.Min(3f, jobPace * (1 + .2f * (Math.Min(4, (Now - began) / hands) - 1))));
                    Log("JOB started " + Dump.Name(node.Item) + " on " + station.Name + " cook=" + added.Cook.ToString("F1") + " burn=" + added.Burn.ToString("F1") + " pace=" + jobPace.ToString("F2"));
                }
            }
            if (mixing != null) PotTimed(mixing, fill, Now - began - (pausedTotal - leftPaused), false);
            if (!aheadJobs.Any(j => j.Holder == station.E && j.Target == node.Item)) { jobRetry[node.Item] = Now + 8f; Log("JOB could not start " + Dump.Name(node.Item)); }
            Release(CookingClaim(node.Item)); Reserved.Clear();
            // Done and burnt within seconds: stay for it, there is no errand short enough.
            var quick = aheadJobs.FirstOrDefault(j => j.Holder == station.E && j.Target == node.Item && !j.Parked && j.Burn > 0);
            if (quick != null && MyHeld() == Entity.Null && WayRules.TakeOff(quick.BurnsIn(Now), 2 * JobWalk))
                foreach (var step in ParkAhead(quick)) yield return step;
            R = true;
        }
        // Food is never left to burn: whatever comes next only starts when there is time to be back well before that.
        // away = seconds of the next work, root = its plan when that plan may use the food itself. R = something was taken off.
        IEnumerable<int> SaveFood(float away, Node root = null, AheadJob rescue = null)
        {
            R = false; if (cur == null || MyHeld() != Entity.Null) yield break;
            TrackAhead(); AheadJob hot = null;
            foreach (var j in aheadJobs.Where(j => j.Owner == cur.Index && !j.Parked && j.Burn > 0 && j != rescue))
            {
                float gone = root != null && BackAt(root, j.Holder, out float back) ? back : away;
                if (gone > JobWalk + .01f && WayRules.TakeOff(j.BurnsIn(Now), gone) && (hot == null || j.BurnsIn(Now) < hot.BurnsIn(Now))) hot = j;
            }
            if (hot == null) yield break;
            Log("HOT " + Dump.Name(hot.Target) + " burns in " + hot.BurnsIn(Now).ToString("F0") + "s, next work " + away.ToString("F0") + "s: taken off first");
            Reserved.Clear();
            foreach (var step in ParkAhead(hot)) yield return step;
            R = true;
        }
        // The last ingredient goes straight into the pot on the hob: no lifting, no carrying it to the crate and back.
        static readonly string[] PotWays = { "fill", "carry" };
        void PotTimed(string context, bool fill, float seconds, bool ok)
        {
            Methods().Observe(context, PotWays[fill ? 0 : 1], seconds, ok); SaveMethods();
            Log("POT " + PotWays[fill ? 0 : 1] + " seconds=" + seconds.ToString("F1") + " ok=" + ok + " " + string.Join("; ", Methods().Lines(context)));
        }
        AheadJob PotToFill(Node node, out List<Node> extras)
        {
            extras = AddedToPot(node, out var pot);
            if (extras == null || extras.Any(DirectIngredient)) return null;
            var job = AheadAt(pot.Holder);
            return job != null && job.Owner == WorksFor && !job.Parked && !job.Oven && job.Made != null && job.Made.Process == node.Process ? job : null;
        }
        IEnumerable<int> FillPot(AheadJob pot, List<Node> extras, int mixed, int cooked)
        {
            for (int i = 0; i < extras.Count; i++)
            {
                bool first = i == 0, last = i == extras.Count - 1; int before = HeldIdOf(pot.Holder);
                foreach (var step in ExecHand(extras[i], 1)) yield return step;
                if (!R || ItemId(MyHeld()) != extras[i].Item) { R = false; break; }
                foreach (var step in CookGo(pot.Holder)) yield return step;
                if (!R) break;
                if (first)
                {
                    float beside = Now, paused = pausedTotal;
                    foreach (var step in WaitFor(() => HeldIdOf(pot.Holder) == pot.Target || !aheadJobs.Contains(pot) || OnFire(pot.Holder), pot.Left(Now) + 5f)) { TrackAhead(); yield return step; }
                    AddStanding(Now - beside - (pausedTotal - paused));
                    if (HeldIdOf(pot.Holder) != pot.Target) { R = false; yield break; }
                    before = pot.Target;
                    aheadJobs.Remove(pot);   // the pot changes under our hands; nobody may count that as lost food
                }
                foreach (var step in Grab(pot.Holder)) yield return step;
                int now = HeldIdOf(pot.Holder);
                R = MyHeld() == Entity.Null && now != 0 && (!last || now == mixed || now == cooked);
                Log("JOB filled " + Dump.Name(before) + " with " + Dump.Name(extras[i].Item) + " -> " + Dump.Name(now) + " ok=" + R);
                if (!R) break;
            }
            if (R || aheadJobs.Contains(pot)) yield break;
            // Not finished: an unchanged pot stays our job, anything else is free for the planner to use.
            if (HeldIdOf(pot.Holder) == pot.Target) aheadJobs.Add(pot); else ReleasePot(pot.Holder, pot.Owner);
            R = false;
        }
        IEnumerable<int> ParkAhead(AheadJob job)
        {
            foreach (var step in AwaitAhead(new Node { Kind = NK.Await, Item = job.Target, Holder = job.Holder })) yield return step;
            if (!R) yield break;
            Snapshot();
            // Soup and the like goes straight to where the waiter helps itself.
            var open = ServesItself(job.Target) ? PortionPass(job.Target) : null;
            var spot = open != null ? open.E : BestStash(new[] { MyPos });
            if (spot == Entity.Null)
            {
                // No counter left. Rather thrown away than burnt on the hob.
                Log("JOB no counter for " + Dump.Name(job.Target) + ", throwing it away");
                foreach (var step in DiscardHeld(food: true)) yield return step;
                R = false; yield break;
            }
            foreach (var step in PutOn(spot)) yield return step;
            if (!R) yield break;
            jobRescued++; Snapshot(); var place = AppOf(spot);
            if (place != null && ServerOnDuty() && ServesItself(job.Target) && WaiterPass(place))
            {
                // Done and in reach of the waiter: no longer the cook's.
                Release(MealStockClaim(spot)); Log("PASS whole " + Dump.Name(job.Target) + " off the hob, portions=" + PortionsLeft(HeldBy(spot)));
                yield break;
            }
            job.Holder = spot; job.Parked = true; job.Oven = false;
            aheadJobs.Add(job); ClaimPot(spot);
            Log("JOB parked " + Dump.Name(job.Target));
        }

        List<LiveJob> JobOptions(List<Order> orders, Dictionary<int, Entity> allocated, List<AheadJob> mine, out JobKitchen kitchen)
        {
            var jobs = new List<LiveJob>(); var missing = new Dictionary<Entity, int>(); var need = new Dictionary<int, int>();
            var open = Enumerable.Range(0, orders.Count).Where(i => !allocated.ContainsKey(i) && OwnsAutomaticMeal(orders[i].ItemId)
                && !ClaimedByOther(MealClaim(orders[i])) && !ClaimedByOther(AutomaticMealClaim(orders[i].ItemId))).ToList();
            foreach (int i in open) { missing.TryGetValue(orders[i].Group, out int n); missing[orders[i].Group] = n + 1; }
            float soonest = float.PositiveInfinity; var seconds = new Dictionary<Entity, Vector2>();
            foreach (var group in missing.Keys) { float s = JobSeconds(group, out float share); seconds[group] = new Vector2(s, share); soonest = Math.Min(soonest, s); }
            var seen = new HashSet<string>(); var starts = new HashSet<int>();
            foreach (int i in open)
            {
                var o = orders[i];
                if (!seen.Add(o.Group.Index + "|" + MealVariant(o)) || seen.Count > 6) continue;
                if (cookRetryAfter.TryGetValue(MealClaim(o), out float retry) && Now < retry) continue;
                var root = PlanOrder(o); bool later = root == null;
                if (later)
                {
                    try { vesselsReturn = true; root = PlanOrder(o); } finally { vesselsReturn = false; solved = false; }
                    if (root == null) continue;
                }
                float wait = 0, hands = JobHands(root, ref wait) + JobWalk;
                var view = new JobOption { Kind = JobKind.Finish, Hands = hands + wait, Wait = wait, Patience = seconds[o.Group].x, PatienceShare = seconds[o.Group].y,
                    Missing = missing[o.Group], Useful = 1, Urgent = seconds[o.Group].x <= soonest };
                if (!later) jobs.Add(new LiveJob { View = view, Order = i, Root = root });
                foreach (var node in StartNodes(root))
                {
                    if (LacksVessel(node)) continue;
                    int same = open.Count(k => orders[k].ItemId == o.ItemId), cooking = aheadJobs.Count(j => j.Target == node.Item);
                    int portions = Data.TryGet<Item>(node.Item, out var made) && made.SplitCount > 0 ? Math.Min(8, made.SplitCount) : 1;
                    if (ClaimedByOther(CookingClaim(node.Item)) || cooking * portions >= same || (jobRetry.TryGetValue(node.Item, out float again) && Now < again) || !starts.Add(node.Item)) continue;
                    var station = StartStation(node);
                    if (station == null) continue;
                    float unused = 0, speed = StationSpeed(station, node.Process); var start = view;
                    start.Kind = JobKind.Start; start.Hands = JobHands(node.Child, ref unused) + JobWalk; start.Wait = 0;
                    start.Cook = ProcessTime(node.Child.Item, node.Process, false, node.Item) / speed; start.Burn = ProcessTime(node.Item, node.Process, true) / speed;
                    start.Useful = Math.Min(portions, same - cooking * portions);
                    jobs.Add(new LiveJob { View = start, Order = i, Start = node, Root = node.Child, Station = station });
                }
            }
            foreach (var job in mine.Where(j => !j.Parked && j.Burn > 0 && j.Left(Now) <= 0))
                jobs.Add(new LiveJob { Rescue = job, View = new JobOption { Kind = JobKind.Rescue, Hands = 1.5f * JobWalk, Burn = job.BurnsIn(Now), Patience = float.IsInfinity(soonest) ? 120 : soonest, PatienceShare = 1, Useful = 1 } });
            var stations = Appls.Where(a => HobSpeed(a) > 0 || a.NeedsActivation).ToList();
            var burning = mine.Where(j => !j.Parked && j.Burn > 0).Select(j => j.BurnsIn(Now)).DefaultIfEmpty(0).Min();
            kitchen = new JobKitchen { Stations = stations.Count, FreeStations = stations.Count(HobFree), Running = mine.Count(j => !j.Parked), Open = open.Count, NextBurn = burning };
            return jobs;
        }

        // ---------- learning ----------
        sealed class JobTrace { internal readonly List<JobPolicy.Step> Steps = new List<JobPolicy.Step>(); internal float At; internal int Completed, Expired; }
        readonly Dictionary<int, JobTrace> jobTraces = new Dictionary<int, JobTrace>();
        readonly List<JobPolicy.Step> jobBatch = new List<JobPolicy.Step>();
        JobPolicy jobPolicy; string jobPolicyRoot;
        string JobPath => Path.Combine(TrainingRoot, "jobs-v1.bin");
        JobPolicy Jobs()
        {
            if (jobPolicyRoot == TrainingRoot) return jobPolicy;
            jobPolicyRoot = TrainingRoot; jobPolicy = null; jobBatch.Clear();
            try
            {
                using (var file = File.Exists(JobPath) ? File.OpenRead(JobPath) : typeof(ChefBotSystem).Assembly.GetManifestResourceStream("ChefBot.Seed.jobs-v1.bin"))
                    if (file != null) jobPolicy = JobPolicy.Load(file);
                if (jobPolicy != null) jobBatch.AddRange(jobPolicy.LoadWaiting(JobPath + ".waiting"));
            }
            catch (Exception ex) { Log("JOB policy unavailable, using the fixed rule: " + ex.Message); }
            return jobPolicy;
        }
        int DecideJob(List<LiveJob> jobs, JobKitchen kitchen)
        {
            var options = jobs.Select(j => j.View).ToList(); var policy = Jobs(); int action;
            if (policy == null || options.Count == 1) action = JobPolicy.Rule(options);
            else
            {
                bool learn = LiveLearningActive && LearningSwitch.On;
                var step = policy.Choose(JobPolicy.Features(options, kitchen), learn ? dutyRandom.NextDouble() : -1); action = step.Action;
                if (learn)
                {
                    if (!jobTraces.TryGetValue(cur.Index, out var trace)) jobTraces[cur.Index] = trace = new JobTrace { Completed = ledger.Completed, Expired = ledger.Expired };
                    SettleJob(trace); trace.Steps.Add(step); trace.At = liveServiceClock;
                }
            }
            var chosen = options[action];
            jobLast = chosen.Kind + " hands=" + chosen.Hands.ToString("F0") + " cook=" + chosen.Cook.ToString("F0") + " patience=" + chosen.Patience.ToString("F0") + " options=" + options.Count;
            Log("JOB " + jobLast + (policy == null ? " rule" : " updates=" + policy.Updates));
            return action;
        }
        void SettleJob(JobTrace trace)
        {
            if (trace.Steps.Count > 0)
            {
                var last = trace.Steps[trace.Steps.Count - 1]; last.Seconds = liveServiceClock - trace.At;
                last.Reward += .5f * Math.Max(0, ledger.Completed - trace.Completed) - 3f * Math.Max(0, ledger.Expired - trace.Expired) - .003f * last.Seconds;
            }
            trace.Completed = ledger.Completed; trace.Expired = ledger.Expired;
        }
        // Only the cook that did the work is paid for it.
        void JobReward(int cook, float reward)
        {
            if (jobTraces.TryGetValue(cook, out var trace) && trace.Steps.Count > 0) trace.Steps[trace.Steps.Count - 1].Reward += reward;
        }
        void FinishJobDay(bool won)
        {
            if (!LearningSwitch.On) { ResetJobDay(); return; }
            int decisions = 0;
            foreach (var trace in jobTraces.Values)
            {
                SettleJob(trace); if (trace.Steps.Count == 0) continue;
                trace.Steps[trace.Steps.Count - 1].Reward += won ? 2 : 0;
                JobPolicy.Finish(trace.Steps); jobBatch.AddRange(trace.Steps); decisions += trace.Steps.Count;
            }
            LiveLog("JOB day won=" + won + " decisions=" + decisions + " waiting=" + jobBatch.Count + " started=" + jobStarted + " burned=" + jobBurned + " rescued=" + jobRescued);
            ResetJobDay();
            // One service is too little evidence; learn from several together in one small step.
            if (jobPolicy == null) return;
            if (jobBatch.Count < 256) { KeepWaiting(jobPolicy, JobPath, jobBatch); return; }
            string temporary = JobPath + ".live";
            try
            {
                jobPolicy.Save(temporary); JobPolicy next; using (var file = File.OpenRead(temporary)) next = JobPolicy.Load(file);
                next.Rate = .0001f; float kl = next.Update(jobBatch, next.Updates + 7919, 3, .01f);
                next.Save(JobPath); jobPolicy = next; jobBatch.Clear(); KeepWaiting(next, JobPath, jobBatch);
                LiveLog("JOB policy updates=" + next.Updates + " kl=" + kl.ToString("F4"));
            }
            catch (Exception ex) { LiveLog("JOB policy unchanged: " + ex.Message); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        void KeepWaiting(JobPolicy policy, string path, List<JobPolicy.Step> batch)
        {
            try { Directory.CreateDirectory(TrainingRoot); policy.SaveWaiting(path + ".waiting", batch); }
            catch (Exception ex) { LiveLog("JOB waiting decisions not kept: " + ex.Message); }
        }
        void ResetJobDay()
        {
            jobTraces.Clear(); aheadJobs.Clear(); jobRetry.Clear(); jobPatience.Clear(); jobPatienceAt.Clear(); jobFirst = -1; jobStarted = jobBurned = jobRescued = 0;
        }
        string JobsDump() => "JOBS policy=" + (jobPolicy == null ? "rule" : "updates " + jobPolicy.Updates) + " waiting=" + jobBatch.Count + " pace=" + jobPace.ToString("F2")
            + " started=" + jobStarted + " burned=" + jobBurned + " rescued=" + jobRescued + " last=" + jobLast
            + string.Concat(aheadJobs.Select(j => "\n  " + Dump.Name(j.Target) + (j.Parked ? " parked" : " left=" + j.Left(Now).ToString("F0") + " burns=" + j.BurnsIn(Now).ToString("F0")))) + "\n";
    }
}
