using System;
using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        // Deliberately narrow: additional menu entries disable this exception.
        bool MayDiscardChoppedMeat()
        {
            var menu = MenuItems();
            return menu.Count == 1 && menu[0] == -1034349623;
        }

        bool ExactChoppedMeat(Entity item) => ItemId(item) == 1005005768
            && EntityManager.GetComponentData<CItem>(item).Items.IsNonGroup;

        bool RecoveryBusy(Entity target) => agents.Any(a => a != cur && a.Reserved.Contains(target))
            || ClaimedByOther("waste:" + target.Index) || ClaimedByOther("wash:" + target.Index)
            || ClaimedByOther("clean:" + target.Index) || ClaimedByOther("bin:" + target.Index);

        // Unlike Grab, recheck identity and menu on every input frame, and stop
        // pressing immediately when the expected transfer has happened.
        IEnumerable<int> RecoveryGrab(Entity target, Func<bool> safe, Func<bool> done)
        {
            R = false;
            try
            {
                for (int frame = 0; frame < 18; frame++)
                {
                    body.Grab = false;
                    if (done()) { R = true; yield break; }
                    if (!safe() || !HasInteractionPosition(target) || AttemptTarget() != target) yield break;
                    body.MoveWorld = TowardsDir(target);
                    body.Grab = frame < 3;
                    yield return 0;
                }
                R = done();
            }
            finally { body.Grab = false; }
        }

        IEnumerable<int> RecoverChoppedMeat(Entity source, Entity produced)
        {
            R = false;
            if (cur == null || !MayDiscardChoppedMeat() || !ExactChoppedMeat(produced)
                || MyHeld() != Entity.Null || CurrentTool() != Entity.Null || HeldBy(source) != produced
                || RecoveryBusy(source)) yield break;
            Snapshot();
            var workstation = Appls.FirstOrDefault(a => a.E == source);
            var bin = WasteBin(false);
            if (workstation == null || !IsStash(workstation) || !Reachable(workstation)
                || bin == null || RecoveryBusy(bin.E) || HeldBy(bin.E) != Entity.Null) yield break;
            string sourceKey = "waste:" + source.Index, binKey = "bin:" + bin.E.Index;
            bool reservedSource = Reserved.Add(source), reservedBin = Reserved.Add(bin.E);
            Claim(sourceKey);
            Claim(binKey);
            try
            {
                foreach (var step in Go(source)) yield return step;
                if (!R) yield break;
                foreach (var step in RecoveryGrab(source,
                    () => MayDiscardChoppedMeat() && ExactChoppedMeat(produced) && HeldBy(source) == produced
                        && MyHeld() == Entity.Null && CurrentTool() == Entity.Null && !RecoveryBusy(source)
                        && EntityManager.Exists(bin.E) && BinHasRoom(bin),
                    () => MyHeld() == produced && HeldBy(source) == Entity.Null)) yield return step;
                if (MyHeld() != produced) { R = false; yield break; }
                foreach (var step in Go(bin.E)) yield return step;
                if (R)
                {
                    foreach (var step in RecoveryGrab(bin.E,
                        () => MayDiscardChoppedMeat() && ExactChoppedMeat(produced) && MyHeld() == produced
                            && CurrentTool() == Entity.Null && EntityManager.Exists(bin.E)
                            && !RecoveryBusy(bin.E) && HeldBy(bin.E) == Entity.Null && BinHasRoom(bin),
                        () => MyHeld() == Entity.Null && !EntityManager.Exists(produced))) yield return step;
                    if (R) { ChoppedMeatDiscarded(); yield break; }
                }
                // If disposal becomes unavailable, return only to the original,
                // still empty workstation. Otherwise keep the exact item in hand.
                if (MyHeld() == produced && ExactChoppedMeat(produced) && HeldBy(source) == Entity.Null
                    && !RecoveryBusy(source))
                {
                    foreach (var step in Go(source)) yield return step;
                    if (R) foreach (var step in RecoveryGrab(source,
                        () => MyHeld() == produced && ExactChoppedMeat(produced) && HeldBy(source) == Entity.Null
                            && CurrentTool() == Entity.Null && !RecoveryBusy(source),
                        () => MyHeld() == Entity.Null && HeldBy(source) == produced)) yield return step;
                }
                R = false;
            }
            finally
            {
                body.Grab = false;
                Release(sourceKey);
                Release(binKey);
                if (reservedSource) Reserved.Remove(source);
                if (reservedBin) Reserved.Remove(bin.E);
            }
        }
    }
}
