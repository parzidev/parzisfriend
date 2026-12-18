using System;
using System.Collections.Generic;
using System.IO;
using Kitchen;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        // Passive policy evaluation. Nothing in the planner reads these estimates.
        readonly TrainingNet training = new TrainingNet();
        readonly Dictionary<int, float> trainingDelays = new Dictionary<int, float>();
        bool trainingLoaded, showTraining = true;
        string lastTrainingEvent = "";
        float lastTrainingTime = -10f;
        static string TrainingPath => Path.Combine(Dump.Dir, "server-training-v1.bin");

        void StartTrainingDay()
        {
            if (!trainingLoaded)
            {
                training.Load(TrainingPath);
                trainingLoaded = true;
            }
            training.StartDay();
            trainingDelays.Clear();
            lastTrainingEvent = "";
            lastTrainingTime = -10f;
        }

        void SaveTraining(bool terminal)
        {
            if (terminal)
            {
                training.EndDay();
                trainingDelays.Clear();
            }
            if (training.Events == 0) return;
            try
            {
                Directory.CreateDirectory(Dump.Dir);
                training.Save(TrainingPath);
            }
            catch (Exception ex) { Debug.LogWarning("[parzisfriend] training save: " + ex.Message); }
        }

        internal bool RecordingServer => enabled && historyDay && showTraining
            && agents.Exists(a => !a.RemoveMe && a.Role == BotRole.Server);

        void ObserveWork(string kind, int bot, int amount)
        {
            if (!IsServer) return;
            int action, reward;
            switch (kind)
            {
                case "ordered": action = 0; reward = 2; break;
                case "merged": action = 3; reward = 3; break;
                case "served": action = 1; reward = 10; break;
                case "cleared": action = 2; reward = 4; break;
                case "returned": action = 3; reward = 5; break;
                case "parked": action = 3; reward = 2; break;
                case "collected": action = 2; reward = 4; break;
                case "unloaded": action = 3; reward = 3; break;
                default: return;
            }
            try
            {
                int stock = 0, trays = 0, needs = 0;
                foreach (var a in Appls)
                {
                    var item = HeldBy(a.E);
                    if (item == Entity.Null) continue;
                    int id = ItemId(item);
                    if (a.IsTable && (IsEmptyTacoTray(item) || (dirtyIds != null && dirtyIds.Contains(id))
                        || id == TableRubbish || id == DisposableRubbish)) trays++;
                    else if (!a.IsTable && id == TacoPrep.Tray) stock += TacoPortions(item);
                }
                using (var q = EntityManager.CreateEntityQuery(typeof(CAssignedTable), typeof(CWaitingForItem)))
                using (var groups = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                    foreach (var group in groups)
                    {
                        var items = EntityManager.GetBuffer<CWaitingForItem>(group);
                        for (int i = 0; i < items.Length; i++) if (!items[i].Satisfied) needs++;
                    }
                trainingDelays.TryGetValue(bot, out float blocked);
                trainingDelays.Remove(bot);
                int points = reward * amount - Math.Min(8, (int)blocked);
                var state = new[] { waitingAtDoor / 16f, needs / 12f, stock / 16f, trays / 4f, blocked / 8f };
                training.Observe(bot, state, action, points);
                lastTrainingTime = UnityEngine.Time.unscaledTime;
                lastTrainingEvent = kind;
                if (training.Events % 20 == 0) SaveTraining(false);
            }
            catch (Exception ex) { Debug.LogWarning("[parzisfriend] training sample: " + ex.Message); }
        }

        internal void DrawTraining(TrainingOverlay overlay)
        {
            if (RecordingServer && UnityEngine.Event.current.type == UnityEngine.EventType.Repaint)
                overlay.Draw(training, lastTrainingEvent, lastTrainingTime, UiLanguage.Code == "tr");
        }
    }
}
