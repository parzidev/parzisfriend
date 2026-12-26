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
        bool trainingLoaded;
        internal enum TrainingView { Hidden, Visible }
        const string TrainingViewKey = "parzisfriend.trainingView";
        TrainingView trainingView = TrainingView.Hidden;
        internal TrainingView CurrentTrainingView => trainingView;
        void LoadTrainingView()
        {
            int value = PlayerPrefs.GetInt(TrainingViewKey, 0);
            trainingView = value > 0 ? TrainingView.Visible : TrainingView.Hidden;   // older versions also stored a side view
        }
        internal void SetTrainingView(TrainingView view)
        {
            if (view == trainingView) return;
            trainingView = view;
            PlayerPrefs.SetInt(TrainingViewKey, (int)view);
            PlayerPrefs.Save();
        }
        string CookTrainingPath => Path.Combine(TrainingRoot, "rookie-cook-v1.bin");
        string lastTrainingEvent = "";
        float lastTrainingTime = -10f;
        string DutyMemoryPath => Path.Combine(TrainingRoot, "rookie-duty-memory-v1.bin");
        string DutyMemoryDump() => dutyMemory.Summary;
        void SaveDutyMemory()
        {
            if (!LearningSwitch.On) return;
            if (dutyMemory.Updates == 0) return;
            try { Directory.CreateDirectory(Dump.Dir); dutyMemory.Save(DutyMemoryPath); }
            catch (Exception ex) { Debug.LogWarning("[parzisfriend] duty memory save: " + ex.Message); }
        }
        string TrainingPath => Path.Combine(TrainingRoot, "rookie-waiter-v1.bin");

        void StartTrainingDay()
        {
            dayMethods = Methods().Copy();
            if (!trainingLoaded)
            {
                training.Load(TrainingPath);
                dutyMemory.Load(DutyMemoryPath);
                orderWindow.Load(OrderWindowPath);
                hobPolicy.Load(HobPath);
                hobSaved = hobPolicy.Updates;
                plating.Load(PlatingPath);
                platingSaved = plating.Updates;
                prepSequence.Load(PrepSequencePath);
                prepSequenceSaved = prepSequence.Updates;
                waiterRoutes.Load(WaiterRoutePath);
                chefRoutes.Load(ChefRoutePath);
                mealTiming.Load(MealTimingPath);
                cookTraining.Load(CookTrainingPath);
                meatTraining.Load(MeatTrainingPath);
                machines.Load(MachinePath);
                washPriority.Load(WashPriorityPath);
                trainingLoaded = true;
            }
            platingJobs.Clear();
            ResetRouteDay();
            prepTrials.Clear();
            StartDishLearningDay();
            training.StartDay();
            orderWindow.StartDay(); ResetOrderWindows(); windowLast = "none";
            mealTiming.StartDay();
            mealTimingTurns.Clear();
            mealSignal = default;
            signalGroup = Unity.Entities.Entity.Null;
            heldMealGroups.Clear(); leftToWaiter.Clear(); keptPlates.Clear(); helpFor.Clear(); helpAgain.Clear(); partRetry.Clear(); partsLookAt = 0;
            mealTimingObservedAt = Now;
            cookTraining.StartDay();
            meatTraining.StartDay();
            meatEvent = "";
            lastMeatBot = -1;
            ResetCookTrainingDay();
            washPriority.StartDay();
            dutyTurns.Clear();
            trainingDelays.Clear();
            lastTrainingEvent = "";
            lastTrainingTime = -10f;
        }

        // Persist completed learning only. Never end a live trial to checkpoint it.
        float nextCheckpointRetry;
        void CheckpointLearning()
        {
            if (!trainingLoaded || Now < nextCheckpointRetry || HasSingleton<Kitchen.SPracticeMode>()) return;
            void Write(string path, Action<string> save)
            {
                try { Directory.CreateDirectory(Dump.Dir); save(path); }
                catch (Exception ex)
                {
                    nextCheckpointRetry = Now + 2f;
                    Debug.LogWarning("[parzisfriend] checkpoint " + path + " " + ex.Message);
                }
            }
            if (training.Dirty) Write(TrainingPath, training.Save);
            if (cookTraining.Dirty) Write(CookTrainingPath, cookTraining.Save);
            if (washPriority.Dirty) Write(WashPriorityPath, washPriority.Save);
            if (mealTiming.Dirty) Write(MealTimingPath, mealTiming.Save);
            if (orderWindow.Dirty) Write(OrderWindowPath, orderWindow.Save);
            if (meatTraining.Dirty) Write(MeatTrainingPath, meatTraining.Save);
            if (waiterRoutes.Dirty) Write(WaiterRoutePath, waiterRoutes.Save);
            if (chefRoutes.Dirty) Write(ChefRoutePath, chefRoutes.Save);
            if (washerBatches.Net.Dirty) Write(WasherBatchPath, washerBatches.Net.Save);
            if (dishPolicy.Dirty)
            {
                Write(DishPath, dishPolicy.Save);
                if (dishPolicy.Dirty) nextCheckpointRetry = Now + 2f;
            }
        }

        void SaveTraining(bool terminal)
        {
            if (HasSingleton<Kitchen.SPracticeMode>()) return;
            SaveDutyMemory();
            ObserveMealTiming(terminal);
            if (terminal) ResetOrderWindows();
            if (terminal) prepTrials.Clear();
            SaveHobs();
            SaveMachines();
            if (terminal) foreach (var b in hobBatches.Values) b.Canceled = true;
            SavePlating();
            if (terminal) platingJobs.Clear();
            SavePrepSequence();
            if (terminal)
            {
                ResetRouteDay();
                training.EndDay();
                cookTraining.EndDay();
                meatTraining.EndDay();
                cookTurns.Clear();
                dutyTurns.Clear();
                trainingDelays.Clear();
            }
            SaveDishLearning(terminal);
            if (!LearningSwitch.On) return;
            if (waiterRoutes.Updates == 0 && chefRoutes.Updates == 0 && training.Events == 0 && washPriority.Events == 0 && cookTraining.Events == 0 && mealTiming.Events == 0 && meatTraining.Events == 0) return;
            try
            {
                Directory.CreateDirectory(Dump.Dir);
                if (waiterRoutes.Updates > 0) waiterRoutes.Save(WaiterRoutePath);
                if (chefRoutes.Updates > 0) chefRoutes.Save(ChefRoutePath);
                if (meatTraining.Events > 0) meatTraining.Save(MeatTrainingPath);
                if (mealTiming.Events > 0) mealTiming.Save(MealTimingPath);
                if (training.Events > 0) training.Save(TrainingPath);
                if (cookTraining.Events > 0) cookTraining.Save(CookTrainingPath);
                if (washPriority.Events > 0) washPriority.Save(WashPriorityPath);
            }
            catch (Exception ex) { Debug.LogWarning("[parzisfriend] training save: " + ex.Message); }
        }

        bool HasTrainee(BotRole role) => agents.Exists(a => !a.RemoveMe && a.Role == role);
        bool TrainingVisible => enabled && historyDay && trainingView != TrainingView.Hidden
            && (HasTrainee(BotRole.Server) || HasTrainee(BotRole.Cook) || HasTrainee(BotRole.Dishwasher));

        void ObserveWork(string kind, int bot, int amount)
        {
            if (cur != null && cur.Role == BotRole.Cook)
            {
                ObserveCookWork(kind, bot, amount);
                return;
            }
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
                    if (kind == "collected" && turn.Freed) points += 4;
                    if ((turn.Action == DutyPolicy.Wash && (kind == "washed" || kind == "restocked"))
                        || (turn.Action == DutyPolicy.Serve && kind == "served")
                        || (turn.Action == DutyPolicy.Order && kind == "ordered"))
                        turn.Succeeded = true;
                    // Display a single net result for a contested trip, not several
                    // bonuses before its patience cost is known.
                    if (turn.Window != null) return;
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
                lastTrainingEvent = kind == "collected" && turn != null && turn.Freed ? "table_free" : kind;
                if (training.Events % 20 == 0) SaveTraining(false);
            }
            catch (Exception ex) { Debug.LogWarning("[parzisfriend] training sample: " + ex.Message); }
        }

        internal void DrawTraining(TrainingOverlay overlay)
        {
            if (!TrainingVisible || UnityEngine.Event.current.type != UnityEngine.EventType.Repaint) return;
            overlay.Draw(HasTrainee(BotRole.Server) ? training : null, lastTrainingEvent, lastTrainingTime, UiLanguage.Code == "tr",
                HasTrainee(BotRole.Cook) ? cookTraining : null, lastCookEvent, lastCookTime, mealSignal,
                meatTraining, meatEvent, meatEventAt, waiterRoute, chefRoute, HasTrainee(BotRole.Dishwasher) ? washPriority : null,
                dishPolicy.Updates, dishDisplayAction, cycleFloorUpdates, cycleFloorDisplayAction, cycleFloorDisplayReward);
        }
    }
}
