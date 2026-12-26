using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        sealed class WashEpisode
        {
            internal readonly List<JobPolicy.Step> Steps = new List<JobPolicy.Step>();
            internal int Action = -1, Loaded, Clean, Dirty, Demand;
            internal float DecidedAt, SettledAt, Blocked; internal int Expired;
        }
        readonly Dictionary<Entity, WashEpisode> washEpisodes = new Dictionary<Entity, WashEpisode>();
        readonly List<JobPolicy.Step> washBatch = new List<JobPolicy.Step>();
        JobPolicy washPolicy; string washPolicyRoot, washLast = "none"; int washStarts, washPartial;
        string WashPath => Path.Combine(TrainingRoot, "washer-start-v1.bin");

        JobPolicy WashNet()
        {
            if (washPolicyRoot == TrainingRoot) return washPolicy;
            washPolicyRoot = TrainingRoot; washPolicy = null; washBatch.Clear(); washEpisodes.Clear();
            try
            {
                using (var file = File.Exists(WashPath) ? File.OpenRead(WashPath) : typeof(ChefBotSystem).Assembly.GetManifestResourceStream("ChefBot.Seed.washer-start-v1.bin"))
                    if (file != null) washPolicy = JobPolicy.Load(file);
                if (washPolicy != null) washBatch.AddRange(washPolicy.LoadWaiting(WashPath + ".waiting"));
            }
            catch (Exception ex) { Log("WASH policy unavailable, using the fixed rule: " + ex.Message); }
            return washPolicy;
        }
        WashView WashState(Appl washer, CItemProvider load)
        {
            DishwasherStock(washer, out int ready, out int outstanding);
            var sources = Appls.Where(a => a.E != washer.E && !BulkWasher(a) && !a.IsSink && !a.IsBin
                && (a.HeldId == 0 || dirtyIds.Contains(a.HeldId)) && DishAvailable(a) && LiveDishSource(a.E)).ToList();
            int dirty = sources.Sum(a => a.IsTable ? Math.Max(1, DishesOnTable(a)) : Math.Max(1, LiveProviderCount(a.E)))
                + agents.Count(bot => !bot.RemoveMe && EntityManager.Exists(bot.Me) && dirtyIds.Contains(ItemId(HeldBy(bot.Me))));
            // There and back at walking speed, plus the two grabs.
            float gather = sources.Count == 0 ? 3f : sources.Min(a => (a.Pos - washer.Pos).magnitude) + .8f;
            int eating = 0;
            foreach (var a in Appls.Where(a => a.IsTable && a.HeldId != 0 && !dirtyIds.Contains(a.HeldId))) eating++;
            float cycle = EntityManager.HasComponent<CTakesDuration>(washer.E) ? EntityManager.GetComponentData<CTakesDuration>(washer.E).Total : 10f;
            return new WashView { Loaded = load.Available, Capacity = load.Maximum, Clean = ready, Demand = outstanding, Dirty = dirty, Eating = eating, Gather = gather, Cycle = cycle };
        }
        // Several callers ask in one frame. A choice holds until the kitchen changes or a short time passes.
        bool WashDecision(Appl washer, CItemProvider load)
        {
            var view = WashState(washer, load);
            if (!WashStart.Choice(view)) return view.Loaded > 0;
            if (!washEpisodes.TryGetValue(washer.E, out var ep)) washEpisodes[washer.E] = ep = new WashEpisode { SettledAt = washerClock, Expired = ledger == null ? 0 : ledger.Expired };
            bool same = ep.Action >= 0 && ep.Loaded == view.Loaded;
            if (same && ep.Action == WashStart.Start) return true;   // someone is already walking over to press it
            if (same && washerClock - ep.DecidedAt < 1.5f && ep.Clean == view.Clean && ep.Dirty == view.Dirty && ep.Demand == view.Demand) return false;
            var policy = WashNet();
            if (policy == null) ep.Action = WashStart.Rule(view);
            else
            {
                bool learn = LiveLearningActive && LearningSwitch.On && ledger != null;
                var step = policy.Choose(WashStart.Features(view), learn ? dutyRandom.NextDouble() : -1);
                ep.Action = step.Action;
                if (learn) { SettleWash(ep); ep.Steps.Add(step); }
            }
            ep.Loaded = view.Loaded; ep.Clean = view.Clean; ep.Dirty = view.Dirty; ep.Demand = view.Demand; ep.DecidedAt = washerClock;
            washLast = (ep.Action == WashStart.Start ? "start " : "wait ") + view.Loaded + "/" + view.Capacity + " clean=" + view.Clean + " demand=" + view.Demand
                + " dirty=" + view.Dirty + " gather=" + view.Gather.ToString("F1") + " cycle=" + view.Cycle.ToString("F0");
            Log("WASH " + washLast + (policy == null ? " rule" : " updates=" + policy.Updates));
            return ep.Action == WashStart.Start;
        }
        void WashStarted(Entity washer, int loaded, int capacity)
        {
            washStarts++; if (loaded < capacity) washPartial++;
            if (washEpisodes.TryGetValue(washer, out var ep)) ep.Action = -1;
        }
        // Called about four times a second: a meal that waits only for a plate is what the choice costs.
        void ObserveWash(float elapsed, int ready, int demand)
        {
            if (demand > 0 && ready == 0) foreach (var ep in washEpisodes.Values) ep.Blocked += elapsed;
        }
        void SettleWash(WashEpisode ep)
        {
            int expired = ledger == null ? ep.Expired : ledger.Expired;
            if (ep.Steps.Count > 0)
            {
                var last = ep.Steps[ep.Steps.Count - 1]; last.Seconds += washerClock - ep.SettledAt;
                last.Reward -= .04f * ep.Blocked + (expired > ep.Expired && ep.Blocked > 0 ? 3f : 0);
            }
            ep.Blocked = 0; ep.Expired = expired; ep.SettledAt = washerClock;
        }
        void FinishWashDay(bool won)
        {
            if (!LearningSwitch.On) { ResetWashDay(); return; }
            int decisions = 0;
            foreach (var ep in washEpisodes.Values)
            {
                SettleWash(ep); if (ep.Steps.Count == 0) continue;
                ep.Steps[ep.Steps.Count - 1].Reward += won ? .5f : 0;
                JobPolicy.Finish(ep.Steps); washBatch.AddRange(ep.Steps); decisions += ep.Steps.Count;
            }
            LiveLog("WASH day won=" + won + " decisions=" + decisions + " waiting=" + washBatch.Count + " starts=" + washStarts + " partial=" + washPartial);
            ResetWashDay();
            if (washPolicy == null) return;
            if (washBatch.Count < 64) { KeepWaiting(washPolicy, WashPath, washBatch); return; }
            string temporary = WashPath + ".live";
            try
            {
                washPolicy.Save(temporary); JobPolicy next; using (var file = File.OpenRead(temporary)) next = JobPolicy.Load(file);
                next.Rate = .0001f; float kl = next.Update(washBatch, next.Updates + 104729, 3, .01f);
                next.Save(WashPath); washPolicy = next; washBatch.Clear(); KeepWaiting(next, WashPath, washBatch);
                LiveLog("WASH policy updates=" + next.Updates + " kl=" + kl.ToString("F4"));
            }
            catch (Exception ex) { LiveLog("WASH policy unchanged: " + ex.Message); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        void ResetWashDay() { washEpisodes.Clear(); washStarts = washPartial = 0; }
        string WashDump() => "WASH policy=" + (washPolicy == null ? "rule" : "updates " + washPolicy.Updates) + " waiting=" + washBatch.Count
            + " starts=" + washStarts + " partial=" + washPartial + " last=" + washLast + "\n";
    }
}
