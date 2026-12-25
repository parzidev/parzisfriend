using System;
using System.IO;
namespace ChefBot
{
    // Drives the production decision and checkpoint hooks without a Unity process.
    public partial class ChefBotSystem
    {
        bool liveAuto=false;
        int localDish=0, liveDay;
        string localPlayPath;
        static string LiveCampaignName(string name, string extension) => name + extension;
        string LiveFile(string path) => throw new Exception("Supervised path in ordinary play");
        readonly TrainingNet[] liveNets = new TrainingNet[8];
        LiveDayPolicy ledger;
        void LiveLog(string message) { Console.WriteLine(message); }
        void Check(bool ok) { if(!ok) throw new Exception("Failure on service "+liveDay); }
        void Service(int day, bool? result, int confirmed, int updates)
        {
            liveDay=day;
            ledger=new LiveDayPolicy { Started=true };
            LivePpoStart();
            Check(LivePpoActive);
            for(int i=0; i<=confirmed; i++)
            {
                int role=i%8;
                Check(liveNets[role].PolicyChoice!=null);
                var input=new float[]{.1f,.3f,.4f,.2f,.6f};
                int chosen=liveNets[role].Choose(input,7,.5,(i%11)/11.0);
                if(i<confirmed)LivePpoConfirmed(role,input,chosen,.2f);
            }
            if(result.HasValue)LivePpoFinish(result.Value);
            LivePpoStop();
            foreach(var net in liveNets)Check(net.PolicyChoice==null);
            Check(PpoPolicy.Load(localPlayPath).Updates==updates);
        }
        static void Main()
        {
            var host=new ChefBotSystem();
            for(int i=0;i<8;i++)host.liveNets[i]=new TrainingNet();
            string root=Path.Combine(Path.GetTempPath(),"chefservice-"+Guid.NewGuid());
            try
            {
                Directory.CreateDirectory(root);
                host.localPlayPath=Path.Combine(root,"ppo15.bin");
                new PpoPolicy(174).Save(host.localPlayPath);
                host.Service(1,null,12,0);
                host.Service(1,true,0,0);
                host.Service(1,true,300,1);
                host.Service(1,true,24,1);
                host.Service(2,false,19,2);
                host.Service(3,null,33,2);
                Console.WriteLine("PASS: live PPO callbacks, interrupted service, unconfirmed choices, win, replay and loss");
            }
            finally { if(Directory.Exists(root))Directory.Delete(root,true); }
        }
    }
}
