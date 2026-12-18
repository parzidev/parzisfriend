using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        // This model belongs to the waiter. Adding a dishwasher never resets it.
        readonly TrainingNet training = new TrainingNet();
        readonly Dictionary<int, float> trainingDelays = new Dictionary<int, float>();
        bool trainingLoaded, showTraining = true;
        string lastTrainingEvent = "";
        float lastTrainingTime = -10f;
        static string TrainingPath => Path.Combine(Dump.Dir, "rookie-waiter-v1.bin");

        void StartTrainingDay()
        {
            if (!trainingLoaded)
            {
                training.Load(TrainingPath);
                washPriority.Load(WashPriorityPath);
                trainingLoaded = true;
            }
            training.StartDay();
            washPriority.StartDay();
            dutyTurns.Clear();
            trainingDelays.Clear();
            lastTrainingEvent = "";
            lastTrainingTime = -10f;
        }

        void SaveTraining(bool terminal)
        {
            if (terminal)
            {
                training.EndDay();
                dutyTurns.Clear();
                trainingDelays.Clear();
            }
            if (training.Events == 0 && washPriority.Events == 0) return;
            try
            {
                Directory.CreateDirectory(Dump.Dir);
                if (training.Events > 0) training.Save(TrainingPath);
                if (washPriority.Events > 0) washPriority.Save(WashPriorityPath);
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
                case "merged": action = 2; reward = 3; break;
                case "served": action = 1; reward = 10; break;
                case "cleared": action = 2; reward = 4; break;
                case "returned": action = 2; reward = 5; break;
                case "parked": action = 2; reward = 2; break;
                case "collected": action = 2; reward = 4; break;
                case "unloaded": action = 2; reward = 3; break;
                case "washed": action = 3; reward = 8; break;
                case "restocked": action = 3; reward = 3; break;
                default: return;
            }
            try
            {
                trainingDelays.TryGetValue(bot, out float blocked);
                trainingDelays.Remove(bot);
                int points = reward * amount - Math.Min(8, (int)blocked);
                if (dutyTurns.TryGetValue(bot, out var turn))
                {
                    turn.Blocked += blocked;
                    if ((turn.Action == DutyPolicy.Wash && (kind == "washed" || kind == "restocked"))
                        || (turn.Action != DutyPolicy.Wash && (kind == "served" || kind == "ordered")))
                        turn.Succeeded = true;
                    training.ShowEvent(turn.State, action, points);
                }
                else
                {
                    // Forced actions remain examples even after another bot takes over washing.
                    var state = DutyState(out _, out _);
                    training.LearnChoice(bot, state, action, DutyPolicy.Outcome(action, true, state, 0, blocked));
                    training.ShowEvent(state, action, points);
                }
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
