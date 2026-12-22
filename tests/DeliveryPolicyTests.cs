using System;
using System.IO;
namespace ChefBot
{
    static class DeliveryPolicyTests
    {
        static void Check(bool b, string reason) { if (!b) throw new Exception(reason); }
        static void Main()
        {
            Check(!DeliveryPolicy.ValidTrial(false, true, false, 1), "game-over trials excluded");
            Check(!DeliveryPolicy.ValidTrial(true, false, false, 1), "lost original meal excluded");
            Check(!DeliveryPolicy.ValidTrial(true, true, false, 0), "instant failure excluded");
            Check(DeliveryPolicy.ValidTrial(true, false, true, 1), "actual handoff remains observable");
            var p = new DeliveryPolicy();
            const string a = "geometry|table|north", b = "geometry|table|flank";
            p.Observe(a, 5, false);
            Check(p.Cost(a, 1) > p.Cost(b, 4), "failed short edge yields to longer safe alternative");
            p.Observe(b, 2, true);
            Check(p.Cost(b, 4) < p.Cost(a, 1), "actual delivery preferred");
            float before = p.Cost(a, 1); p.Observe(a, float.NaN, true);
            Check(before == p.Cost(a, 1), "invalid observation rejected");
            var file = Path.GetTempFileName();
            try
            {
                p.Save(file); var loaded = new DeliveryPolicy(); loaded.Load(file);
                Check(loaded.Cost(a, 1) == p.Cost(a, 1), "geometry feedback survives reload");
                Check(loaded.Cost("other-geometry|table|north", 1) < loaded.Cost(a, 1), "layouts isolated");
                File.WriteAllBytes(file, new byte[] { 1 }); loaded.Load(file);
                Check(loaded.Cost(a, 1) == p.Cost(a, 1), "truncated load preserves observations");
            }
            finally { File.Delete(file); }
            Console.WriteLine("Delivery policy: 10 checks passed");
        }
    }
}
