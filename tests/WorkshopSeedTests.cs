using System;
using System.IO;
using System.Reflection;
using System.Collections.Generic;
namespace ChefBot
{
    static class WorkshopSeedTests
    {
        static void Main()
        {
            var source = Assembly.LoadFrom(Path.GetFullPath("bin/Release/parzisfriend.dll"));
            string root = Path.Combine(Path.GetTempPath(), "parzisfriend-" + Guid.NewGuid());
            try
            {
                WorkshopSeed.Install(source, root);
                string[] roles={"rookie-cook-v1","order-window-v2","washer-batches-v1","production-v1","cleaning-v1","service-dispatch-v1","kitchen-timing-v1","equipment-v1"};
                foreach (string role in roles)
                    if (!new TrainingNet().Load(Path.Combine(root,role+".bin"))) throw new Exception("Missing role " + role);
                string auxiliary = Path.Combine(root, "equipment-v1.bin");
                File.WriteAllText(auxiliary,"do not replace");
                WorkshopSeed.Install(source,root);
                if(File.ReadAllText(auxiliary)!="do not replace")throw new Exception("Replaced local state");
                int menus=0;
                foreach (string row in File.ReadAllLines("models/workshop/selection.csv"))
                {
                    string[] data=row.Split(',');
                    if(data[0]=="menu")continue;
                    int dish=int.Parse(data[1]); bool special=data[9]=="1";
                    string path=Path.Combine(root, data[0],"ppo15.bin");
                    var policy=LocalLearning.Load(path,()=>WorkshopSeed.OpenPolicy(source,dish));
                    string expected=special?"models/workshop/menus/"+dish+".bin":"models/steak-day13/ChefBot/ppo15.bin";
                    if(Convert.ToBase64String(File.ReadAllBytes(path))!=Convert.ToBase64String(File.ReadAllBytes(expected))) throw new Exception("Wrong starter "+dish);
                    var steps=new List<PpoPolicy.Step>();
                    for(int role=0;role<8;role++)for(int mask=1;mask<=15;mask++)
                    {
                        var s=new PpoPolicy.Step{Role=role,Mask=mask,State=new float[6],Reward=.5f};
                        s.Action=policy.Choose(role,s.State,mask,.42,out s.LogP,out s.Value);
                        if((mask&(1<<s.Action))==0)throw new Exception("Invalid action");
                        steps.Add(s);
                    }
                    int initial=policy.Updates;
                    policy.Update(new List<List<PpoPolicy.Step>>{steps},43);
                    policy.MarkServiceDay(3);
                    policy.Save(path+".tmp");LocalLearning.Commit(path+".tmp",path);
                    if(LocalLearning.Load(path,()=>null).Updates!=initial+1 || PpoPolicy.Load(path+".bak").Updates!=initial) throw new Exception("Resume failed");
                    var resumed=LocalLearning.Load(path,()=>null);
                    if(resumed.CanLearnDay(3) || resumed.CanLearnDay(2) || !resumed.CanLearnDay(4))throw new Exception("Day replay guard");
                    if(resumed.Choose(0,new float[6],3,.51,out _,out _) != policy.Choose(0,new float[6],3,.51,out _,out _))throw new Exception("Replay policy changed");
                    menus++;
                }
                if(menus!=20)throw new Exception("Menu count");
                Console.WriteLine("PASS embedded models, 20 menu starts, 8 roles, 2400 masks, local updates and reload.");
            }
            finally { if(Directory.Exists(root))Directory.Delete(root,true); }
        }
    }
}
