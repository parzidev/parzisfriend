using System;
using ChefBot;
class RareReserveTests
{
    static void Check(bool ok) { if(!ok) throw new Exception("rare reserve assertion"); }
    static void Main()
    {
        var net=new TrainingNet(); var p=new RareReservePolicy();
        Check(!p.Choose(net,0,2,0,1,2,0,0,0,out _));
        p.Begin(); Check(p.Choose(net,0,2,0,1,2,0,0,0,out var action) && action==0);
        Check(!p.Choose(net,0,2,1,1,2,1,0,0,out _));
        Check(!p.Choose(net,0,2,0,2,3,20,0,0,out _));
        Check(p.Choose(net,0,2,1,1,2,20,0,.99,out action) && action==1);
        Check(!p.Choose(net,2,2,1,1,2,40,0,0,out _));
        Check(p.CompletePreparation(true,"cut:1") && !p.CompletePreparation(true,"cut:1"));
        p.ObserveStock(false); Check(net.Updates==0);
        p.ObserveUse(net,"wrong",25); Check(net.Updates==0);
        p.ObserveUse(net,"cut:1",25); Check(net.Updates==1 && net.LastReward>0);
        p.ObserveUse(net,"cut:1",26); Check(net.Updates==1);
        p.ObserveDish(net,26); Check(net.Updates==2 && net.LastReward>0);
        p.ObserveDish(net,27); Check(net.Updates==2);
        Check(p.Finish(net,false) && net.Updates==2); Check(!p.Finish(net,false));
        p.Begin(); p.Choose(net,0,2,0,1,2,0,0,.99,out _); p.CompletePreparation(true,"unused");
        Check(!p.Finish(net,true) && net.Updates==2);
        p.Begin(); p.Choose(net,0,2,0,1,2,0,0,0,out _); p.ObserveDish(net,50);
        Check(net.Updates==3 && net.LastReward<0);
        p.Begin(); p.Choose(net,0,2,0,1,2,0,0,0,out _); p.Begin();
        Check(!p.Finish(net,false) && net.Updates==3);
        p.Begin(); for(int i=0;i<20;i++) p.Choose(net,i,2,i,1,2,i*20,0,0,out _);
        Check(p.Samples==RareReservePolicy.Capacity); Check(!p.Finish(net,false) && net.Updates==3);
        Console.WriteLine("PASS rare reserve: identified use, next dish latency, neutral unresolved, dedup, cooldown, bounded trials");
    }
}
