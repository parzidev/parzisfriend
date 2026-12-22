using System;
namespace ChefBot
{
    static class LiveKitchenPolicyTests
    {
        static void Check(bool value, string label) { if (!value) throw new Exception(label); }
        static void Main()
        {
            int mask;
            var choices = LiveKitchenPolicy.Production(new[] { 2, 1, 1, 0 }, out mask);
            Check(mask == 7, "duplicate least action masked");
            Check(choices[0] == 2 && choices[1] == 1 && choices[2] == 0 && choices[3] == 0,
                "oldest, largest deficit, newest, lowest variant semantics");
            LiveKitchenPolicy.Production(new[] { 3, 3 }, out mask);
            Check(mask == 1, "single distinct recipe");
            LiveKitchenPolicy.Production(new int[0], out mask);
            Check(mask == 0, "empty demand never sent to network");
            var state = LiveKitchenPolicy.State(6, 1, 2, 2, 1, .75f, 4);
            Check(state.Length == 6 && state[0] == .5f && state[1] == .5f && state[2] == .5f
                && Math.Abs(state[3] - 1f / 3) < .0001 && state[4] == .75f && state[5] == .5f,
                "campaign feature scales and order");
            state = LiveKitchenPolicy.State(24, 0, 0, 8, 8, 2, 16);
            Check(state[0] == 1 && state[1] == 0 && state[2] == 1 && state[3] == 1
                && state[4] == 1 && state[5] == 1, "capacity zero and saturation");
            Console.WriteLine("LiveKitchenPolicy: 6 checks passed");
        }
    }
}
