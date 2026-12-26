using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        readonly TrainingNet meatTraining = new TrainingNet();
        string MeatTrainingPath => Path.Combine(TrainingRoot, "rookie-meat-process-v1.bin");
        string meatEvent = "";
        float meatEventAt;
        int lastMeatBot = -1;

        void MeatEvent(string kind)
        {
            meatEvent = kind;
            meatEventAt = UnityEngine.Time.unscaledTime;
            lastMeatBot = cur.Index;
        }

        bool SafeChopTrial(Appl counter)
        {
            if (counter == null || !IsStash(counter) || RecoveryBusy(counter.E)
                || ClaimedByOther(MealStockClaim(counter.E)) || CurrentTool() != Entity.Null
                || !MayDiscardChoppedMeat()) return false;
            var bin = WasteBin(false);
            return bin != null && !RecoveryBusy(bin.E) && HeldBy(bin.E) == Entity.Null;
        }

        MeatDecision ChooseMeatProcess(Node n, bool stock, ref Appl station, ref bool automatic)
        {
            if (!historyDay || cur == null || cur.Role != BotRole.Cook || n.Child.Item != MeatDecision.Raw
                || ItemId(MyHeld()) != MeatDecision.Raw) return null;
            bool steak = MeatDecision.Steak(n.Item) && n.Process == MeatDecision.CookProcess;
            if (!steak && !(n.Item == MeatDecision.Chopped && n.Process == MeatDecision.ChopProcess)) return null;
            var hob = steak ? station : FindWorkstation(MeatDecision.Raw, MeatDecision.CookProcess, out _, true, MyPos);
            bool counterAuto = automatic;
            var counter = !steak ? station : FindWorkstation(MeatDecision.Raw, MeatDecision.ChopProcess, out counterAuto, true, MyPos);
            int free = FreeStashCount();
            int total = Appls.Count(a => IsStash(a) && Reachable(a));
            bool dual = stock && steak && n.Child.Kind == NK.Fetch && !counterAuto && free >= 2
                && MeatDecision.CanChoose(n.Child.Item, n.Item, n.Process, stock, PendingOrders().Count != 0,
                    waitingAtDoor > 0, SafeChopTrial(counter), free);
            float Distance(Appl a) => a == null ? 100f : (a.Pos - MyPos).magnitude;
            var decision = new MeatDecision(meatTraining, n.Item, Distance(hob), Distance(counter),
                total > 0 ? (float)free / total : 0, dual);
            if (dual && decision.Action == MeatDecision.Chop) { station = counter; automatic = false; }
            MeatEvent(dual ? "process_choice" : "process_recipe");
            Log($"MEAT choice bot={cur.Index} target={n.Item} both={dual} action={decision.Action} station={station.E.Index}");
            return decision;
        }

        // Only a fresh fetch in spare prep time may choose a different operation.
        // Keep ownership through the final frame. If someone takes the input,
        // neither a replacement item nor the interrupted trial belongs to us.
        IEnumerable<int> ProcessStockMeat(Appl counter, Entity raw, MeatDecision decision)
        {
            var source = counter.E;
            if (!Reserved.Add(source)) yield break;
            try
            {
                foreach (var step in Go(source)) yield return step;
                Snapshot();
                if (!R || MyHeld() != raw || ItemId(raw) != MeatDecision.Raw
                    || HeldBy(source) != Entity.Null || waitingAtDoor > 0 || PendingOrders().Count > 0
                    || !SafeChopTrial(AppOf(source))) yield break;
                foreach (var step in RecoveryGrab(source,
                    () => MyHeld() == raw && ItemId(raw) == MeatDecision.Raw
                        && HeldBy(source) == Entity.Null && !RecoveryBusy(source),
                    () => MyHeld() == Entity.Null && HeldBy(source) == raw)) yield return step;
                if (!R) yield break;
                float start = Now;
                bool acted = false;
                while (HeldBy(source) == raw && ItemId(raw) == MeatDecision.Raw)
                {
                    if (Now-start > 10f || MyHeld() != Entity.Null || !HasInteractionPosition(source)
                        || AttemptTarget() != source || RecoveryBusy(source) || !MayDiscardChoppedMeat()) yield break;
                    body.MoveWorld = TowardsDir(source);
                    body.Act = true;
                    acted = true;
                    yield return 0;
                }
                body.Act = false;
                var result = HeldBy(source);
                if (!acted || (result != raw && EntityManager.Exists(raw)) || !ExactChoppedMeat(result)) yield break;
                FinishMeatDecision(decision, MeatDecision.Chopped);
                foreach (var step in RecoverChoppedMeat(source, result)) yield return step;
            }
            finally { body.Act = false; Reserved.Remove(source); }
        }

        void FinishMeatDecision(MeatDecision decision, int actual)
        {
            if (!historyDay || !decision.Observe(meatTraining, cur.Index, actual, out int points)) return;
            MeatEvent(points > 0 ? "process_ok" : "process_wrong");
            string message = $"MEAT result bot={cur.Index} target={decision.Target} actual={actual} action={decision.Action} points={points} updates={meatTraining.Updates}";
            CaptureServiceDecision(message);
            Log(message);
            // Keep a failed trial even if the restaurant closes before night.
            if (LearningSwitch.On) try { Directory.CreateDirectory(Dump.Dir); meatTraining.Save(MeatTrainingPath); }
            catch (Exception ex) { Log("meat training save: " + ex.Message); }
        }

        void ChoppedMeatDiscarded()
        {
            // Disposal doesn't earn a second update or reward for creating waste.
            if (cur.Index == lastMeatBot && meatEvent == "process_wrong") MeatEvent("process_binned");
            CaptureServiceDecision("MEAT discarded");
            Log("MEAT discarded bot=" + cur.Index);
        }
    }
}
