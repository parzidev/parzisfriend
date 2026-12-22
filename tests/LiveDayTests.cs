using System;
using ChefBot;
class LiveDayTests
{
    static void Check(bool ok) { if(!ok) throw new Exception("LiveDayPolicy assertion failed"); }
    static void Main()
    {
        foreach(bool won in new[]{true,false})
        {
            var d=new LiveDayPolicy(); int updates=0;
            Action<LiveDayPolicy.Trial,float> train=(t,r)=>{ Check(Math.Abs(r-(won?.2f:-.2f))<.001f); Check(t.State[0]==1f); updates++; };
            d.Record(7,new[]{1f},2,true);
            Check(!d.Finish(won,!won,false,train));
            d.Started=true; var state=new[]{1f};
            for(int i=0;i<7;i++)
            {
                d.Record(i,state,1,true); d.Record(i,new[]{.99f},1,true); d.Record(i,new[]{0f},0,false);
            }
            state[0]=0;
            Check(!d.Finish(true,false,true,train) && !d.Finish(false,false,false,train) && !d.Finish(true,true,false,train));
            Check(d.Finish(won,!won,false,train) && updates==8);
            Check(!d.Finish(won,!won,false,train) && updates==8);
        }
        Console.WriteLine("PASS live days: terminal, prep, practice, interruption, duplicate, alternative, snapshot");
    }
}
