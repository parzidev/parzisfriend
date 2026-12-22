using System;
using System.IO;
namespace ChefBot
{
    static class DutyMemoryTests
    {
        static int checks;
        static void Check(bool ok, string why) { if (!ok) throw new Exception(why); checks++; }
        static void Main(string[] args)
        {
            var service = new DutyMemory();
            service.Observe(209, 10, 1, -.263f);
            service.Observe(209, 10, 3, -1f);
            var prior = new[] {0f, -.2f, 0f, .2f};
            Check(service.Choose(225, 10, prior, .99, 0, true) == 1, "transfer observed late wash loss");
            Check(service.Choose(224, 10, prior, .99, 0, true) == 3, "no follow-up transfer to unrelated job");
            Check(service.Updates == 2, "transfer is not an observation");
            const int mask = 14;
            var state = new[] { 0f, 1f/6, .75f, .25f, .22f, 1f };
            int context = DutyMemory.Context(state, true, true, false, false);
            var memory = new DutyMemory();
            var baseline = new TrainingNet();
            // Optional saved pre-change network. Never save or mutate that file.
            if (args.Length > 0) baseline.Load(args[0]);
            // Measured 1062 outcome rewards supplied by the loss investigation.
            // State is a fixed matched fixture, not a claim to replay the game.
            int[] actions = { 1, 2, 3 };
            float[] rewards = { -.83f, -.94f, -1f };
            for (int i = 0; i < actions.Length; i++)
            {
                baseline.LearnChoice(0, state, actions[i], rewards[i]);
                Check(memory.Observe(context, mask, actions[i], rewards[i]), "actual outcome accepted");
            }
            baseline.Preview(state, 1);
            float beforeError = 0, afterError = 0;
            for (int i = 0; i < actions.Length; i++)
            {
                float oldError = baseline.Outputs[actions[i]] - rewards[i];
                float newError = memory.Estimate(context, mask, actions[i], baseline.Outputs) - rewards[i];
                beforeError += oldError * oldError; afterError += newError * newError;
            }
            Console.WriteLine("Matched measured-reward fit after 3 samples: TrainingNet mse=" + beforeError/3 + " DutyMemory mse=" + afterError/3);
            Check(afterError < beforeError, "sparse outcomes fit faster than existing network");
            Check(memory.Choose(context,mask,baseline.Outputs,.99,0,true)==1,"least damaging measured action");
            Check(memory.Updates==3 && baseline.Updates>=3,"comparison adds only three observations each");
            var zero = new float[4];
            int ordinary = DutyMemory.Context(state, false, true, false, false);
            for(int i=0;i<30;i++) memory.Observe(ordinary,mask,2,1);
            Check(memory.Choose(context,mask,zero,.99,0,true)==1,"easy cleanup cannot erase continuation loss");
            int fresh = DutyMemory.Context(state,true,false,false,false);
            Check(memory.Estimate(fresh,mask,2,zero)==0,"retry isolated from first attempt");
            int count = memory.Updates;
            Check(!memory.Observe(context,2,1,1) && memory.Updates==count,"forced action is not competition evidence");
            Check(!memory.Observe(context,mask,0,1),"masked observation rejected");
            Check(memory.Choose(context,2,zero,0,.9,true)==1,"action mask authoritative");
            Check(!memory.Observe(context,mask,1,float.NaN),"nonfinite reward rejected");
            var higherRisk=(float[])state.Clone(); higherRisk[4]=.8f;
            int neighbor=DutyMemory.Context(higherRisk,true,true,false,false);
            Check(memory.Estimate(neighbor,mask,2,zero)<0,"weak transfer across risk bucket");
            // Synthetic unit scenario: transient failure followed by continued
            // successful competing work must eventually permit another attempt.
            var recovery=new DutyMemory(); recovery.Observe(context,mask,1,-1);
            recovery.Observe(context,mask,2,-.2f); recovery.Observe(context,mask,3,-1);
            for(int i=0;i<80;i++) recovery.Observe(context,mask,2,-.2f);
            Check(recovery.Choose(context,mask,zero,.99,0,true)==1,"stale failure permits recovery");
            Check(recovery.Observe(context,mask,1,.8f),"new execution can recover");
            Check(recovery.Choose(context,mask,zero,.99,0,true)==1,"recent recovery changes preference");
            string path=Path.Combine(Path.GetTempPath(),"duty-memory-"+Guid.NewGuid()+".bin");
            try
            {
                memory.Save(path); memory.Save(path);
                var loaded=new DutyMemory(); loaded.Load(path);
                Check(loaded.Updates==memory.Updates,"persistence retains real update count");
                Check(loaded.Choose(context,mask,zero,.99,0,true)==memory.Choose(context,mask,zero,.99,0,true),"persistence retains choice");
                File.WriteAllBytes(path,new byte[]{1,2,3}); loaded.Load(path);
                Check(loaded.Updates==memory.Updates,"corrupt file preserves loaded model");
            }
            finally { if(File.Exists(path)) File.Delete(path); if(File.Exists(path+".tmp")) File.Delete(path+".tmp"); }
            Console.WriteLine("DutyMemoryTests: "+checks+" checks passed");
        }
    }
}
