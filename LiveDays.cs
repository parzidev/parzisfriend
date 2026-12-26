using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Kitchen;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        static readonly string[] LiveNames = { "rookie-cook-v1.bin", "order-window-v2.bin", "washer-batches-v1.bin",
            "production-v1.bin", "cleaning-v1.bin", "service-dispatch-v1.bin", "kitchen-timing-v1.bin", "equipment-v1.bin" };
        static string LiveRoot => Path.Combine(Application.persistentDataPath, "ChefBot", "real-days");
        static string LiveFile(string name) => Path.Combine(LiveRoot,name);
        static bool liveAuto, liveChecked, stopAtWin, untilDay15;
        static int liveIndex;
        static string liveSession;
        static bool liveGuarded, liveHalted, liveStartedBot;
        static long liveLeaseChecked;
        static string[] livePlan;
        static object originalSlot, privateSlot;
        static Array slotArray, originalSlots;
        static string livePhase = "idle";
        static float liveAt;
        static int liveDay, failedSetupIndex = -1;
        static LiveDayPolicy ledger;
        readonly TrainingNet[] liveNets = new TrainingNet[8];
        readonly Dictionary<float[],int> liveMasks = new Dictionary<float[],int>();
        bool liveLoaded, liveMissing;
        string liveCampaignModelId;
        string liveSetupBlock;
        int LiveEpisode => liveIndex + 1;
        bool LiveLearningActive => liveLoaded && ledger != null && !ledger.Closed
            && (liveAuto || LivePpoActive) && !liveHalted && (livePhase=="prep" || livePhase=="service") && !HasSingleton<SPracticeMode>();
        static void LiveLog(string msg) => Debug.Log("[parzisfriend] LIVE " + msg);
        static void LivePhase(string value)
        {
            livePhase = value; liveAt=Now;
            LiveLog("episode=" + (liveIndex+1) + " phase=" + value);
        }
        bool LoadLiveNets()
        {
            if (liveLoaded || liveMissing) return liveLoaded;
            liveNets[0]=cookTraining; liveNets[1]=orderWindow; liveNets[2]=washerBatches.Net;
            for(int i=3;i<8;i++)
            {
                var net = new TrainingNet();
                if (!net.Load(Path.Combine(TrainingRoot,LiveNames[i])))
                {
                    liveMissing=true;
                    LiveLog("inactive missing/invalid " + LiveNames[i]);
                    return false;
                }
                liveNets[i]=net;
            }
            washerBatches.OnChoice=(state,action)=>LiveCredit(2,state,action);
            liveLoaded=true;
            LiveLog("loaded production, cleaning, service-dispatch, kitchen-timing, equipment");
            return true;
        }
        int LiveChoose(int role,float[] state,int mask)
        {
            if(liveMasks.Count>512) liveMasks.Clear();
            liveMasks[state]=mask;
            return liveNets[role].Choose(state,mask,dutyRandom.NextDouble(),dutyRandom.NextDouble());
        }
        void LiveCredit(int role,float[] state,int action)
        {
            if(!LiveLearningActive) return;
            int mask=0;
            if(role>=3 && (!liveMasks.TryGetValue(state,out mask) || (mask & (1<<action))==0)) return;
            liveMasks.Remove(state);
            ledger.SetTime(liveServiceClock);
            ledger.Record(role,state,action,role<3 || (mask & (mask-1))!=0);
            if(LivePpoActive)LivePpoConfirmed(role,state,action);
            if(ledger.Executed[role]==1) LiveLog("decision role="+role+" action="+action+" mask="+mask);
        }
        void LiveLocalCredit(int role,float[] state,int action,float reward)
        {
            if (!LiveLearningActive || !liveMasks.TryGetValue(state,out int mask)) return;
            liveMasks.Remove(state);
            ledger.SetTime(liveServiceClock);
            if(LivePpoActive)LivePpoConfirmed(role,state,action,reward);
            ledger.Local(role,state,action,mask,reward,(t,r)=>{if(liveAuto && !LivePpoActive)liveNets[t.Role].LearnChoice(0,t.State,t.Action,r);});
        }
        void LiveFinish(bool won)
        {
            if(liveAuto && !LiveCheckLease()) return;
            if(untilDay15 && !LivePpoActive){LiveStop("PPO inactive, no campaign score");return;}
            if(!won && !lossSeen)LearnFromLoss();
            ledger.SetTime(liveServiceClock);
            var counts=ledger.Updates;
            if(!ledger.Finish(won,!won,HasSingleton<SPracticeMode>(),(t,r)=>{
                if(liveAuto && !LivePpoActive)liveNets[t.Role].LearnChoice(0,t.State,t.Action,r);
            }))return;
            bool learnReserve = liveAuto || (LivePpoActive && livePpo.CanLearnDay(liveDay));
            if(LivePpoActive)LivePpoFinish(won);
            FinishJobDay(won);
            FinishWashDay(won);
            FinishReserveDay(won);
            if(learnReserve) FinishRareReserveDay(won);
            if(!liveAuto) { LivePpoStop(); LivePhase("idle"); return; }
            for(int i=0;i<8;i++)if(counts[i]>0)liveNets[i].Save(Path.Combine(TrainingRoot,LiveNames[i]));
            string row = DateTime.UtcNow.ToString("o")+"\t"+LiveEpisode+"\t"+liveDay+"\t"+(won?"win":"loss")+"\t"
                +string.Join(",",ledger.Executed)+"\t"+string.Join(",",counts);
            row += "\t"+ledger.Telemetry;
            if(untilDay15)row += "\tmodel=ppo15.bin:sha256:"+liveCampaignModelId;
            LiveLog("outcome "+row);
            File.AppendAllText(Path.Combine(Dump.Dir,"real-outcomes.tsv"),row+Environment.NewLine);
            if(liveAuto)
            {
                liveIndex++;
                File.WriteAllText(LiveFile("completed"),liveIndex.ToString());
                if(untilDay15)
                {
                    if(won && liveDay>=15){LiveStop("day 15 won");return;}
                    LivePhase(won ? "advance" : "result");
                    return;
                }
                if (won) { LiveStop("first win after "+liveIndex); return; }
                LivePhase("result");
            }
            else LivePhase("idle");
        }

        // Route the training slot to a private SaveStorage. Keep the original reference
        // untouched; no file in Full/1..5 is deleted, moved or replaced.
        void LiveLoad()
        {
            if(!liveAuto || liveHalted || !LiveCheckLease()) return;
            if(!HasSingleton<SSelectedLocation>() || HasSingleton<SPerformSceneTransition>()) return;
            var selected = GetSingleton<SSelectedLocation>();
            const int slot = 3;
            if(originalSlot==null)
            {
                var world = Persistence.FullWorld;
                var field = world.GetType().GetField("SaveData",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public);
                slotArray=(Array)field.GetValue(world);
                var original=slotArray.GetValue(slot-1);
                var type=original.GetType();
                var fs=type.GetField("FileSystem",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public).GetValue(original);
                string relative=Path.Combine("ChefBot","real-days","sandbox");
                Directory.CreateDirectory(Path.Combine(Application.persistentDataPath,relative));
                privateSlot=Activator.CreateInstance(type,new object[]{fs,relative});
                using(var q=EntityManager.CreateEntityQuery(typeof(CLocationChoice)))
                using(var es=q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                {
                    var choices=es.Select(e=>EntityManager.GetComponentData<CLocationChoice>(e)).Where(c=>c.Slot==slot && c.State==SaveState.Loaded).ToList();
                    if(choices.Count!=1)return;
                    selected.Selected=choices[0];
                }
                originalSlot=original;
                originalSlots=(Array)slotArray.Clone();
                if(untilDay15)for(int i=0;i<slotArray.Length;i++)slotArray.SetValue(privateSlot,i);
                else slotArray.SetValue(privateSlot,slot-1);
            }
            if(!ReferenceEquals(slotArray.GetValue(slot-1),privateSlot))throw new InvalidOperationException("training slot changed");
            byte[] bytes;
            try {bytes=File.ReadAllBytes(untilDay15 ? LiveCampaignLoadPath() : LiveFile(livePlan[liveIndex % livePlan.Length]));}
            catch(Exception ex){LiveStop("campaign load failed: "+ex.Message);return;}
            privateSlot.GetType().GetMethod("Set",new[]{typeof(byte[])}).Invoke(privateSlot,new object[]{bytes});
            selected.Valid=true; selected.Selected.Slot=slot;
            EntityManager.SetComponentData(GetSingletonEntity<SSelectedLocation>(),selected);
            var tr=EntityManager.CreateEntity(typeof(SPerformSceneTransition),typeof(CDoNotPersist));
            EntityManager.SetComponentData(tr,new SPerformSceneTransition{NextScene=SceneType.LoadFullAutosave});
            ledger=null; liveMasks.Clear();
            LivePhase("loading");
        }
        void LiveBegin()
        {
            liveDay=GetSingleton<SDay>().Day;
            liveSetupBlock=null;
            ResetLiveIngredientPrep();
            ledger = new LiveDayPolicy();
            liveServiceClock=0; liveScanAt=-1; liveReadyCount=0; liveObservedAt=Now; liveCourse.Clear(); liveEating.Clear();
            cleaningChoices.Reset();
            BeginRareReserveDay();
            ResetJobDay();
            ResetWashDay();
            ResetReserveDay();
            liveMasks.Clear();liveMealReadyAt.Clear();livePrepChoices.Clear();
            LivePhase("prep");
            if(!liveAuto) LocalPlayStart();
            if(untilDay15 && liveAuto)
            {
                if(!LiveCampaignCheckpoint())return;
                LivePpoStart();
                if(!LivePpoActive){LiveStop("PPO model unavailable");return;}
                try {liveCampaignModelId=LiveFingerprint(File.ReadAllBytes(LiveFile(LiveCampaignName("ppo15",".bin"))));}
                catch(Exception ex){LiveStop("PPO model identification failed: "+ex.Message);return;}
            }
            if(liveAuto)
            {
                if(liveHalted)return;
                if(!enabled)SetEnabled(true);
                liveStartedBot=true;
                foreach(var a in agents){ResetServiceTask(a);a.ReadyPressed=false;a.ReadyHold=0;a.JoinStart=Now;}
            }
        }
        void LiveStop(string reason)
        {
            LiveLog("stop "+reason);
            LivePpoStop();
            bool disable=liveAuto && enabled;
            bool campaign=liveAuto || originalSlot!=null;
            bool quit=liveGuarded && !liveHalted;
            if(liveGuarded)liveHalted=true;
            liveAuto=false; ledger=null;
            LivePhase(campaign ? "stopped" : "idle");
            try { if(disable)SetEnabled(false); }
            finally { if(quit)Application.Quit(); }
        }
        float liveServiceClock, liveObservedAt, liveScanAt;
        int liveReadyCount;
        readonly Dictionary<Entity,int> liveCourse = new Dictionary<Entity,int>();
        readonly HashSet<Entity> liveEating = new HashSet<Entity>();
        void ObserveLiveProgress(bool terminal)
        {
            if(!Time.IsPaused) liveServiceClock += Math.Max(0,Now-liveObservedAt);
            liveObservedAt=Now;
            ledger.SetTime(liveServiceClock);
            if(!terminal && liveServiceClock-liveScanAt<.5f) return;
            liveScanAt=liveServiceClock;
            int ready=MealTimingPolicy.Ready(OpenMeals(),HobSupply(),MealMatches);
            if(ready>liveReadyCount) ledger.WorkProgress();
            liveReadyCount=ready;
            var portions=new List<string>(); var completed=new List<string>(); var expired=new List<string>();
            bool waiting=false;
            using(var q=EntityManager.CreateEntityQuery(typeof(CWaitingForItem)))
            using(var es=q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach(var group in es)
                {
                    int course; liveCourse.TryGetValue(group,out course);
                    bool eating=EntityManager.HasComponent<CGroupEating>(group);
                    var seats=EntityManager.GetBuffer<CWaitingForItem>(group);
                    bool newCourse=false;
                    for(int i=0;i<seats.Length;i++) if(!seats[i].Satisfied) newCourse=true;
                    if(!eating && newCourse && liveEating.Remove(group)) course++;
                    liveCourse[group]=course;
                    string key=group.Index+":"+group.Version+":"+course;
                    bool all=seats.Length>0;
                    for(int i=0;i<seats.Length;i++)
                    {
                        var seat=seats[i];
                        if(seat.Satisfied) portions.Add(key+":"+i+":"+seat.MemberIndex+":"+seat.IsSide+":"+seat.ItemID+":"+seat.Extra);
                        else { all=false; waiting=true; }
                    }
                    if(all || eating) completed.Add(key);
                    if(eating) liveEating.Add(group);
                    if(!all && EntityManager.HasComponent<CPatience>(group))
                    {
                        var p=EntityManager.GetComponentData<CPatience>(group);
                        if(p.Active && p.RemainingTime<=0) expired.Add(key);
                    }
                }
            // Eating can outlive removal of the waiting buffer. It is explicit
            // completion evidence, whereas disappearance alone is not.
            using(var q=EntityManager.CreateEntityQuery(typeof(CGroupEating)))
            using(var es=q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach(var group in es)
                {
                    int course; liveCourse.TryGetValue(group,out course);
                    completed.Add(group.Index+":"+group.Version+":"+course);
                    liveEating.Add(group);
                }
            int before=ledger.Served+ledger.Completed;
            ledger.Observe(portions,completed,expired,waiting,(t,r)=>{if(liveAuto && !LivePpoActive)liveNets[t.Role].LearnChoice(0,t.State,t.Action,r);});
            ObserveRareReserveProgress(ledger.Served+ledger.Completed>before);
        }
        bool LivePatienceOffer()
        {
            // Days 1-3 are offered a restart instead of immediately receiving SGameOver.
            // The popup may have a copy of the offer, so a singleton check is insufficient.
            var q = GetEntityQuery(typeof(COfferRestartDay));
            if (q.IsEmptyIgnoreFilter) return false;
            using (var offers=q.ToComponentDataArray<COfferRestartDay>(Unity.Collections.Allocator.TempJob))
                foreach(var o in offers) if(o.Reason==LossReason.Patience) return true;
            return false;
        }
        void LiveDismissRecipe()
        {
            var q=GetEntityQuery(typeof(CPopupRecipe),typeof(CPopup));
            if(q.IsEmptyIgnoreFilter)return;
            using(var es=q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach(var e in es)
                {
                    var popup=EntityManager.GetComponentData<CPopup>(e);
                    popup.Dismiss=true;
                    EntityManager.SetComponentData(e,popup);
                }
        }
        bool LiveLeaseValid(out string error)
        {
            try
            {
                return LiveSessionGuard.Valid(File.ReadAllText(LiveFile("session.lease")), liveSession,
                    DateTimeOffset.UtcNow.ToUnixTimeSeconds(), out error);
            }
            catch(Exception ex) { error="session lease unavailable: "+ex.Message; return false; }
        }
        bool LiveCheckLease()
        {
            string error;
            if(File.Exists(LiveFile("stop"))) { LiveStop("requested"); return false; }
            if(LiveLeaseValid(out error))return true;
            LiveStop(error);
            return false;
        }
        void LiveTick()
        {
            if(!liveChecked)
            {
                liveChecked=true;
                if(File.Exists(LiveFile("start.once")))
                {
                    try
                    {
                        // Consume before validation so a rejected request cannot arm a later launch.
                        string manifest=LiveFile("start.once");
                        string consumed=LiveFile("run-"+DateTime.UtcNow.Ticks);
                        File.Move(manifest,consumed);
                        livePlan=File.ReadAllLines(consumed);
                        liveSession=LiveSessionGuard.ManifestToken(livePlan.FirstOrDefault());
                        if(liveSession==null)throw new InvalidDataException("guarded session required; legacy manifest rejected");
                        livePlan=livePlan.Skip(1).ToArray();
                        string leaseError;
                        if(!LiveLeaseValid(out leaseError))throw new InvalidDataException(leaseError);
                        stopAtWin=livePlan.FirstOrDefault()=="until-win";
                        untilDay15=livePlan.FirstOrDefault()=="until-day15";
                        if(stopAtWin || untilDay15)livePlan=livePlan.Skip(1).ToArray();
                        if((untilDay15 && livePlan.Length!=1) || livePlan.Length==0 || livePlan.Length>50 || livePlan.Any(n=>Path.GetFileName(n)!=n || !n.EndsWith(".world") || !File.Exists(LiveFile(n))))
                            throw new InvalidDataException("invalid training manifest");
                        liveIndex=File.Exists(LiveFile("completed"))? int.Parse(File.ReadAllText(LiveFile("completed"))):0;
                        if(liveIndex<0 || (!stopAtWin && !untilDay15 && liveIndex>=livePlan.Length))throw new InvalidDataException("training manifest already completed");
                        liveGuarded=true;
                        liveAuto=true;
                        Application.runInBackground=true;
                        LivePhase("hq");
                        if(File.Exists(LiveFile("stop"))){LiveStop("requested at startup");return;}
                    }
                    catch(Exception ex)
                    {
                        liveHalted=true; liveAuto=false; ledger=null;
                        LiveLog("rejected training manifest: "+ex.Message);
                        return;
                    }
                }
            }
            if(liveAuto)
            {
                long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if(now!=liveLeaseChecked)
                {
                    liveLeaseChecked=now;
                    if(!LiveCheckLease())return;
                }
                if(liveStartedBot && !enabled){LiveStop("bot disabled");return;}
            }
            if(livePhase=="stopped")
            {
                // Never reattach a player's save while the sandbox can still autosave.
                // The first stable HQ tick is the handoff back to normal play.
                if (HasSingleton<SPerformSceneTransition>() || !HasSingleton<SSelectedLayoutPedestal>()
                    || !HasSingleton<SDishPedestal>()) return;
                if (originalSlot != null)
                {
                    for(int i=0;i<slotArray.Length;i++)
                        if(ReferenceEquals(slotArray.GetValue(i),privateSlot))slotArray.SetValue(originalSlots.GetValue(i),i);
                    originalSlots=null;
                    originalSlot=null; privateSlot=null; slotArray=null;
                    LiveLog("HQ restored player storage");
                }
                livePhase="idle";
                return;
            }
            if(liveHalted)return;
            if(liveAuto && File.Exists(LiveFile("stop"))){LiveStop("requested");return;}
            bool layout=HasSingleton<SLayout>() && HasSingleton<SDay>();
            bool transition=HasSingleton<SPerformSceneTransition>();
            if (!liveAuto && !layout && HasSingleton<SSelectedLayoutPedestal>()) returnedToLobby = true;
            if (!liveAuto && enabled && layout && !transition && !HasSingleton<SPracticeMode>())
                SelectTrainingSave();
            if(liveAuto && livePhase=="hq")
            {
                if(HasSingleton<SSelectedLayoutPedestal>() && HasSingleton<SDishPedestal>() && !transition)LiveLoad();
                return;
            }
            if(liveAuto && untilDay15 && !LiveCampaignStorageValid())return;
            if(liveAuto && untilDay15 && livePhase=="advance")
            {
                LiveCampaignAdvance(layout,transition);return;
            }
            if(liveAuto && livePhase=="result")
            {
                if(Now-liveAt<1.5f || transition)return;
                if(!stopAtWin && !untilDay15 && liveIndex>=livePlan.Length){ LiveStop("completed "+liveIndex);return; }
                LiveLoad();return;
            }
            if(HasSingleton<SPracticeMode>()){if(liveAuto)LiveStop("practice excluded");else {LivePpoStop(); ledger=null; livePhase="idle";}return;}
            if(liveAuto && livePhase=="loading")
            {
                if(Now-liveAt>45){ LiveStop("load timeout");return;}
                if(transition || !layout || Now-liveAt<1.5f || !HasSingleton<SIsNightTime>())return;
                if(!HasSingleton<SSelectedLocation>() || GetSingleton<SSelectedLocation>().Selected.Slot!=3) {LiveStop("wrong slot");return;}
                if(!LoadLiveNets()){LiveStop("models unavailable");return;}
                // A native autosave can still contain the last earned results
                // popup. Finish its transition without scoring the day twice.
                if(untilDay15 && (HasSingleton<CPopupEndDayData>() || HasSingleton<CUnlockSelectPopup>()
                    || HasSingleton<CStarIncreasePopup>()) && !HasSingleton<SGameOver>()
                    && !HasSingleton<SPracticeMode>())
                {
                    liveDay=GetSingleton<SDay>().Day;
                    LiveLog("resuming earned results day="+liveDay);
                    LivePhase("advance");
                    return;
                }
                LiveBegin();
            }
            if(!liveAuto && (livePhase=="idle" || ledger==null || ledger.Closed))
            {
                if(!layout || transition || !enabled || !HasSingleton<SIsDayTime>() || HasSingleton<SGameOver>() || HasSingleton<CPopupEndDayData>() || LivePatienceOffer() || localDirectory == null || !LoadLiveNets())return;
                LiveBegin();
            }
            if(!liveAuto && LivePpoActive && !LocalPlayMatches()) { LiveStop("save changed, no score"); return; }
            if(ledger==null || ledger.Closed)return;
            // Recipe notices also capture movement during an unpaused prep.
            if(liveAuto && (Time.IsPaused || livePhase=="prep")) LiveDismissRecipe();
            if(ledger.Started)
            {
                bool patienceOffer=LivePatienceOffer();
                if(!transition && layout && enabled) ObserveLiveProgress(patienceOffer || HasSingleton<SGameOver>() || HasSingleton<CPopupEndDayData>() || HasSingleton<SIsNightTime>());
                if(patienceOffer){LiveFinish(false);return;}
                if(HasSingleton<SGameOver>())
                {
                    if(GetSingleton<SGameOver>().Reason==LossReason.Patience)LiveFinish(false);
                    else LiveStop("no score on exit");
                    return;
                }
                if(HasSingleton<CPopupEndDayData>() || (layout && HasSingleton<SIsNightTime>() && GetSingleton<SDay>().Day>liveDay))
                { LiveFinish(true); return; }
                if(transition || !layout || !enabled){LiveStop("interrupted, no score");return;}
                return;
            }
            if(HasSingleton<SIsDayTime>() && !transition)
            {
                ledger.Started=true; liveObservedAt=Now; liveDay=GetSingleton<SDay>().Day;
                ObserveLiveProgress(true);
                LivePhase("service"); LiveLog("active day="+liveDay+" campaign="+liveAuto);
                return;
            }
            if(!liveAuto)return;
            if (LiveEquipmentPlacementFailed && failedSetupIndex != liveIndex)
            {
                // Discard a failed purchase by reloading the private copy. Never start
                // a day with a held appliance or credit a purchase that was rolled back.
                failedSetupIndex=liveIndex;
                LiveEquipmentPlacementFailed=false;
                LiveLog("retry prep without purchase");
                LiveLoad();
                return;
            }
            if(Now-liveAt>(livePhase=="prep" ? 90f : 45f) || LiveEquipmentPlacementFailed)
            {
                LiveStop("preparation incomplete" + (liveSetupBlock==null ? "" : " - "+liveSetupBlock));
                return;
            }
            if(livePhase!="prep" || transition || Time.IsPaused || !HasSingleton<SIsNightTime>())return;
            // Read the final world again. A restored vote or a newly delivered
            // parcel can invalidate a bot's earlier consent.
            if(Now-liveAt>3f && agents.Count>0 && agents.All(a=>a.ReadyPressed)
                && !HasSingleton<StartNewDay.STriggerStartDay>())
            {
                if(!LiveIngredientsReady(out var reason))
                {
                    if(liveSetupBlock!=reason)LiveLog("waiting for kitchen setup: "+reason);
                    liveSetupBlock=reason;
                    return;
                }
                liveSetupBlock=null;
                EntityManager.CreateEntity(typeof(StartNewDay.STriggerStartDay));
                LivePhase("starting");
            }
        }
    }
}
