using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.IO;
using Unity.Entities;
using Kitchen;

namespace ChefBot
{
    // Stores only bot actions and timings, without customer or player identity.
    internal sealed class ServiceHistory
    {
        sealed class Row
        {
            public string Name, Status = "";
            public double Wait, Blocked;
            public readonly Dictionary<string, int> Counts = new Dictionary<string, int>();
        }
        readonly Dictionary<int, Row> rows = new Dictionary<int, Row>();
        readonly Queue<Tuple<float, string>> history = new Queue<Tuple<float, string>>();
        readonly Dictionary<string, float> recent = new Dictionary<string, float>();
        Row Get(int id, string name)
        {
            if (!rows.TryGetValue(id, out var row)) rows[id] = row = new Row();
            row.Name = name;
            return row;
        }
        public void Decision(float now, int id, string name, string text)
        {
            Get(id, name);
            history.Enqueue(Tuple.Create(now, name + " " + text.Replace('\n', ' ').Replace('\r', ' ')));
            Prune(now);
        }
        void Prune(float now)
        {
            while (history.Count > 0 && (now - history.Peek().Item1 > 30f || history.Count > 300)) history.Dequeue();
        }
        public void Sample(float now, int id, string name, string status, float elapsed, bool active)
        {
            var row = Get(id, name);
            if (row.Status != status) { row.Status = status; Decision(now, id, name, status); }
            if (!active) return;
            var state = (status ?? "").ToLowerInvariant();
            if (state.Contains("blocked") || state.Contains("stuck") || state.Contains("no free") || state.Contains("no path")) row.Blocked += elapsed;
            else if (state.Contains("waiting") || state.Contains("idle")) row.Wait += elapsed;
        }
        public bool Work(float now, int id, string name, string kind, string identity, int amount)
        {
            string key = id + "/" + kind + "/" + identity;
            if (recent.TryGetValue(key, out var last) && now - last < .75f) return false;
            recent[key] = now;
            foreach (var old in recent.Where(p => now - p.Value > 2f).Select(p => p.Key).ToList()) recent.Remove(old);
            var row = Get(id, name);
            string counter = kind;
            row.Counts[counter] = (row.Counts.TryGetValue(counter, out var count) ? count : 0) + amount;
            Decision(now, id, name, kind + " +" + amount);
            return true;
        }
        public string Render(float now)
        {
            Prune(now);
            var sb = new StringBuilder("=== BOT DAY SUMMARY\n");
            foreach (var entry in rows.OrderBy(p => p.Key))
            {
                var r = entry.Value;
                int Count(string key) => r.Counts.TryGetValue(key, out var n) ? n : 0;
                sb.AppendLine($"BOT bot={entry.Key} ad={r.Name} uretim={Count("made")} servis={Count("served")} tepsi_iade={Count("returned")} yikama={Count("washed")} temizleme={Count("cleared")} toplanan_tabak={Count("collected")} dizilen_tabak={Count("restocked")} birlestirme={Count("merged")} bekleme_sn={r.Wait:F1} engel_sn={r.Blocked:F1}");
            }
            sb.AppendLine("=== BOT DECISIONS LAST 30S");
            foreach (var e in history) sb.AppendLine($"DECISION ago={now - e.Item1:F1}s {e.Item2}");
            return sb.ToString();
        }
    }

    public partial class ChefBotSystem
    {
        ServiceHistory serviceHistory = new ServiceHistory();
        bool historyDay;
        int historySequence;
        float historyAt;
        void CaptureServiceDecision(string text)
        {
            if (historyDay && cur != null) serviceHistory.Decision(Now, cur.Index, cur.Name, text);
        }
        void RecordServiceWork(string kind, Entity item, Entity target = default, int amount = 1)
        {
            if (cur == null || !historyDay || amount <= 0) return;
            if (serviceHistory.Work(Now, cur.Index, cur.Name, kind, item + "/" + target, amount))
                ObserveWork(kind, cur.Index, amount);
        }
        void SampleServiceHistory()
        {
            LearningSwitch.On = liveAuto || cfg.Learning;
            if (HasSingleton<SPracticeMode>())
            {
                historyDay = false;
                return;
            }
            SampleRoutePause();
            SamplePlating();
            SamplePrepSequence();
            bool layout = HasSingleton<SLayout>();
            bool night = HasSingleton<SIsNightTime>();
            if (historyDay && (!layout || night))
            {
                EndMethodDay(night);
                SaveTraining(true);
                if (!night) ResetReserveDay();
                try
                {
                    Directory.CreateDirectory(Dump.Dir);
                    var text = ServiceHistoryDump();
                    File.WriteAllText(Path.Combine(Dump.Dir, "day-summary.txt"), text);
                    File.WriteAllText(Path.Combine(Dump.Dir, "day-summary-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + historySequence + ".txt"), text);
                }
                catch (Exception e) { UnityEngine.Debug.LogWarning("[parzisfriend] day summary " + e.Message); }
                historyDay = false;
            }
            if (layout && !night && !historyDay && enabled)
            {
                serviceHistory = new ServiceHistory(); historyDay = true; historySequence++;
                positionedToday.Clear();
                idleSpots.Clear(); idleResume.Clear(); idleVacated.Clear();
                StartTrainingDay();
            }
            float elapsed = Math.Min(.25f, Math.Max(0f, Now - historyAt)); historyAt = Now;
            SampleHobs(elapsed);
            ObserveDemand();
            ObservePrepOrder();
            ObserveOrderWindow(elapsed);
            if (historyDay && enabled && !Time.IsPaused) { ObserveDishwasherBatches(elapsed); ObserveManners(elapsed); }
            if (historyDay)
                foreach (var a in agents)
                {
                    bool active = enabled && !Time.IsPaused && !a.RemoveMe;
                    string status = a.Status ?? "";
                    serviceHistory.Sample(Now, a.Index, a.Name, status, elapsed, active);
                    if (active && a.Role == BotRole.Server && status.StartsWith("Blocked by traffic", StringComparison.Ordinal))
                    {
                        trainingDelays.TryGetValue(a.Index, out float delay);
                        trainingDelays[a.Index] = Math.Min(8f, delay + elapsed);
                    }
                }
        }
        string ServiceHistoryDump() => serviceHistory.Render(Now)
            + $"TRAINING washer_updates={washPriority.Updates} events={training.Events} updates={training.Updates} points={training.Points} last={lastTrainingEvent} reward={training.LastReward}\n"
            + $"TRAINING_MEAT events={meatTraining.Events} updates={meatTraining.Updates} points={meatTraining.Points} last={meatEvent} action={meatTraining.Action} reward={meatTraining.LastReward}\n"
            + $"TRAINING_COOK events={cookTraining.Events} updates={cookTraining.Updates} points={cookTraining.Points} last={lastCookEvent} reward={cookTraining.LastReward}\n"
            + $"REPLAY waiter={training.Replays}/{training.Remembered} cook={cookTraining.Replays}/{cookTraining.Remembered} washer={washPriority.Replays}/{washPriority.Remembered} (reviews/contexts)\n"
            + RouteSummary("waiter", waiterRoute, waiterRoutes)
            + RouteSummary("chef", chefRoute, chefRoutes)
            + DishLearningDump()
            + DutyMemoryDump()
            + PrepSequenceDump()
            + PlatingDump()
            + HobsDump()
            + JobsDump() + WashDump() + ReserveDump() + MannersDump() + MethodsDump()
            + MachinesDump()
            + $"ORDER_WINDOW updates={orderWindow.Updates} last={windowLast}\n";
    }
}
