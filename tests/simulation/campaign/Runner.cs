using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace ChefBot
{
    internal static class CampaignRunner
    {
        static readonly string[] Names=
        {
            "rookie-cook-v1.bin","order-window-v2.bin","washer-batches-v1.bin","production-v1.bin","cleaning-v1.bin","service-dispatch-v1.bin","kitchen-timing-v1.bin","equipment-v1.bin"
        };
        static readonly CultureInfo C=CultureInfo.InvariantCulture;
        sealed class Score
        {
            internal int Wins,Days;
            internal long Requested,Served,Lost,Burned;
            internal double Wait;
            internal double Value
            {
                get
                {
                    return Wins*1000000.0+Days*10000.0+(Requested==0?0:1000.0*Served/Requested)-Lost*10-Burned-Wait*.00001;
                }
            }
        }
        static int Main(string[] a)
        {
            try
            {
                Run(a);
                return 0;
            }
            catch(Exception e)
            {
                Console.Error.WriteLine(e);
                return 1;
            }
        }
        static int Seed(int seed,int menu,int domain,int round,int trial)
        {
            unchecked
            {
                return seed+menu*100003+domain*300000007+round*1009+trial*17;
            }
        }
        static TrainingNet[] Load(string dir,bool initial=false)
        {
            var n=new TrainingNet[8];
            for(int i=0; i<8; i++)
            {
                n[i]=new TrainingNet();
                if((!initial||i<3)&&!n[i].Load(Path.Combine(dir,Names[i])))throw new IOException("Invalid model "+dir+"/"+Names[i]);
            }
            return n;
        }
        static void Save(TrainingNet[] n,string dir)
        {
            Directory.CreateDirectory(dir);
            for(int i=0; i<8; i++)n[i].Save(Path.Combine(dir,Names[i]));
            var copy=Load(dir);
            for(int i=0; i<8; i++)
            {
                if(n[i].Updates!=copy[i].Updates||n[i].Remembered!=copy[i].Remembered||n[i].Replays!=copy[i].Replays)throw new IOException("Counter roundtrip mismatch");
                for(int p=0; p<8; p++)
                {
                    var x=new float[6];
                    if(p<6)x[p]=1;
                    else for(int j=0; j<6; j++)x[j]=p==6?.5f:-.5f;
                    n[i].Preview(x,0);
                    copy[i].Preview(x,0);
                    for(int j=0; j<4; j++)if(n[i].Outputs[j]!=copy[i].Outputs[j])throw new IOException("Inference roundtrip mismatch");
                }
            }
        }
        static void Copy(string from,string to)
        {
            Directory.CreateDirectory(to);
            foreach(var f in Names)File.Copy(Path.Combine(from,f),Path.Combine(to,f),true);
            Load(to);
        }
        static Score Campaign(Menu menu,int seed,TrainingNet[] n,bool explore,StreamWriter log,string phase,int round,List<SimSample> samples)
        {
            var state=new CampaignState();
            var score=new Score();
            var before=n.Select(x=>x.Updates).ToArray();
            for(int day=1; day<=15; day++)
            {
                foreach(var net in n)net.StartDay();
                int daySeed=unchecked(seed+day*7919);
                var d=CampaignDay.Run(menu,daySeed,day,state,n,explore);
                if(d.Requested<=0||d.Served<0||d.Lost<0||d.Served+d.Lost!=d.Requested||d.Burned<0||double.IsNaN(d.WaitSeconds)||double.IsInfinity(d.WaitSeconds)||d.WaitSeconds<0)throw new InvalidDataException("Invalid day outcome");
                if(d.Won&&(d.Served!=d.Requested||d.Lost!=0))throw new InvalidDataException("Incomplete day declared won");
                log.WriteLine(string.Join(",",phase,round,menu.Name,seed,daySeed,day,d.Won?1:0,d.Requested,d.Served,d.Lost,d.Burned,d.Washed,d.Produced,d.Cleaned,d.Cleared,Convert.ToString(d.WaitSeconds,C),d.Money,d.Upgrades,d.Discarded,d.Elapsed,d.Tables,d.CleanPlates,d.DirtyPlates,d.Spills,d.Budget,d.KitchenLevel,d.ServiceLevel,d.WashLevel,(d.Reason??"").Replace(",",";").Replace("\n"," ").Replace("\r"," ")));
                score.Requested+=d.Requested;
                score.Served+=d.Served;
                score.Lost+=d.Lost;
                score.Burned+=d.Burned;
                score.Wait+=d.WaitSeconds;
                if(samples!=null)
                {
                    // Uniform deterministic reservoir, bounded per role/day.
                    var pools=new List<SimSample>[8];
                    var seen=new int[8];
                    var rng=new Random(unchecked(seed+day*3571));
                    for(int r=0; r<8; r++)pools[r]=new List<SimSample>();
                    foreach(var s in d.Samples)
                    {
                        if(s.Role<0||s.Role>7)throw new InvalidDataException("Invalid role");
                        int count=++seen[s.Role];
                        var pool=pools[s.Role];
                        if(pool.Count<128)pool.Add(s);
                        else
                        {
                            int k=rng.Next(count);
                            if(k<128)pool[k]=s;
                        }
                    }
                    foreach(var pool in pools)samples.AddRange(pool);
                }
                if(!d.Won)break;
                score.Days++;
                if(day==15)score.Wins++;
            }
            for(int r=0; r<8; r++)if(n[r].Updates!=before[r])throw new InvalidDataException("Simulation mutated weights");
            return score;
        }
        static Score Evaluate(Menu m,int index,int seed,int domain,int round,int trials,TrainingNet[] n,StreamWriter log,string phase)
        {
            var sum=new Score();
            for(int t=0; t<trials; t++)
            {
                var s=Campaign(m,Seed(seed,index,domain,round,t),n,false,log,phase,round,null);
                sum.Wins+=s.Wins;
                sum.Days+=s.Days;
                sum.Requested+=s.Requested;
                sum.Served+=s.Served;
                sum.Lost+=s.Lost;
                sum.Burned+=s.Burned;
                sum.Wait+=s.Wait;
            }
            return sum;
        }
        static void Run(string[] a)
        {
            if(a.Length!=7)throw new ArgumentException("CampaignRunner input output additionalRounds seed workers validationTrials testTrials");
            string input=Path.GetFullPath(a[0]),output=Path.GetFullPath(a[1]);
            int rounds=int.Parse(a[2]),seed=int.Parse(a[3]),workers=int.Parse(a[4]),validation=int.Parse(a[5]),tests=int.Parse(a[6]);
            if(rounds<1||rounds>10000||workers<1||workers>64||validation<1||validation>100||tests<1||tests>1000)throw new ArgumentException("Invalid bounds");
            if(output==input||output.StartsWith(input+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new IOException("Output must be isolated");
            Load(input,true);
            Directory.CreateDirectory(output);
            string config=seed+","+validation+","+tests+","+input;
            string configPath=Path.Combine(output,"config.txt");
            if(File.Exists(configPath))
            {
                if(File.ReadAllText(configPath)!=config)throw new IOException("Resume configuration mismatch");
            }
            else File.WriteAllText(configPath,config);
            Parallel.For(0,Menu.Count,new ParallelOptions
            {
                MaxDegreeOfParallelism=workers
            }
            ,index=>
            {
                var menu=Menu.ForSeed(index);
                string dir=Path.Combine(output,menu.Name);
                Directory.CreateDirectory(dir);
                string baseline=Path.Combine(dir,"baseline");
                if(!Directory.Exists(baseline))Save(Load(input,true),baseline);
                var checkpoints=Directory.GetDirectories(dir,"checkpoint-*").OrderBy(x=>x,StringComparer.Ordinal).ToArray();
                int start=checkpoints.Length==0?0:int.Parse(Path.GetFileName(checkpoints.Last()).Substring(11));
                string latest=start==0?baseline:checkpoints.Last();
                var nets=Load(latest);
                int bestRound=0;
                double bestScore;
                string selectedPath=baseline;
                string[] provenance=Enumerable.Repeat("baseline",8).ToArray();
                long[] counts=new long[8];
                bool existed=File.Exists(Path.Combine(dir,"days.csv"));
                using(var days=new StreamWriter(Path.Combine(dir,"days.csv"),true))using(var selection=new StreamWriter(Path.Combine(dir,"selection.csv"),true))
                {
                    if(!existed)
                    {
                        days.WriteLine("phase,round,menu,campaign_seed,day_seed,day,won,requested,served,lost,burned,washed,produced,cleaned,cleared,wait_seconds,money,upgrades,discarded,elapsed,tables,clean_plates,dirty_plates,spills,budget,kitchen_level,service_level,wash_level,reason");
                        selection.WriteLine("round,validation_score,validation_campaign_wins,validation_completed_days,selected_round,cook_samples,waiter_samples,washer_samples,production_samples,cleaning_samples,dispatch_samples,timing_samples,equipment_samples,selected_validation_score,selected_snapshot,role_provenance");
                    }
                    if(start==0)bestScore=Evaluate(menu,index,seed,1,0,validation,Load(baseline),days,"baseline_validation").Value;
                    else
                    {
                        var meta=File.ReadAllLines(Path.Combine(latest,"state.txt"));
                        bestRound=int.Parse(meta[0]);
                        bestScore=double.Parse(meta[1],C);
                        counts=meta[2].Split(',').Select(long.Parse).ToArray();
                        selectedPath=Path.Combine(dir,meta[3]);
                        provenance=meta[4].Split(',');
                        Load(selectedPath);
                    }
                    for(int round=start+1; round<=start+rounds; round++)
                    {
                        var samples=new List<SimSample>();
                        Campaign(menu,Seed(seed,index,0,round,0),nets,true,days,"training",round,samples);
                        foreach(var s in samples)
                        {
                            nets[s.Role].LearnChoice(0,s.State,s.Action,s.Reward);
                            counts[s.Role]++;
                        }
                        string tmp=Path.Combine(dir,"pending-"+Guid.NewGuid().ToString("N")),checkpoint=Path.Combine(dir,"checkpoint-"+round.ToString("D6"));
                        Save(nets,tmp);
                        var score=Evaluate(menu,index,seed,1,0,validation,nets,days,"validation");
                        // Greedy coordinate replacements begin with the previous validation best.
                        // Compare the full candidate last, so a full improvement cannot skip role combinations.
                        // All comparisons use the same fixed validation seeds.
                        // Selected snapshots never share live weights with the continuously trained candidate.
                        for(int variant=0;variant<=8;variant++)
                        {
                            TrainingNet[] candidate;
                            string[] candidateProvenance;
                            Score candidateScore;
                            if(variant==8)
                            {
                                candidate=Load(tmp);
                                candidateProvenance=Enumerable.Repeat("round-"+round,8).ToArray();
                                candidateScore=score;
                            }
                            else
                            {
                                candidate=Load(selectedPath);
                                candidate[variant]=Load(tmp)[variant];
                                candidateProvenance=(string[])provenance.Clone();
                                candidateProvenance[variant]="round-"+round;
                                candidateScore=Evaluate(menu,index,seed,1,0,validation,candidate,days,"role_"+variant+"_validation");
                            }
                            bool improved=candidateScore.Value>bestScore;
                            if(improved)
                            {
                                string snapshot=Path.Combine(dir,"selected-"+round.ToString("D6")+"-"+variant+"-"+Guid.NewGuid().ToString("N"));
                                Save(candidate,snapshot);
                                File.WriteAllText(Path.Combine(snapshot,"provenance.csv"),"role,model,source\n"+string.Join("\n",Enumerable.Range(0,8).Select(r=>r+","+Names[r]+","+candidateProvenance[r]))+"\n");
                                selectedPath=snapshot;
                                provenance=candidateProvenance;
                                bestScore=candidateScore.Value;
                                bestRound=round;
                            }
                            string variantsPath=Path.Combine(dir,"variants.csv");
                            if(!File.Exists(variantsPath))File.WriteAllText(variantsPath,"round,variant,validation_score,validation_wins,validation_days,improved,selected_snapshot,role_provenance\n");
                            File.AppendAllText(variantsPath,string.Join(",",round,variant==8?"full":"role_"+variant,candidateScore.Value.ToString("R",C),candidateScore.Wins,candidateScore.Days,improved?1:0,Path.GetFileName(selectedPath),string.Join(";",provenance))+"\n");
                        }
                        File.WriteAllLines(Path.Combine(tmp,"state.txt"),new[]
                        {
                            bestRound.ToString(),bestScore.ToString("R",C),string.Join(",",counts),Path.GetFileName(selectedPath),string.Join(",",provenance)
                        });
                        Directory.Move(tmp,checkpoint);
                        selection.WriteLine(string.Join(",",round,score.Value.ToString("R",C),score.Wins,score.Days,bestRound,string.Join(",",counts),bestScore.ToString("R",C),Path.GetFileName(selectedPath),string.Join(";",provenance)));
                        selection.Flush();
                        days.Flush();
                        Console.WriteLine("menu={0} round={1} validation_campaigns={2}/{3} days={4} best={5}",menu.Name,round,score.Wins,validation,score.Days,bestRound);
                    }
                    string best=selectedPath;
                    Copy(best,Path.Combine(dir,"best"));
                    File.WriteAllText(Path.Combine(dir,"best","provenance.csv"),"role,model,source\n"+string.Join("\n",Enumerable.Range(0,8).Select(r=>r+","+Names[r]+","+provenance[r]))+"\n");
                    int end=start+rounds;
                    // New namespace on each continuation: test outcomes never select checkpoints.
                    var original=Evaluate(menu,index,seed,2,end,tests,Load(baseline),days,"original_test");
                    var selected=Evaluate(menu,index,seed,2,end,tests,Load(best),days,"selected_test");
                    var trained=Evaluate(menu,index,seed,2,end,tests,Load(Path.Combine(dir,"checkpoint-"+end.ToString("D6"))),days,"trained_test");
                    File.WriteAllText(Path.Combine(dir,"evaluation-"+end.ToString("D6")+".csv"),"menu,round,selected_round,test_campaigns,original_wins,selected_wins,original_days,selected_days,original_served,original_requested,selected_served,selected_requested,trained_wins,trained_days,trained_served,trained_requested,load_save_verified\n"+string.Join(",",menu.Name,end,bestRound,tests,original.Wins,selected.Wins,original.Days,selected.Days,original.Served,original.Requested,selected.Served,selected.Requested,trained.Wins,trained.Days,trained.Served,trained.Requested,"true")+"\n");
                }
            }
            );
        }
    }
}
