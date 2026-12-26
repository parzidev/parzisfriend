using System;
using System.Collections.Generic;
using System.IO;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        sealed class LivePpoChoice
        {
            internal long Order;
            internal PpoPolicy.Step Step;
            internal bool Confirmed;
        }
        PpoPolicy livePpo;
        bool livePpoActive;
        bool LivePpoActive => livePpoActive;
        readonly Func<float[], int, double, int>[] livePpoPrevious = new Func<float[], int, double, int>[8];
        readonly Dictionary<float[], LivePpoChoice>[] livePpoPending = new Dictionary<float[], LivePpoChoice>[8];
        readonly List<LivePpoChoice> livePpoChoices = new List<LivePpoChoice>();
        readonly int[] livePpoCounts = new int[8];
        long livePpoOrder;
        int livePpoServed, livePpoCompleted, livePpoExpired, livePpoStalls;
        LivePpoChoice livePpoLast;

        void LivePpoStart()
        {
            if (!livePpoActive)
            {
                try { livePpo = liveAuto ? PpoPolicy.Load(LiveFile(LiveCampaignName("ppo15",".bin"))) : LocalLearning.Load(localPlayPath, () => WorkshopSeed.OpenPolicy(typeof(ChefBotSystem).Assembly, localDish)); }
                catch (Exception ex) { LiveLog("PPO inactive checkpoint: " + ex.Message); return; }
                for (int role = 0; role < 8; role++)
                    if (liveNets[role] == null) { LiveLog("PPO inactive missing role=" + role); return; }
                for (int role = 0; role < 8; role++)
                {
                    int captured = role;
                    livePpoPrevious[role] = liveNets[role].PolicyChoice;
                    livePpoPending[role] = new Dictionary<float[], LivePpoChoice>();
                    liveNets[role].PolicyChoice = (state, mask, roll) => LivePpoChoose(captured, state, mask, roll);
                }
                livePpoActive = true;
                LiveLog("PPO active updates=" + livePpo.Updates);
            }
            livePpoChoices.Clear(); livePpoLast = null;
            Array.Clear(livePpoCounts, 0, 8);
            foreach (var pending in livePpoPending) pending.Clear();
            SnapshotLivePpoProgress();
        }
        int LivePpoChoose(int role, float[] state, int mask, double roll)
        {
            float logp, value;
            int action = livePpo.Choose(role, state, mask, roll, out logp, out value);
            var pending = livePpoPending[role];
            if (pending.Count >= 8192) pending.Clear();
            pending[state] = new LivePpoChoice { Order = livePpoOrder++, Step = new PpoPolicy.Step {
                Role = role, Action = action, Mask = mask, State = (float[])state.Clone(), LogP = logp, Value = value } };
            return action;
        }
        void SnapshotLivePpoProgress()
        {
            livePpoServed = ledger == null ? 0 : ledger.Served;
            livePpoCompleted = ledger == null ? 0 : ledger.Completed;
            livePpoExpired = ledger == null ? 0 : ledger.Expired;
            livePpoStalls = ledger == null ? 0 : ledger.Stalls;
        }
        void CollectLivePpoProgress()
        {
            if (ledger == null) return;
            float reward = .35f * Math.Max(0, ledger.Served - livePpoServed)
                + .5f * Math.Max(0, ledger.Completed - livePpoCompleted)
                - .5f * Math.Max(0, ledger.Expired - livePpoExpired)
                - .15f * Math.Max(0, ledger.Stalls - livePpoStalls);
            if (livePpoLast != null) livePpoLast.Step.Reward += reward;
            SnapshotLivePpoProgress();
        }
        void LivePpoConfirmed(int role, float[] state, int action, float? reward = null)
        {
            if (!LearningSwitch.On) return;
            if (!livePpoActive || ledger == null || ledger.Closed || role < 0 || role >= 8 || state == null) return;
            if (!ledger.Started && role != 7) return;
            if (reward.HasValue && (float.IsNaN(reward.Value) || float.IsInfinity(reward.Value))) return;
            LivePpoChoice choice;
            if (!livePpoPending[role].TryGetValue(state, out choice) || choice.Step.Action != action) return;
            livePpoPending[role].Remove(state);
            if (!liveAuto && !livePpo.CanLearnDay(liveDay)) return;
            if (liveAuto && livePpoChoices.Count >= 262144) return;
            // Keep the most recent actions so terminal credit stays near the result.
            if (!liveAuto && livePpoChoices.Count == 256)
            {
                livePpoCounts[livePpoChoices[0].Step.Role]--;
                livePpoChoices.RemoveAt(0);
            }
            CollectLivePpoProgress();
            choice.Confirmed = true;
            if (reward.HasValue) choice.Step.Reward += Math.Max(-1, Math.Min(1, reward.Value));
            livePpoChoices.Add(choice); livePpoLast = choice; livePpoCounts[role]++;
        }
        void LivePpoFinish(bool won)
        {
            if (!LearningSwitch.On) return;
            if (!livePpoActive || livePpoChoices.Count == 0) return;
            CollectLivePpoProgress();
            livePpoChoices.Sort((a, b) => a.Order.CompareTo(b.Order));
            var episode = new List<PpoPolicy.Step>();
            foreach (var choice in livePpoChoices) episode.Add(choice.Step);
            episode[episode.Count - 1].Reward += won ? 1f : -1f;
            string path = liveAuto ? LiveFile(LiveCampaignName("ppo15",".bin")) : localPlayPath, temporary = path + ".live.tmp";
            try
            {
                // Clone through the checkpoint: a failed update/save leaves the active policy intact.
                livePpo.Save(temporary);
                var candidate = PpoPolicy.Load(temporary);
                candidate.Update(new List<List<PpoPolicy.Step>> { episode }, livePpo.Updates + 7919);
                if (!liveAuto) candidate.MarkServiceDay(liveDay);
                candidate.Save(temporary); PpoPolicy.Load(temporary);
                if(liveAuto) File.Replace(temporary, path, null);
                else LocalLearning.Commit(temporary, path);
                livePpo = candidate;
                LiveLog("PPO updates=" + livePpo.Updates + " decisions=" + string.Join(",", livePpoCounts) + " outcome=" + (won ? "win" : "loss"));
            }
            catch (Exception ex) { LiveLog("PPO checkpoint unchanged: " + ex.Message); }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
                livePpoChoices.Clear(); livePpoLast = null;
                foreach (var pending in livePpoPending) pending.Clear();
            }
        }
        void LivePpoStop()
        {
            if (!livePpoActive) return;
            for (int role = 0; role < 8; role++)
            {
                liveNets[role].PolicyChoice = livePpoPrevious[role];
                livePpoPending[role].Clear();
            }
            livePpoActive = false; livePpoChoices.Clear(); livePpoLast = null; livePpo = null;
        }
    }
}
