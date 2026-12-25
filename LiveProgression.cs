using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        string LiveCampaignSeed => LiveFile(livePlan[0]);
        // Every starting world keeps its own progress and network; late.world keeps the original names.
        static string LiveCampaignName(string name,string extension)
        {
            string world=livePlan==null || livePlan.Length==0 ? "late" : Path.GetFileNameWithoutExtension(livePlan[0]);
            return name+(world=="late" ? "" : "-"+world)+extension;
        }
        static string LiveFingerprint(byte[] bytes)
        {
            using(var hash=SHA256.Create())return Convert.ToBase64String(hash.ComputeHash(bytes));
        }
        string LiveCampaignLoadPath()
        {
            string pointer=LiveFile(LiveCampaignName("campaign-checkpoint",""));
            if(!File.Exists(pointer))return LiveCampaignSeed;
            string[] lines=File.ReadAllLines(pointer);
            if(lines.Length!=4 || lines[0]!=LiveFingerprint(File.ReadAllBytes(LiveCampaignSeed)))
                throw new InvalidDataException("campaign checkpoint belongs to another starting world");
            int day;
            if(!int.TryParse(lines[1],out day) || day<0 || day>14 || Path.GetFileName(lines[2])!=lines[2]
                || !lines[2].StartsWith("campaign-day-") || !lines[2].EndsWith(".world"))
                throw new InvalidDataException("invalid campaign checkpoint");
            string path=LiveFile(lines[2]);
            if(LiveFingerprint(File.ReadAllBytes(path))!=lines[3])throw new InvalidDataException("campaign checkpoint damaged");
            return path;
        }
        bool LiveCampaignStorageValid()
        {
            if(originalSlot==null)return true; // HQ, before the initial load.
            if(slotArray==null || Enumerable.Range(0,slotArray.Length).Any(i=>!ReferenceEquals(slotArray.GetValue(i),privateSlot)))
            {LiveStop("private campaign storage changed");return false;}
            if(HasSingleton<SSelectedLocation>() && GetSingleton<SSelectedLocation>().Selected.Slot!=3)
            {LiveStop("wrong campaign slot");return false;}
            return true;
        }
        bool LiveCampaignCheckpoint()
        {
            try
            {
                if(!LiveCheckLease() || !LiveCampaignStorageValid())return false;
                if(!HasSingleton<SIsNightTime>() || HasSingleton<SGameOver>() || HasSingleton<SPracticeMode>()
                    || HasSingleton<SPerformSceneTransition>() || HasSingleton<CPopupEndDayData>())
                    throw new InvalidOperationException("checkpoint requires stable preparation");
                // SDay.Day in prep counts completed services; service increments it.
                if(liveDay<0 || liveDay>14)throw new InvalidOperationException("unexpected campaign prep counter "+liveDay);
                // Retain the earned day-start bytes across retries; prep purchases and
                // retry-dependent decisions must never replace the recovery point.
                if(File.Exists(LiveFile(LiveCampaignName("campaign-checkpoint",""))))
                {
                    LiveCampaignLoadPath(); // Validate source and committed bytes.
                    var saved=File.ReadAllLines(LiveFile(LiveCampaignName("campaign-checkpoint","")));
                    int savedDay=int.Parse(saved[1]);
                    if(savedDay==liveDay)return true;
                    if(savedDay+1!=liveDay)throw new InvalidOperationException("campaign day skipped or regressed");
                }
                // Use the game's own persistence pipeline. SaveStorage.Set updates its
                // in-memory SaveInfo synchronously even when the disk write is async.
                if(!Persistence.FullWorld.Save(EntityManager,3))throw new IOException("campaign save failed");
                var saves=(IList)privateSlot.GetType().GetMethod("Get",Type.EmptyTypes).Invoke(privateSlot,null);
                if(saves.Count==0)throw new IOException("campaign save empty");
                var info=saves[0];
                var bytes=(byte[])info.GetType().GetField("Data").GetValue(info);
                if(bytes==null || bytes.Length==0)throw new IOException("campaign bytes unavailable");
                string name="campaign-day-"+liveDay+"-"+DateTime.UtcNow.Ticks+".world";
                File.WriteAllBytes(LiveFile(name),bytes);
                string tmp=LiveFile(LiveCampaignName("campaign-checkpoint",".tmp"));
                File.WriteAllLines(tmp,new[]{LiveFingerprint(File.ReadAllBytes(LiveCampaignSeed)),liveDay.ToString(),name,LiveFingerprint(bytes)});
                string pointer=LiveFile(LiveCampaignName("campaign-checkpoint",""));
                if(File.Exists(pointer))File.Replace(tmp,pointer,null);else File.Move(tmp,pointer);
                LiveLog("earned checkpoint prep-counter="+liveDay+" next-service-day="+(liveDay+1)+" file="+name);
                return true;
            }
            catch(Exception ex){LiveStop("checkpoint failed: "+ex.Message);return false;}
        }
        void LiveCampaignAdvance(bool layout,bool transition)
        {
            if(Now-liveAt>90){LiveStop("campaign advance timeout");return;}
            // Hold consent until LiveBegin resets each bot after popup/card processing
            // and checkpoint setup. The normal night loop otherwise readies early.
            foreach(var a in agents){a.ReadyPressed=true;a.ReadyHold=0;}
            if(transition)return;
            if(HasSingleton<SGameOver>()){LiveStop("unexpected game over after win");return;}
            LiveDismissRecipe();
            // GetEntityQuery returns system-owned cached queries. Only dispose queries we create.
            using(var q=EntityManager.CreateEntityQuery(typeof(CStarIncreasePopup),typeof(CPopup)))
            using(var es=q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach(var e in es)
                {
                    var popup=EntityManager.GetComponentData<CPopup>(e);popup.Dismiss=true;
                    EntityManager.SetComponentData(e,popup);
                }
            // These are the same result components consumed by the normal popup
            // systems; the game awards money, applies the offered card and advances.
            using(var q=EntityManager.CreateEntityQuery(typeof(CPopupEndDayData),typeof(CPopup)))
            using(var es=q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach(var e in es)
                {
                    var popup=EntityManager.GetComponentData<CPopup>(e);popup.Dismiss=true;
                    EntityManager.SetComponentData(e,popup);
                }
            // Card results are owned by the game's voting system. Never inject
            // a second result while Unity is queuing the popup transition.
            if (HasSingleton<CUnlockSelectPopup>()) return;
            if(!layout || !HasSingleton<SIsNightTime>() || HasSingleton<CPopupEndDayData>()
                || HasSingleton<CStarIncreasePopup>() || Time.IsPaused || Now-liveAt<2)return;
            // liveDay now contains the service just scored. At the following
            // prep, SDay.Day is that same completed-service counter.
            int prepCounter=GetSingleton<SDay>().Day;
            if(prepCounter<liveDay)return;
            if(prepCounter!=liveDay){LiveStop("campaign prep counter skipped service day="+liveDay+" counter="+prepCounter);return;}
            LiveLog("campaign advanced completed-service-day="+liveDay+" next-service-day="+(prepCounter+1));
            LiveBegin();
        }
    }
}
