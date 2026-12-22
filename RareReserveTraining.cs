using System;
using System.IO;
using System.Collections.Generic;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        readonly TrainingNet rareReserveTraining = new TrainingNet();
        readonly RareReservePolicy rareReservePolicy = new RareReservePolicy();
        bool rareReserveLoaded;
        static string RareReservePath => Path.Combine(Dump.Dir, "rare-reserve-real-v1.bin");

        void BeginRareReserveDay()
        {
            if (!rareReserveLoaded)
            {
                rareReserveLoaded = true;
                try { rareReserveTraining.Load(RareReservePath); }
                catch (Exception ex) { Log("rare reserve load: " + ex.Message); }
            }
            rareReservePolicy.Begin(); rareReserveCuts.Clear();
        }

        bool ChooseRareReserve(int orders, int spaces, int hobSteps, int sourceSteps)
        {
            if (!LiveLearningActive) return true;
            if (!rareReservePolicy.Choose(rareReserveTraining, orders, spaces,
                waitingAtDoor, hobSteps, sourceSteps, liveServiceClock, dutyRandom.NextDouble(), dutyRandom.NextDouble(), out int action)) return false;
            Log("RARE reserve choice=" + (action == RareReservePolicy.Prepare ? "prepare" : "wait")
                + " orders=" + orders + " spaces=" + spaces + " updates=" + rareReserveTraining.Updates);
            return action == RareReservePolicy.Prepare;
        }

        readonly Dictionary<Entity,int> rareReserveCuts = new Dictionary<Entity,int>();
        static string ReserveCutKey(Entity cut) => cut.Index+":"+cut.Version;
        bool CompleteRareReservePreparation(bool made, Entity cut)
        {
            bool accepted=rareReservePolicy.CompletePreparation(made,made ? ReserveCutKey(cut) : null);
            if(accepted && made) rareReserveCuts[cut]=ItemId(cut);
            return accepted;
        }
        void ObserveRareReserveProgress(bool served)
        {
            // Follow the actual cut identity. Pickup, disappearance, new orders and
            // loose stock count changes never imply successful consumption.
            var resolved=new List<Entity>();
            foreach(var pair in rareReserveCuts)
            {
                if(!EntityManager.Exists(pair.Key)) { resolved.Add(pair.Key); continue; }
                int id=ItemId(pair.Key);
                bool cooking=false;
                if(EntityManager.HasComponent<CItemUndergoingProcess>(pair.Key))
                {
                    var process=EntityManager.GetComponentData<CItemUndergoingProcess>(pair.Key);
                    cooking=!process.IsBad && process.Process==MeatDecision.CookProcess && process.Progress>0;
                }
                bool transformed=MeatDecision.Steak(id) && id!=pair.Value;
                bool plated=id == -1034349623;
                if(!cooking && !transformed && !plated) continue;
                rareReservePolicy.ObserveUse(rareReserveTraining,ReserveCutKey(pair.Key),liveServiceClock);
                resolved.Add(pair.Key);
            }
            foreach(var cut in resolved) rareReserveCuts.Remove(cut);
            if(served) rareReservePolicy.ObserveDish(rareReserveTraining,liveServiceClock);
        }

        void FinishRareReserveDay(bool won)
        {
            if (!rareReservePolicy.Finish(rareReserveTraining, won)) return;
            Log("RARE reserve outcome=" + (won ? "win" : "loss") + " samples=" + rareReservePolicy.Samples
                + " updates=" + rareReserveTraining.Updates);
            try { Directory.CreateDirectory(Dump.Dir); rareReserveTraining.Save(RareReservePath); }
            catch (Exception ex) { Log("rare reserve save: " + ex.Message); }
        }
    }
}
