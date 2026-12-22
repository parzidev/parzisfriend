using System;
namespace ChefBot
{
    static class CookPolicyTests
    {
        static void Check(bool ok, string why) { if (!ok) throw new Exception(why); }
        static void Main()
        {
            Check(CookPolicy.Outcome(true, 10) > 0, "completed handoff rewarded");
            Check(CookPolicy.Outcome(false, 0) < 0, "failed handoff penalized");
            Check(CookPolicy.Outcome(true, 5) > CookPolicy.Outcome(true, 30), "delay affects outcome");
            var net = new TrainingNet();
            var state = new[] { .5f, .4f, .3f, .6f, .2f };
            for (int i = 0; i < 120; i++)
            {
                net.LearnChoice(0, state, 0, CookPolicy.Outcome(false, 10));
                net.LearnChoice(0, state, 1, CookPolicy.Outcome(true, 10));
            }
            Check(net.Choose(state, 3, .999, 0) == 1, "outcomes change actual pass choice");
            Check(net.Choose(state, 1, .999, 0) == 0, "cannot choose unavailable pass");
            net.StartDay();
            Check(net.Choose(state, 3, .999, 0) == 1, "experience retained next day");
            Check(net.Updates == 240, "only decision learning updates weights");
            Console.WriteLine("PASS: 7 cook policy checks");
        }
    }
}
