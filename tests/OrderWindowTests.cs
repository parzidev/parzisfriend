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
            Console.WriteLine("PASS: "+checks+" order timing checks");
        }
    }
}
