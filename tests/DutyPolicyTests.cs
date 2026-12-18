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
            Check(DutyPolicy.Options(1,false,true,true,false) == wash, "unavailable food does not prevent washing");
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
