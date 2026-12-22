using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace ChefBot
{
    internal static class PpoRunner
    {
        static readonly string[] Names={"rookie-cook-v1.bin","order-window-v2.bin","washer-batches-v1.bin","production-v1.bin","cleaning-v1.bin","service-dispatch-v1.bin","kitchen-timing-v1.bin","equipment-v1.bin"};
        sealed class Result
        {
            internal int Days,Wins; internal long Served,Requested,Lost,Burned,Wait;
            internal readonly List<PpoPolicy.Step> Steps=new List<PpoPolicy.Step>();
            internal readonly List<string> Rows=new List<string>();
            internal double Score {get{return Wins*1000000.0+Days*10000.0+1000.0*Served/Math.Max(1,Requested)-Lost*10-Burned-Wait*.00001;}}
        }
        static int Main(string[] a){try{Run(a);return 0;}catch(Exception e){Console.Error.WriteLine(e);return 1;}}
        static TrainingNet[] Load(string path)
        {
            var n=new TrainingNet[8];for(int r=0;r<8;r++){n[r]=new TrainingNet();if(!n[r].Load(Path.Combine(path,Names[r])))throw new IOException("Invalid baseline "+Names[r]);}return n;
        }
        static string Key(int role,int action,float[] state){return role+":"+action+":"+string.Join(";",state.Select(x=>x.ToString("R",CultureInfo.InvariantCulture)));}
        static Result Campaign(string input,PpoPolicy policy,int seed,int horizon,bool train,string phase,int round)
        {
            var nets=Load(input);var result=new Result();var state=new CampaignState();
            for(int day=1;day<=horizon;day++)
            {
                var decisions=new List<PpoPolicy.Step>();
                for(int r=0;r<8;r++)
                {
                    nets[r].StartDay();int role=r;
                    if(policy!=null)nets[r].PolicyChoice=(s,mask,roll)=>{
                        float lp,v;int action=policy.Choose(role,s,mask,phase.Contains("greedy")?-1:roll,out lp,out v);
                        decisions.Add(new PpoPolicy.Step{Role=role,State=(float[])s.Clone(),Action=action,Mask=mask,LogP=lp,Value=v});return action;
                    };
                }
                int daySeed=unchecked(seed+day*7919);
                var d=CampaignDay.Run(Menu.ForSeed(1),daySeed,day,state,nets,train);
                if(d.Requested<=0||d.Served+d.Lost!=d.Requested||(d.Won&&d.Lost!=0))throw new InvalidDataException("Invalid campaign outcome");
                // Samples clone states. Match outcomes to chronological actual choices by full state,
                // role and action; generated samples without a real matching choice are excluded.
                var queues=new Dictionary<string,Queue<PpoPolicy.Step>>();
                foreach(var step in decisions){string k=Key(step.Role,step.Action,step.State);Queue<PpoPolicy.Step> q;if(!queues.TryGetValue(k,out q))queues[k]=q=new Queue<PpoPolicy.Step>();q.Enqueue(step);}
                int matched=0,unmatched=0;
                foreach(var sample in d.Samples){Queue<PpoPolicy.Step> q;if(queues.TryGetValue(Key(sample.Role,sample.Action,sample.State),out q)&&q.Count>0){q.Dequeue().Reward+=Math.Max(-2,Math.Min(2,sample.Reward));matched++;}else unmatched++;}
                // Real service, loss, waste and queue waiting shape every actual choice, including
                // choices still pending when a failed day terminates. No fabricated target actions.
                float outcome=(float)(d.Served/(double)d.Requested-d.Lost*2.0/d.Requested-d.Burned*.02-d.WaitSeconds/(double)Math.Max(1,d.Served)/360.0);
                foreach(var step in decisions)step.Reward+=outcome/Math.Max(1,decisions.Count);
                if(decisions.Count>0)decisions[decisions.Count-1].Reward+=d.Won?1f:-2f;
                result.Steps.AddRange(decisions);
                result.Requested+=d.Requested;result.Served+=d.Served;result.Lost+=d.Lost;result.Burned+=d.Burned;result.Wait+=d.WaitSeconds;
                result.Rows.Add(string.Join(",",phase,round,seed,daySeed,day,d.Won?1:0,d.Requested,d.Served,d.Lost,d.Burned,d.WaitSeconds,decisions.Count,decisions.Count(x=>(x.Mask&(x.Mask-1))==0),matched,unmatched,decisions.Count-matched,(d.Reason??"").Replace(",",";").Replace("\n"," ").Replace("\r"," ")));
                if(!d.Won)break;result.Days++;if(day==15)result.Wins++;
            }
            return result;
        }
        static Result[] Batch(string input,string snapshot,int seed,int count,int workers,int horizon,bool train,string phase,int round)
        {
            var results=new Result[count];
            Parallel.For(0,count,new ParallelOptions{MaxDegreeOfParallelism=workers},i=>results[i]=Campaign(input,snapshot==null?null:PpoPolicy.Load(snapshot),unchecked(seed+i*104729),horizon,train,phase,round));return results;
        }
        static double Score(Result[] results){return results.Sum(x=>x.Score);}
        static void Rows(StreamWriter writer,Result[] results){foreach(var r in results)foreach(var row in r.Rows)writer.WriteLine(row);writer.Flush();}
        static void Run(string[] a)
        {
            if(a.Length!=7)throw new ArgumentException("input output rounds seed workers episodes evaluationTrials");
            string input=Path.GetFullPath(a[0]),output=Path.GetFullPath(a[1]);int rounds=int.Parse(a[2]),seed=int.Parse(a[3]),workers=int.Parse(a[4]),episodes=int.Parse(a[5]),trials=int.Parse(a[6]);
            if(rounds<1||rounds>10000||workers<1||workers>64||episodes<1||episodes>1024||trials<1||trials>1000)throw new ArgumentException("Invalid bounds");
            if(Directory.Exists(output)&&Directory.EnumerateFileSystemEntries(output).Any())throw new IOException("Use an empty results directory");Directory.CreateDirectory(output);Load(input);
            File.WriteAllText(Path.Combine(output,"config.txt"),"menu=steak\nseed="+seed+"\nworkers="+workers+"\nepisodes="+episodes+"\nrounds="+rounds+"\nevaluation_trials="+trials+"\nevaluation=sampled_fixed_seed;greedy_diagnostic_only\ninput="+input+"\n");
            string frozen=Path.Combine(output,"frozen.bin"),best=Path.Combine(output,"best.bin");var policy=new PpoPolicy(seed);policy.Save(best);
            using(var days=new StreamWriter(Path.Combine(output,"days.csv")))using(var progress=new StreamWriter(Path.Combine(output,"progress.csv")))
            {
                days.WriteLine("phase,round,campaign_seed,day_seed,day,won,requested,served,lost,burned,wait_seconds,decisions,single_action_decisions,matched_samples,unmatched_samples,decisions_without_local_sample,reason");
                progress.WriteLine("round,horizon,updates,steps,single_action_steps,validation_score,best_score,selected");
                int validationSeed=unchecked(seed+300000007),testSeed=unchecked(seed+600000011);
                var initial=Batch(input,best,validationSeed,trials,workers,15,false,"initial_validation",0);Rows(days,initial);double bestScore=double.NegativeInfinity;
                int horizon=1,streak=0;
                for(int round=1;round<=rounds;round++)
                {
                    policy.Save(frozen);
                    var batch=Batch(input,frozen,unchecked(seed+round*1000003),episodes,workers,horizon,true,"training",round);Rows(days,batch);
                    policy.Update(batch.Select(x=>x.Steps).Where(x=>x.Count>0).ToList(),unchecked(seed+round));
                    policy.Save(frozen);var validation=Batch(input,frozen,validationSeed,trials,workers,15,false,"validation",round);Rows(days,validation);
                    double score=Score(validation);bool improved=score>bestScore;if(improved){bestScore=score;policy.Save(best);}
                    progress.WriteLine(string.Join(",",round,horizon,policy.Updates,batch.Sum(x=>x.Steps.Count),batch.Sum(x=>x.Steps.Count(y=>(y.Mask&(y.Mask-1))==0)),score.ToString("R",CultureInfo.InvariantCulture),bestScore.ToString("R",CultureInfo.InvariantCulture),improved?1:0));progress.Flush();
                    Console.WriteLine("round={0} horizon={1} days={2}/{3} validation_days={4} wins={5}/{6} selected={7}",round,horizon,batch.Sum(x=>x.Days),horizon*episodes,validation.Sum(x=>x.Days),validation.Sum(x=>x.Wins),trials,improved);
                    streak=batch.Count(x=>x.Days==horizon)>=Math.Max(1,(episodes+1)/2)?streak+1:0;
                    if(streak>=2&&horizon<15){horizon=Math.Min(15,horizon+2);streak=0;}
                }
                policy.Save(Path.Combine(output,"last.bin"));
                Rows(days,Batch(input,best,validationSeed,trials,workers,15,false,"greedy_validation",rounds));
                var baseline=Batch(input,null,testSeed,trials,workers,15,false,"baseline_test",rounds);var selected=Batch(input,best,testSeed,trials,workers,15,false,"selected_test",rounds);var greedy=Batch(input,best,testSeed,trials,workers,15,false,"greedy_test",rounds);Rows(days,baseline);Rows(days,selected);Rows(days,greedy);
                using(var report=new StreamWriter(Path.Combine(output,"evaluation.csv"))){report.WriteLine("campaign_seed,baseline_completed_days,selected_completed_days,baseline_day15_win,selected_day15_win,baseline_served,selected_served,baseline_lost,selected_lost,greedy_completed_days,greedy_day15_win");for(int i=0;i<trials;i++)report.WriteLine(string.Join(",",unchecked(testSeed+i*104729),baseline[i].Days,selected[i].Days,baseline[i].Wins,selected[i].Wins,baseline[i].Served,selected[i].Served,baseline[i].Lost,selected[i].Lost,greedy[i].Days,greedy[i].Wins));}
                Console.WriteLine("heldout baseline days={0} wins={1}/{2}; selected days={3} wins={4}/{2}",baseline.Sum(x=>x.Days),baseline.Sum(x=>x.Wins),trials,selected.Sum(x=>x.Days),selected.Sum(x=>x.Wins));
            }
        }
    }
}
