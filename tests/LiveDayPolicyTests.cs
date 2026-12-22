using System;
using ChefBot;
class LiveDayPolicyTests
{
    static void Check(bool ok) { if(!ok) throw new Exception("credit assertion"); }
    static readonly string[] Empty=new string[0];
    static void Main()
    {
        var d=new LiveDayPolicy { Started=true };
        int positive=0,negative=0;
        Action<LiveDayPolicy.Trial,float> train=(t,r)=> { if(r>0) positive++; else negative++; };
        d.Record(3,new[]{1f},0,true);
        d.Observe(new[]{"portion"},Empty,Empty,true,train);
        Check(d.Served==1 && positive==1);
        d.Observe(new[]{"portion"},Empty,Empty,true,train);
        Check(positive==1);
        d.SetTime(30);
        d.Record(3,new[]{2f},1,true);
        Check(d.Finish(false,true,false,train));
        Check(negative==1 && d.LocalUpdates==1 && d.TerminalUpdates==1);
        Check(!d.Finish(false,true,false,train));
        var forced=new LiveDayPolicy { Started=true };
        forced.Record(0,new[]{1f},0,false);
        forced.Observe(Empty,new[]{"group"},Empty,false,train);
        Check(positive==1 && forced.Completed==1);
        var stale=new LiveDayPolicy { Started=true };
        stale.Record(3,new[]{1f},0,true); stale.SetTime(21);
        stale.Finish(false,true,false,train); Check(negative==1);
        var stall=new LiveDayPolicy { Started=true };
        stall.SetTime(19); stall.Record(3,new[]{1f},0,true); stall.SetTime(20);
        stall.Observe(Empty,Empty,Empty,true,train);
        stall.Observe(Empty,Empty,Empty,true,train);
        Check(stall.Stalls==1 && negative==2);
        var expiry=new LiveDayPolicy { Started=true };
        expiry.Record(3,new[]{1f},0,true);
        expiry.Observe(Empty,Empty,new[]{"g"},true,train);
        expiry.Observe(Empty,Empty,new[]{"g"},true,train);
        Check(expiry.Expired==1 && negative==3);
        Check(!expiry.Finish(true,false,true,train));
        var local = new LiveDayPolicy { Started=true };
        local.Local(4,new[]{1f},1,3,-.6f,train);
        local.Local(4,new[]{1f},0,1,1,train);
        local.Local(4,new[]{1f},1,1,1,train);
        local.Observe(new[]{"other-meal"},Empty,Empty,true,train);
        Check(local.Executed[4]==2 && local.Updates[4]==1 && negative==4 && positive==1);
        Check(local.Finish(true,false,false,train) && local.TerminalUpdates==0);
        var working=new LiveDayPolicy { Started=true };
        working.SetTime(19); working.Record(3,new[]{1f},0,true); working.WorkProgress(); working.SetTime(21);
        working.Observe(Empty,Empty,Empty,true,train); Check(working.Stalls==0);
        Console.WriteLine("PASS localized credit: unique progress, terminal isolation, forced/stale exclusion, stall, expiry, practice");
    }
}
