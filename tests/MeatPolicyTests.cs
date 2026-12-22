using System;
using System.IO;
namespace ChefBot
{
    static class MeatPolicyTests
    {
        static int checks;
        static void Check(bool ok,string message)
        {
            if(!ok) throw new Exception(message);
            checks++;
        }
        static void Main()
        {
            const int rare=1936140106, medium=744193417, chop=MeatDecision.Chopped;
            Check(MeatDecision.CanReserveRare(2,2,false,2), "one carried and one waiting for pickup");
            Check(MeatDecision.CanReserveRare(0,0,false,2), "before orders");
            Check(!MeatDecision.CanReserveRare(2,1,false,3), "finish current table first");
            Check(!MeatDecision.CanReserveRare(0,0,true,3), "never duplicate loose steak");
            Check(!MeatDecision.CanReserveRare(0,0,false,1), "keep recovery space");
            foreach (int cut in new[] { MeatDecision.Raw, rare, medium, -1631681807 })
            {
                Check(!MeatDecision.AllowPrep(cut, false), "no speculative single or paired steak");
                Check(MeatDecision.AllowPrep(cut, true), "honor manual stock");
            }
            Check(MeatDecision.AllowPrep(-1293050650, false), "coffee prep unchanged");
            Check(MeatDecision.AllowPrep(793377380, false), "unrelated prep unchanged");
            bool Safe(bool orders=false,bool queue=false,bool bin=true,int free=2,bool prep=true,int target=medium)
                => MeatDecision.CanChoose(MeatDecision.Raw,target,MeatDecision.CookProcess,prep,orders,queue,bin,free);
            Check(Safe() && Safe(target:rare),"stock");
            Check(!Safe(orders:true) && !Safe(queue:true) && !Safe(prep:false),"live service");
            Check(!Safe(bin:false) && !Safe(free:1) && !Safe(target:chop),"invalid station or recipe");
            var net=new TrainingNet();
            MeatDecision Decide(TrainingNet model,bool dual=true,int target=medium)
                => new MeatDecision(model,target,4.21f,.79f,1f,dual);
            var before=Decide(net);
            Console.WriteLine("Initial action="+before.Action+" cook="+net.Outputs[0]+" chop="+net.Outputs[1]);
            Check(!before.Observe(net,0,0,out _) && !before.Observe(net,0,MeatDecision.Raw,out _) && net.Updates==0,"no evidence");
            Check(Decide(net,false).Action==0 && Decide(net,false,chop).Action==1,"recipe constraints");
            // Fixed initial weights, no pretraining or forced sampled action.
            var trial=Decide(net);
            Check(trial.Action==1,"live weights can select chop");
            int start=net.Updates;
            float score=net.Outputs[1];
            Check(trial.Observe(net,0,chop,out var penalty) && penalty==-10,"waste");
            Check(net.Updates==start+1 && net.Outputs[1]<score && net.Points==-10,"real gradient");
            Check(!trial.Observe(net,0,chop,out _) && net.Updates==start+1,"no duplicate update");
            var next=Decide(net);
            Console.WriteLine("After mistake: action="+next.Action+" cook="+net.Outputs[0]+" chop="+net.Outputs[1]);
            Check(next.Action==0,"switch after observed mistake");
            Check(!next.Observe(net,0,rare,out _),"intermediate stage");
            Check(next.Observe(net,0,medium,out var good) && good==10,"correct steak");
            var file=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".bin");
            try
            {
                net.Save(file);var copy=new TrainingNet();
                Check(copy.Load(file) && net.Updates==copy.Updates && Decide(copy).Action==0,"retains experience");
                Check(Decide(copy,false,chop).Observe(copy,0,chop,out good) && good==10,"legitimate chop");
            }
            finally { if(File.Exists(file)) File.Delete(file); }
            Console.WriteLine("PASS: "+checks+" process checks");
        }
    }
}
