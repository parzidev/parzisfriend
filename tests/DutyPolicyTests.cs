using System;
namespace ChefBot
{
    static class DutyPolicyTests
    {
        static int checks;
        static void Check(bool ok, string why)
        {
            if (!ok) throw new Exception(why);
            checks++;
        }

        static void Main()
        {
            int serve = 1 << DutyPolicy.Serve, wash = 1 << DutyPolicy.Wash;
            Check(DutyPolicy.Options(-1,false,false,false,false) == wash, "idle waiter washes");
            Check(DutyPolicy.Options(-1,true,false,false,false) == 0, "dedicated washer takes over");
            Check(DutyPolicy.Options(1,true,false,true,false) == serve, "handoff overrides retry");
            Check(DutyPolicy.Options(1,false,true,false,false) == serve, "critical guest");
            Check(DutyPolicy.Options(0,false,false,false,false) == (1|wash), "prompt or wash");
            Check(DutyPolicy.Options(1,false,false,false,false) == (serve|wash), "serve or wash");
            Check(DutyPolicy.Options(1,false,false,false,true) == serve, "no starvation");
            int retry = DutyPolicy.Options(1,false,true,true,false);
            Check(retry == (serve|wash), "critical retry can serve or wash");
            Check(DutyPolicy.Options(1,false,false,true,false) == retry, "normal retry keeps both jobs");
            Check(DutyPolicy.Options(-1,false,true,true,false) == wash, "no retry for a vanished order");
            var retryNet = new TrainingNet();
            var situation = new[] { 0f, .2f, .5f, .5f, .6f, 1f };
            foreach (var better in new[] { DutyPolicy.Serve, DutyPolicy.Wash, DutyPolicy.Serve })
            {
                for (int i = 0; i < 60; i++)
                    foreach (var option in new[] { DutyPolicy.Serve, DutyPolicy.Wash })
                        retryNet.LearnChoice(1, situation, option, option == better ? .7f : -.7f);
                Check(retryNet.Choose(situation,retry,.99,0)==better, "retry preference follows outcomes");
            }
            int clear = 1 << DutyPolicy.Clear;
            Check(DutyPolicy.WithTable(1,false,true,false,false,false,false,false)==(serve|clear), "can retry with dirty table");
            Check(DutyPolicy.WithTable(1,true,true,false,true,false,true,false)==clear, "cannot deliver through a blocking plate");
            Check(DutyPolicy.WithTable(1,true,false,false,true,false,true,false)==clear, "blocked second plate before pickup");
            Check(DutyPolicy.WithTable(1,true,false,true,false,true,true,false)==serve, "urgent accessible meal first");
            Check(DutyPolicy.WithTable(1,false,false,true,false,true,true,false)==clear, "finish queued table");
            Check(DutyPolicy.WithTable(1,false,false,true,false,true,true,true)==serve, "do not starve service");
            Check(DutyPolicy.WithTable(1,false,false,false,false,true,true,false)==(serve|clear), "learn table versus service");
            Check(DutyPolicy.ClearOutcome(false,true,true,true,1)<0, "washing alone cannot earn a table reward");
            Check(DutyPolicy.ClearOutcome(true,true,false,true,3)>DutyPolicy.ClearOutcome(true,false,false,true,3), "last plate bonus");
            var queued = new[] { .5f,.3f,.75f,.25f,.1f };
            var trainee = new TrainingNet();
            for(int i=0;i<120;i++)
            {
                trainee.LearnChoice(1,queued,DutyPolicy.Serve,-.55f);
                trainee.LearnChoice(1,queued,DutyPolicy.Clear,DutyPolicy.ClearOutcome(true,true,false,true,3));
            }
            Check(trainee.Choose(queued,serve|clear,.999,0)==DutyPolicy.Clear,"learns clearing separately");
            // Replay the job competition in the F9 trace. A cleared table had
            // positive utility even when it used much of another group's timer.
            var ready = new[] { 0f, 1f/6, .75f, .25f, .22f, 1f };
            var waiting = new[] { 0f, 1f/6, .75f, .25f, .22f };
            float benefit = DutyPolicy.ClearOutcome(true,true,false,false,13);
            float shortTrip = DutyPolicy.PatienceCost(.98f, .04f);
            float longTrip = DutyPolicy.PatienceCost(.98f, .42f);
            Check(DutyPolicy.PatienceCost(0,.3f)==0 && DutyPolicy.PatienceCost(1,0)==0,"ignore missing and paused timers");
            Check(DutyPolicy.NetOutcome(benefit,longTrip)<0,"late cleanup costs more than table benefit");
            Check(DutyPolicy.NetOutcome(benefit,shortTrip)>0,"quick cleanup can still help");
            Check(DutyPolicy.NetOutcome(1,DutyPolicy.PatienceCost(.15f,.15f))==-1,"expiry outweighs local success");
            Check(DutyPolicy.PatienceCost(.3f,.12f)>DutyPolicy.PatienceCost(1,.12f),"less remaining patience increases risk");
            var contextNet = new TrainingNet();
            for(int i=0;i<160;i++)
            {
                contextNet.LearnChoice(1,waiting,DutyPolicy.Clear,benefit);
                contextNet.LearnChoice(1,waiting,DutyPolicy.Serve,-.55f);
                contextNet.LearnChoice(1,ready,DutyPolicy.Clear,DutyPolicy.NetOutcome(benefit,longTrip));
                contextNet.LearnChoice(1,ready,DutyPolicy.Serve,DutyPolicy.NetOutcome(
                    DutyPolicy.Outcome(DutyPolicy.Serve,true,ready,2,0),shortTrip));
            }
            Check(contextNet.Choose(ready,serve|clear,.99,0)==DutyPolicy.Serve,"learns service while plate ready");
            Check(contextNet.Choose(waiting,serve|clear,.99,0)==DutyPolicy.Clear,"can clear while kitchen is still cooking");
            for(int i=0;i<70;i++)
            {
                contextNet.LearnChoice(1,ready,DutyPolicy.Clear,DutyPolicy.NetOutcome(
                    DutyPolicy.ClearOutcome(true,true,false,true,2),shortTrip));
                contextNet.LearnChoice(1,ready,DutyPolicy.Serve,-.55f);
            }
            Check(contextNet.Choose(ready,serve|clear,.99,0)==DutyPolicy.Clear,"can reverse preference on new evidence");
            var rush = new[] { .6f,.8f,1,.25f,.65f };
            var low = new[] { .1f,.3f,0,1,.10f };
            Check(DutyPolicy.Outcome(3,false,low,1,0)<0, "failed cleanup");
            Check(DutyPolicy.Outcome(3,true,low,3,0)>DutyPolicy.Outcome(3,true,low,12,2), "delays penalized");
            var net = new TrainingNet();
            var rnd = new Random(3771);
            for (int i = 0; i < 700; i++)
            {
                float[] state = i % 2 == 0 ? rush : low;
                int action = net.Choose(state,serve|wash,rnd.NextDouble(),rnd.NextDouble());
                float time = action == DutyPolicy.Wash ? 5f : 2f;
                net.LearnChoice(1,state,action,DutyPolicy.Outcome(action,true,state,time,0));
            }
            Check(net.Choose(rush,serve|wash,.999,0)==DutyPolicy.Serve, "learned rush service");
            Check(net.Choose(low,serve|wash,.999,0)==DutyPolicy.Wash, "learned to restore plates");
            net.StartDay();
            Check(net.Updates==700 && net.Choose(low,serve|wash,.999,0)==DutyPolicy.Wash, "retains experience");
            Check(net.Choose(low,serve,.01,.99)==DutyPolicy.Serve, "cannot override dishwasher handoff");
            Console.WriteLine("PASS: "+checks+" duty checks");
        }
    }
}
