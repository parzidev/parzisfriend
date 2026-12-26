using System;
namespace ChefBot
{
    static class OrderWindowTests
    {
        static int checks;
        static void Check(bool ok, string label) { if (!ok) throw new Exception(label); checks++; }
        static void Main()
        {
            var net = new TrainingNet();
            Check(OrderWindowPolicy.DeferForPass(2,4,4,.92f,false),"day 8: two missing, four waiting, four free");
            Check(OrderWindowPolicy.DeferForPass(1,4,3,.92f,false),"last plate still needs space");
            Check(OrderWindowPolicy.DeferForPass(1,3,2,.95f,false),"day 8: three plated, one missing, two free");
            Check(!OrderWindowPolicy.DeferForPass(1,3,4,.95f,false),"enough capacity for both groups");
            Check(!OrderWindowPolicy.DeferForPass(1,3,2,.95f,true),"urgent override on final plate");
            Check(!OrderWindowPolicy.DeferForPass(2,4,4,.60f,false),"allow a waiting party before patience runs low");
            Check(!OrderWindowPolicy.DeferForPass(2,4,4,.92f,true),"urgent table bypasses backlog");
            Check(!OrderWindowPolicy.DeferForPass(2,1,2,.92f,false),"single diner can still be admitted");
            Check(!OrderWindowPolicy.DeferForPass(2,4,6,.92f,false),"free pass capacity covers remaining work");
            var state = OrderWindowPolicy.State(.805f, .356f, 2, 1, 3);
            Check(OrderWindowPolicy.Choose(net,state,0,0) == 0,"can explore before 25 percent");
            Check(!OrderWindowPolicy.HasOutcome(true,false,false),"admission and ten seconds are not an outcome");
            Check(OrderWindowPolicy.HasOutcome(true,true,false),"both completed tables close the trial");
            Check(OrderWindowPolicy.HasOutcome(true,false,true),"delayed patience expiry closes trial");
            Check(OrderWindowPolicy.Score(.8f,.8f,.8f,.8f,true,false,false)==0,"no premature admission reward");
            Check(!OrderWindowPolicy.BlocksNextDecision(true,false,false),"second admission releases prompt before either meal completes, allowing third decision");
            Check(!OrderWindowPolicy.BlocksNextDecision(false,true,false),"completed first table releases wait while second outcome remains pending");
            Check(OrderWindowPolicy.BlocksNextDecision(false,false,false),"unresolved wait prevents repeated resampling");
            Check(OrderWindowPolicy.BlocksNextDecision(false,true,true),"prompt retains ownership until coroutine confirms result");
            Check(!OrderWindowPolicy.ExternalAdmission(false,true,false),"bot Act transition cannot look like manual admission");
            Check(OrderWindowPolicy.ExternalAdmission(false,false,false),"manual order transition censors feedback");
            Check(OrderWindowPolicy.LearnForcedWait(OrderWindowPolicy.Wait,false,false),"waiting into forced rescue supplies pressure feedback");
            Check(!OrderWindowPolicy.LearnForcedWait(OrderWindowPolicy.Open,true,false),"confirmed unrelated admissions keep delayed outcomes");
            Check(!OrderWindowPolicy.LearnForcedWait(OrderWindowPolicy.Wait,false,true),"completed wait is not a forced-wait failure");
            Check(OrderWindowPolicy.Score(.8f,.4f,.7f,.24f,false,false,false)<0,"forced wait uses actual lost patience without success bonus");
            Check(!OrderWindowPolicy.SafeUnfinishedGroup(false,true,50),"partially served table blocks further admission");
            Check(!OrderWindowPolicy.SafeUnfinishedGroup(false,false,19),"near deadline unfinished group blocks admission");
            Check(!OrderWindowPolicy.SafeUnfinishedGroup(true,false,40),"urgent first group cannot be bypassed");
            Check(OrderWindowPolicy.SafeUnfinishedGroup(false,false,45),"safe workload retains learned admission");
            Check(OrderWindowPolicy.SafeUnfinishedGroup(false,false,.75f,.75f),"unit budget at 75 percent allows a choice");
            Check(!OrderWindowPolicy.SafeUnfinishedGroup(false,false,.27f,.27f),"F9 at 27 percent protects current service");
            Check(!OrderWindowPolicy.SafeUnfinishedGroup(false,true,.72f,.72f),"partially served after timer reset");
            var stocked = OrderWindowPolicy.State(.8f,.4f,2,1,3,3,4);
            var loaded = OrderWindowPolicy.State(.8f,.4f,2,1,3,0,4);
            Check(loaded[5]>stocked[5],"stock offsets existing workload");
            var wait = OrderWindowPolicy.Score(.805f,.356f,.71f,.245f,false,false,false);
            var early = OrderWindowPolicy.Score(.805f,.356f,.71f,.34f,true,false,false);
            Check(early > wait,"two timers reflect lost patience");
            Check(OrderWindowPolicy.Score(.81f,.36f,0,.34f,true,false,true)==-1,"losing first table costs even if second opened");
            Check(OrderWindowPolicy.Score(.81f,.36f,.77f,.3f,true,true,false)>early,"completed service matters");
            for(int i=0;i<100;i++) {
                net.LearnChoice(1,state,0,early); net.LearnChoice(1,state,1,wait);
            }
            Check(OrderWindowPolicy.Choose(net,state,.99,0)==0,"learns to open early when useful");
            for(int i=0;i<60;i++) {
                net.LearnChoice(1,state,0,-1);
                net.LearnChoice(1,state,1,OrderWindowPolicy.Score(.81f,.36f,.76f,.3f,false,true,false));
            }
            Check(OrderWindowPolicy.Choose(net,state,.99,0)==1,"learns to wait when overload causes losses");
            for(int i=0;i<100;i++) {
                net.LearnChoice(1,state,0,OrderWindowPolicy.Score(.81f,.36f,.78f,.33f,true,true,false));
                net.LearnChoice(1,state,1,-1);
            }
            Check(OrderWindowPolicy.Choose(net,state,.99,0)==0,"repeated bad waits reverse preference again");
            var path=System.IO.Path.GetTempFileName();
            try {
                net.Save(path);
                var restored=new TrainingNet(); restored.Load(path);
                Check(OrderWindowPolicy.Choose(restored,state,.99,0)==0,"persisted feedback controls next decision");
            } finally { System.IO.File.Delete(path); }
            // 25 December: the waiter stood 40 seconds while two groups waited outside, and that lost the day.
            Check(OrderWindowPolicy.Door(0,.1f)==0 && OrderWindowPolicy.Door(2,.9f)==1 && OrderWindowPolicy.Door(2,.6f)==2 && OrderWindowPolicy.Door(2,.2f)==3 && OrderWindowPolicy.Door(1,-1)==1,"the queue outside is seen");
            Check(OrderWindowPolicy.Tight(2,2,3) && !OrderWindowPolicy.Tight(1,2,3) && OrderWindowPolicy.Tight(0,2,1),"half orders must still fit on the pass");
            { var full=new MethodMemory(); var two=new[]{"open","wait"}; string c=OrderWindowPolicy.DoorContext(0,3,true);
              Check(full.Choose(c,two,OrderWindowPolicy.DoorPrior(0,true,3),0)==1,"no fourth order on a full pass");
              Check(full.Choose(OrderWindowPolicy.DoorContext(3,3,true),two,OrderWindowPolicy.DoorPrior(3,true,3),0)==0,"but a queue about to leave comes first");
              for(int i=0;i<4;i++){ full.Observe(c,"wait",60,true); full.Observe(c,"open",5,true); }
              Check(full.Choose(c,two,OrderWindowPolicy.DoorPrior(0,true,3),0)==0,"and the results decide"); }
            var seen=new MethodMemory(); var ways=new[]{"open","wait"}; string door=OrderWindowPolicy.DoorContext(3,2);
            Check(seen.Choose(door,ways,OrderWindowPolicy.DoorPrior(3),0)==0,"first guess is to take the order");
            for(int i=0;i<4;i++){seen.Observe(door,"open",90,true);seen.Observe(door,"wait",50,true);}
            Check(seen.Choose(door,ways,OrderWindowPolicy.DoorPrior(3),0)==1,"but the results decide");
            seen.Blame(door,"wait",60*4); Check(seen.Choose(door,ways,OrderWindowPolicy.DoorPrior(3),0)==0,"a lost queue changes it again");
            Console.WriteLine("PASS: "+checks+" order timing checks");
        }
    }
}
