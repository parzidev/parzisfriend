using System;
using System.Collections.Generic;

namespace ChefBot
{
    internal sealed class CampaignState
    {
        internal int Budget, KitchenLevel, ServiceLevel, WashLevel, CompletedDays;
        internal float PreviousWait, PreviousShortage;
    }
    internal sealed class DayResult
    {
        internal int Requested, Served, Lost, Burned, Washed, Produced, Cleaned, Cleared, WaitSeconds, Money, Upgrades;
        internal int Elapsed, Tables, CleanPlates, DirtyPlates, Spills, Budget, KitchenLevel, ServiceLevel, WashLevel, Discarded;
        internal int ChefHandoffSeconds, KitchenLaborSeconds, MapDistance;
        internal bool Won;
        internal string Reason = "";
        internal readonly List<SimSample> Samples = new List<SimSample>();
    }
    // One-second physical simulation. Staff cannot overlap their own tasks; appliances can.
    internal static class CampaignDay
    {
        sealed class Party
        {
            internal int Arrival, Size, Variant, Served, Picked, Table = -1, OrderedAt = -1, EatUntil = -1;
            internal bool Ordered, Done;
            internal int Eating;
            internal bool[] Spill;
            internal readonly List<Tuple<float[],int,int>> Decisions = new List<Tuple<float[],int,int>>();
            internal readonly List<Tuple<float[],int,int>> Dispatches = new List<Tuple<float[],int,int>>();
        }
        sealed class Pass
        {
            internal Party Party;
            internal int Ready;
            internal float[] State;
            internal int Action, Started;
        }
        static float Unit(float n, float scale) => Math.Min(1f, n / scale);
        static double Roll(Random r, bool explore) => explore ? r.NextDouble() : .999999;
        internal static DayResult Run(Menu menu, int seed, int day, CampaignState state, TrainingNet[] nets, bool explore)
        {
            if (day < 1 || day > 15 || nets.Length != 8) throw new ArgumentException("Invalid campaign day/models");
            var r = new Random(seed); var choices = new Random(unchecked(seed * 397 + day));
            var output = new DayResult();
            // Same-price legal offers; credit comes from the resulting complete day.
            var purchases = new List<Tuple<float[],int>>();
            int cost = 75 + 35 * (state.KitchenLevel + state.ServiceLevel + state.WashLevel);
            while (state.Budget >= cost)
            {
                int mask=(state.KitchenLevel<3?1:0)|(state.ServiceLevel<3?2:0)|(menu.UsesPlates&&state.WashLevel<3?4:0);
                if(mask==0)break;
                var observation=new[]{state.KitchenLevel/3f,state.ServiceLevel/3f,state.WashLevel/3f,
                    Unit(menu.PrepTicks+menu.CookTicks,25),Unit(state.PreviousWait,180),state.PreviousShortage};
                int action=nets[7].Choose(observation,mask,Roll(choices,explore),choices.NextDouble());
                purchases.Add(Tuple.Create(observation,action));
                state.Budget-=cost;output.Upgrades++;
                if(action==0)state.KitchenLevel++;else if(action==1)state.ServiceLevel++;else state.WashLevel++;
                cost=75+35*(state.KitchenLevel+state.ServiceLevel+state.WashLevel);
            }
            int tables = 3 + state.ServiceLevel / 2, clean = 10 + state.WashLevel * 2, dirty = 0, spills = 0;
            int plateTotal = clean;
            output.Tables = tables;
            var occupied = new Party[tables];
            var dirtyTables = new int[tables];
            var parties = new List<Party>();
            int arrival = 0;
            int mapDistance=r.Next(1,4);output.MapDistance=mapDistance;
            for (int i = 0; i < 7 + day; i++)
            {
                var p = new Party { Arrival = arrival, Size = r.Next(1, day>=5?5:4), Variant = r.Next(menu.Variants) };
                p.Eating=12+r.Next(8);p.Spill=new bool[p.Size];for(int n=0;n<p.Size;n++)p.Spill[n]=r.NextDouble()<.32;
                parties.Add(p); output.Requested += p.Size;
                arrival += day>=5 && i%4==3 ? r.Next(3,8) : r.Next(22,33)-day/3;
            }
            var kitchen = new Kitchen(menu, nets, choices, output.Samples, explore, state.KitchenLevel);
            var passes = new Pass[3];
            int chefUntil = 0, waiterUntil = 0, cleanerUntil = 0, washUntil = -1, washing = 0;
            int waiterAction = -1, cleanerAction = -1, waiterStart = 0, cleanerStart = 0;
            Party waiterParty = null; int waiterPass = -1, clearTable = -1;
            float[] waiterState = null, cleanerState = null, washState = null, washCleanerState=null;
            int washAction = 0, washWait = -1, washStart = 0; bool washShortage = false;
            int shortageTicks=0, serviceTicks=0;
            int lastArrival = parties[parties.Count - 1].Arrival, limit = lastArrival + 450;
            for (int t = 0; t <= limit; t++)
            {
                output.Elapsed = t;
                if (washUntil == t)
                {
                    clean += washing; output.Washed += washing;
                    if (washState != null) output.Samples.Add(new SimSample(2, washState, washAction,
                        WasherBatchPolicy.Reward(washing, 4 + state.WashLevel, washShortage, t - washStart)));
                    if(washCleanerState!=null) output.Samples.Add(new SimSample(4,washCleanerState,2,WasherBatchPolicy.Reward(washing,4+state.WashLevel,washShortage,t-washStart)));
                    washing = 0; washUntil = -1; washState = null; washWait = -1;washCleanerState=null;
                }
                if (washing > 0) washShortage |= clean == 0;
                if (waiterAction >= 0 && t >= waiterUntil)
                {
                    if (waiterAction == 0)
                    {
                        waiterParty.Ordered = true; waiterParty.OrderedAt = t;
                        for (int n = 0; n < waiterParty.Size; n++) kitchen.Request(waiterParty.Variant);
                    }
                    else
                    {
                        var pass = passes[waiterPass]; passes[waiterPass] = null;
                        waiterParty.Served++; output.Served++; output.WaitSeconds += t - waiterParty.Arrival;
                        output.Samples.Add(new SimSample(0, pass.State, pass.Action, CookPolicy.Outcome(true, t - pass.Started)));
                        if (waiterParty.Served == waiterParty.Size) waiterParty.EatUntil = t + waiterParty.Eating;
                        if (waiterParty.Spill[waiterParty.Served-1]) spills++;
                    }
                    waiterParty.Dispatches.Add(Tuple.Create(waiterState,waiterAction,waiterStart));
                    waiterAction = -1;waiterParty=null;
                }
                if (cleanerAction >= 0 && t >= cleanerUntil)
                {
                    if (cleanerAction == 0)
                    {
                        if(menu.UsesPlates) dirty += dirtyTables[clearTable]; dirtyTables[clearTable] = 0;
                        occupied[clearTable] = null; output.Cleared++;
                    }
                    else if(cleanerAction==1) { spills = Math.Max(0, spills - 1); output.Cleaned++; }
                    if(cleanerAction<2) output.Samples.Add(new SimSample(4, cleanerState, cleanerAction,
                        Math.Max(-1f, .9f - (t - cleanerStart) / 40f - spills * .03f)));
                    cleanerAction = -1;
                }
                bool allDone = true; int waiting = 0, demand = 0; Party order = null, first = null;
                foreach (var p in parties)
                {
                    if (p.Done) continue;
                    allDone = false;
                    if (t < p.Arrival) continue;
                    if (p.EatUntil >= 0 && t >= p.EatUntil)
                    {
                        p.Done = true; dirtyTables[p.Table] = menu.UsesPlates ? p.Size : 1;
                        foreach(var decision in p.Decisions) output.Samples.Add(new SimSample(1,decision.Item1,decision.Item2,
                            Math.Max(-1f,1f - (t-decision.Item3)/150f)));
                        foreach(var decision in p.Dispatches) output.Samples.Add(new SimSample(5,decision.Item1,decision.Item2,
                            Math.Max(-1f,1f-(t-p.Arrival)/180f-(t-decision.Item3)/600f)));
                        p.Decisions.Clear();p.Dispatches.Clear();
                        continue;
                    }
                    if ((p.Table < 0 && t - p.Arrival >= 100) || (p.EatUntil < 0 && t - p.Arrival >= 180))
                    { output.Reason = p.Table < 0 ? "queue_patience" : "table_patience"; goto Finished; }
                    if (p.Table < 0)
                    {
                        waiting++;
                        for (int a = 0; a < tables; a++) if (occupied[a] == null)
                        { occupied[a] = p; p.Table = a; break; }
                    }
                    if (p.Table >= 0 && p.EatUntil < 0)
                    {
                        if (!p.Ordered && p != waiterParty && order == null) order = p;
                        if (p.Ordered) { demand += p.Size - p.Served; if (first == null) first = p; }
                    }
                }
                // Finite pass counters and one cook handoff. Role 0 retains its four destination criteria.
                if (t >= chefUntil && (!menu.UsesPlates || clean > 0))
                {
                    Party target = null;
                    foreach (var p in parties)
                        if(p.Ordered&&!p.Done&&p.Picked<p.Size&&kitchen.CanPickup(p.Variant)
                            &&(target==null || p.Arrival-(p.Served>0?15:0)<target.Arrival-(target.Served>0?15:0)))target=p;
                    int free = 0; for (int a = 0; a < passes.Length; a++) if (passes[a] == null) free++;
                    if (target != null && free > 0 && kitchen.TryPickup(target.Variant))
                    {
                        int[] destinations = { -1,-1,-1,-1 }; int[] best = { 999,999,999,999 };
                        for (int a = 0; a < 3; a++) if (passes[a] == null)
                        {
                            int[] distances = { a+1, Math.Abs(a-1)+1, Math.Abs(a-target.Table)+1, (a>0 && passes[a-1]!=null?1:0)+(a<2 && passes[a+1]!=null?1:0) };
                            for(int b=0;b<4;b++) if(distances[b]<best[b]) { best[b]=distances[b];destinations[b]=a; }
                        }
                        int near=destinations[0];
                        float[] s = { Unit(demand,8),Unit(free,8),Unit(near+1,15),Unit(Math.Abs(near-1)+1,15),Unit(Math.Abs(near-target.Table)+1,15) };
                        int mask=0;for(int a=0;a<4;a++){bool duplicate=false;for(int b=0;b<a;b++)duplicate|=destinations[a]==destinations[b];if(!duplicate)mask|=1<<a;}
                        int action = nets[0].Choose(s,mask,Roll(choices,explore),choices.NextDouble());
                        int slot = destinations[action]; chefUntil = t + 2 + slot;
                        passes[slot] = new Pass { Party=target,Ready=chefUntil,State=s,Action=action,Started=t };
                        target.Picked++; if(menu.UsesPlates)clean--;
                    }
                }
                if (waiterAction < 0)
                {
                    int[] offers={-1,-1,-1,-1};int readyCount=0;
                    for(int a=0;a<passes.Length;a++)if(passes[a]!=null&&passes[a].Ready<=t)
                    {
                        readyCount++;var p=passes[a].Party;
                        if(offers[1]<0||passes[a].Ready<passes[offers[1]].Ready)offers[1]=a;
                        if(offers[2]<0||p.Arrival<passes[offers[2]].Party.Arrival)offers[2]=a;
                        int remaining=p.Size-p.Served;
                        if(offers[3]<0||remaining<passes[offers[3]].Party.Size-passes[offers[3]].Party.Served
                            ||(remaining==passes[offers[3]].Party.Size-passes[offers[3]].Party.Served&&p.Served>passes[offers[3]].Party.Served))offers[3]=a;
                    }
                    int ready=offers[1];
                    bool admit = order != null;
                    if (admit && first != null)
                    {
                        var s=OrderWindowPolicy.State(Math.Max(0,1-(t-first.Arrival)/180f),Math.Max(0,1-(t-order.Arrival)/180f),first.Size-first.Served,order.Size,4,ready<0?0:1,demand);
                        int action=OrderWindowPolicy.Choose(nets[1],s,Roll(choices,explore),choices.NextDouble());
                        admit=action==0;
                        // Store each decision until the actual order or deadline, with measured delay credit.
                        order.Decisions.Add(Tuple.Create(s,action,t));
                    }
                    int mask=admit?1:0;
                    for(int a=1;a<4;a++)if(offers[a]>=0)
                    { bool duplicate=false;for(int b=1;b<a;b++)duplicate|=offers[a]==offers[b];if(!duplicate)mask|=1<<a; }
                    if(mask!=0)
                    {
                        waiterState=new[]{Unit(waiting,4),Unit(demand,8),Unit(spills,6),
                            Unit(offers[2]<0?0:t-passes[offers[2]].Party.Arrival,180),
                            Unit(offers[3]<0?0:passes[offers[3]].Party.Size-passes[offers[3]].Party.Served,4),Unit(readyCount,3)};
                        waiterAction=nets[5].Choose(waiterState,mask,Roll(choices,explore),choices.NextDouble());
                        waiterPass=waiterAction==0?-1:offers[waiterAction];
                        waiterParty=waiterAction==0?order:passes[waiterPass].Party;waiterStart=t;
                        waiterUntil=t+Math.Max(1,4-state.ServiceLevel)+(spills/2)+mapDistance+(waiterParty.Table%2)+(waiterAction>0?Math.Abs(waiterPass-waiterParty.Table):0);
                    }
                    else waiterParty=null;
                }
                if(cleanerAction<0)
                {
                    int table=-1;for(int a=0;a<tables;a++)if(dirtyTables[a]>0){table=a;break;}
                    int mask=(table>=0?1:0)|(spills>0?2:0)|(menu.UsesPlates&&dirty>0&&washUntil<0?4:0);
                    if(mask!=0)
                    {
                        cleanerState=new[]{Unit(waiting,4),Unit(spills,6),Unit(dirty,12),Unit(clean,plateTotal),Unit(table<0?0:1,1),Unit(demand,8)};
                        cleanerAction=nets[4].Choose(cleanerState,mask,Roll(choices,explore),choices.NextDouble());
                        cleanerStart=t;clearTable=table;cleanerUntil=t+(cleanerAction==0?4:cleanerAction==1?5:1)+spills/3;
                    }
                }
                if(menu.UsesPlates && dirty>0 && washUntil<0 && cleanerAction==2)
                {
                    int capacity=4+state.WashLevel,load=Math.Min(capacity,dirty);
                    bool forced=dirty>=capacity || clean<demand || allDone;
                    if(washWait<0){washWait=t;washState=WasherBatchPolicy.State(load,capacity,clean,demand);washAction=nets[2].Choose(washState,3,Roll(choices,explore),choices.NextDouble());}
                    if(forced || washAction==1 || t-washWait>=6)
                    { washCleanerState=cleanerState;washing=load;dirty-=load;washStart=t;washShortage=clean<demand;cleanerAction=2;cleanerUntil=t+load*2;washUntil=cleanerUntil+Math.Max(6,15-state.WashLevel*3);if(forced && washWait==t)washState=null; }
                }
                if(demand>0){serviceTicks++;if(clean==0)shortageTicks++;}
                bool cleanTables=true;for(int a=0;a<tables;a++)if(occupied[a]!=null)cleanTables=false;
                if(allDone && kitchen.RemainingFood>0 && cleanerAction<0)
                { int discard=kitchen.DiscardRemainder();output.Discarded+=discard;cleanerAction=3;cleanerUntil=t+2+discard/2; }
                if(allDone && cleanTables && spills==0 && dirty==0 && washing==0 && cleanerAction<0 && waiterAction<0 && t>=chefUntil)
                { output.Won=true;output.Reason="completed";break; }
                // Choose handoff first: its starting interval cannot also perform kitchen labor.
                if(t<chefUntil)output.ChefHandoffSeconds++;
                kitchen.Advance(1,t>=chefUntil);
            }
        Finished:
            output.KitchenLaborSeconds=kitchen.LaborSeconds;
            output.Lost=output.Requested-output.Served;
            output.Burned=kitchen.Waste;output.Produced=kitchen.Produced;
            output.Money=output.Served*10-output.Burned*2;state.Budget+=Math.Max(0,output.Money);
            if(output.Won)state.CompletedDays++;
            if(output.Reason.Length==0)output.Reason="closing_cleanup_timeout";
            if(!output.Won)
            {
                foreach(var p in parties) foreach(var decision in p.Decisions)output.Samples.Add(new SimSample(1,decision.Item1,decision.Item2,-1));
                foreach(var p in parties) foreach(var decision in p.Dispatches)output.Samples.Add(new SimSample(5,decision.Item1,decision.Item2,-1));
                foreach(var pass in passes) if(pass!=null) output.Samples.Add(new SimSample(0,pass.State,pass.Action,CookPolicy.Outcome(false,output.Elapsed-pass.Started)));
                if(waiterAction>=0) output.Samples.Add(new SimSample(5,waiterState,waiterAction,-1));
                if(cleanerAction>=0&&cleanerAction<2) output.Samples.Add(new SimSample(4,cleanerState,cleanerAction,-1));
            }
            float equipmentReward=Math.Max(-1f,Math.Min(1f,(output.Won?1f:0f)-output.Lost/(float)output.Requested
                -(output.Served==0?1:output.WaitSeconds/(float)output.Served/360)));
            foreach(var purchase in purchases)output.Samples.Add(new SimSample(7,purchase.Item1,purchase.Item2,equipmentReward));
            state.PreviousWait=output.Served==0?180:output.WaitSeconds/(float)output.Served;
            state.PreviousShortage=serviceTicks==0?0:shortageTicks/(float)serviceTicks;
            output.CleanPlates=clean;output.DirtyPlates=dirty+washing;output.Spills=spills;output.Budget=state.Budget;
            output.KitchenLevel=state.KitchenLevel;output.ServiceLevel=state.ServiceLevel;output.WashLevel=state.WashLevel;
            return output;
        }
    }
}
