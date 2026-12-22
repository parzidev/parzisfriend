using System;
using System.IO;

namespace ChefBot
{
    static class MachinePolicyTests
    {
        static int count;
        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
            count++;
        }

        static void Main()
        {
            const int cheese = -755280170, chop = 2087693779, mixer = 1329097317, counter = -1248669347;
            var p = new MachinePolicy();
            var ids = new[] { counter, mixer };
            var scores = new[] { 1f, .9f };
            Check(p.Choose(cheese, chop, Array.Empty<int>(), Array.Empty<float>(), true) == -1, "no feasible machine");
            Check(p.Choose(cheese, chop, ids, scores, false) == 0, "cold start follows base scores");
            Check(p.Choose(cheese, chop, ids, new[] { float.NaN, .5f }, true) == 1, "ignore invalid candidate");
            for (int i = 0; i < 50; i++) p.Choose(cheese, chop, ids, scores, false);
            Check(p.Updates == 0, "recipe planning never trains");
            for (int i = 0; i < 8; i++) p.Observe(cheese, chop, counter, true, 1f);
            Check(p.Choose(cheese, chop, ids, scores, false) == 0, "planning does not explore");
            Check(p.Choose(cheese, chop, ids, scores, true) == 1, "try a nearby untested alternative");
            Check(p.Choose(cheese, chop, ids, new[] { 1f, -5f }, true) == 0, "do not explore distant alternatives");
            p.Observe(cheese, chop, mixer, true, 1f);
            for (int i = 0; i < 8; i++) p.Observe(cheese, chop, counter, true, 12f);
            Check(p.Choose(cheese, chop, ids, scores, false) == 1, "faster machine wins");
            Check(p.Choose(cheese, chop, ids, new[] { 1f, -5f }, false) == 0, "travel still matters");
            Check(p.Choose(cheese, chop, new[] { counter }, new[] { .1f }, true) == 0, "busy winner cannot be selected");
            Check(p.Attempts(cheese, 1, mixer) == 0 && p.Attempts(1, chop, mixer) == 0, "process and ingredient are distinct");
            p.Observe(cheese, chop, mixer, false, 2f);
            Check(p.Choose(cheese, chop, ids, scores, false) == 0, "failure affects preference");
            p.Observe(cheese, chop, mixer, false, float.NaN);
            p.Observe(cheese, chop, mixer, false, -1f);
            Check(p.Updates == 18 && p.Successes == 17 && p.Failures == 1, "invalid durations do not train");
            var path = Path.Combine(Path.GetTempPath(), "machine-test-" + Guid.NewGuid().ToString("N") + ".bin");
            try
            {
                p.Save(path);
                p.Save(path);
                var q = new MachinePolicy();
                q.Load(path);
                Check(q.Updates == 18 && q.Failures == 1 && q.Attempts(cheese, chop, counter) == 16, "session reload");
                Check(q.Score(cheese, chop, mixer) == p.Score(cheese, chop, mixer), "score preserved");
                File.WriteAllBytes(path, new byte[] { 1, 0, 0, 0, 1 });
                q.Load(path);
                Check(q.Updates == 18, "truncated data leaves memory intact");
            }
            finally { File.Delete(path); }
            Console.WriteLine("PASS: " + count + " machine checks");
        }
    }
}
