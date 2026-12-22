using System;
using System.IO;
namespace ChefBot
{
    static class RoutePolicyTests
    {
        static int checks;
        static void Check(bool value, string message) { checks++; if (!value) throw new Exception(message); }
        static void Main()
        {
            Check(RoutePolicy.Turns(new[] { 0,1,2,3 }, (a,b) => a-b) == 0, "straight");
            Check(RoutePolicy.Turns(new[] { 0,1,2,12,22 }, (a,b) => a-b) == 1, "corner");
            Check(RoutePolicy.Turns(new[] { 0,1,11,12,22 }, (a,b) => a-b) == 3, "zigzag");
            Check(RoutePolicy.Turns(new[] { 0,1,0 }, (a,b) => a-b) == 1, "reverse");
            var p = new RoutePolicy();
            Check(p.Cost("map", "waiter", "a", 3, 2) < p.Cost("map", "waiter", "b", 6), "cold shortest includes onward steps");
            Check(p.Cost("map", "waiter", "a", 0) == 0, "standing has zero cost");
            float cook = p.Cost("map", "chef", "a", 3);
            float other = p.Cost("other", "waiter", "a", 3);
            for (int i = 0; i < 20; i++) p.Observe("map", "waiter", "a", 3, 9, true);
            Check(p.Cost("map", "waiter", "a", 3) > p.Cost("map", "waiter", "b", 5), "observed delay changes future selection");
            Check(p.Cost("map", "chef", "a", 3) == cook, "roles independent");
            Check(p.Cost("other", "waiter", "a", 3) == other, "layouts independent");
            int updates = p.Updates;
            Check(!p.Observe("map", "waiter", "a", 0, 2, true), "zero length not trained");
            Check(!p.Observe("map", "waiter", "a", 3, float.NaN, true), "nan rejected");
            Check(!p.Observe("map", "waiter", "a", 3, 121, true), "stale duration rejected");
            Check(p.Updates == updates, "invalid samples do not count");
            float before = p.Cost("map", "chef", "b", 4);
            Check(p.Observe("map", "chef", "b", 4, 2, false), "failed walk learns");
            Check(p.Cost("map", "chef", "b", 4) > before, "failure penalizes route");
            Check(float.IsPositiveInfinity(p.Cost("map", "waiter", "a", -1)), "unreachable route rejected");
            var close = new RoutePolicy(); var distant = new RoutePolicy();
            for (int n = 0; n < 12; n++)
            {
                close.Compare("map", "waiter", "walkA", 3, 2, 1.05f, 1.2f);
                distant.Compare("map", "waiter", "walkA", 3, 2, 1.05f, 9);
            }
            Check(close.Cost("map", "waiter", "walkA", 3) > distant.Cost("map", "waiter", "walkA", 3), "runner-up forecast affects bounded regret");
            Check(close.Updates == 0, "comparison never counts another walking sample");
            Check(close.Cost("map", "waiter", "walkA", 3) > close.Cost("map", "waiter", "walkB", 4), "executed slow path loses selection");
            Check(close.Cost("map", "waiter", "walkB", 4) == 1.4f, "unchosen alternative is not observed");
            var single = new RoutePolicy();
            single.Observe("map", "waiter", "target", 4, 2, true, 1, .5f);
            // Pace = .35 + .25*(.5-.35); delay = .25*(2-4*.35 + .25*(2+.5-1)).
            Check(Math.Abs(single.Cost("map", "waiter", "target", 4) - 1.79375f) < .00001f, "target delay receives one measured correction with regret");
            Check(single.Updates == 1, "target comparison counts one actual walk");
            float untouched = single.Cost("map", "waiter", "path", 4);
            single.ObservePace("map", "waiter", 4, 2);
            Check(single.Updates == 2 && single.Cost("map", "waiter", "path", 4) > untouched, "pace-only sample updates pace once without delay");
            var blocked = new RoutePolicy();
            Check(!blocked.Compare("map", "waiter", "blocked", 4, .01f, 1.4f, 2, false), "instant unattempted blockage ignored");
            Check(blocked.Compare("map", "waiter", "blocked", 4, 1.5f, 1.4f, 2, false), "observed stalled attempt learns");
            Check(blocked.Cost("map", "waiter", "blocked", 4) > blocked.Cost("map", "waiter", "clear", 5), "blocked path loses selection");
            Check(blocked.Updates == 0 && blocked.Cost("map", "waiter", "clear", 4) == 1.4f, "failed comparison changes no pace or walk count");
            var edges = new RoutePolicy();
            edges.ObserveEdge("map", "waiter", "3,4>4,4", false);
            Check(edges.EdgeDelay("map", "waiter", "3,4>4,4") == 2f, "blocked directed edge penalizes all paths sharing it");
            Check(edges.EdgeDelay("map", "chef", "3,4>4,4") == 0 && edges.EdgeDelay("map", "waiter", "4,4>3,4") == 0, "edge direction and role isolated");
            edges.ObserveEdge("map", "waiter", "3,4>4,4", true);
            Check(edges.EdgeDelay("map", "waiter", "3,4>4,4") == 1.5f && edges.Updates == 0, "successful traversal recovers without pace/count");
            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".bin");
            try
            {
                p.Save(file); var q = new RoutePolicy();
                Check(q.Load(file), "reload succeeds");
                Check(q.Updates == p.Updates && q.Cost("map", "waiter", "a", 3) == p.Cost("map", "waiter", "a", 3), "learned selection persists");
                Check(q.Cost("map", "chef", "b", 4) == p.Cost("map", "chef", "b", 4), "second role persists");
                File.WriteAllBytes(file, new byte[] { 1, 2 });
                Check(!q.Load(file), "corrupt file rejected");
                Check(q.Updates == p.Updates, "failed load preserves current state");
            }
            finally { if (File.Exists(file)) File.Delete(file); }
            Console.WriteLine("RoutePolicy: " + checks + " checks passed");
        }
    }
}
