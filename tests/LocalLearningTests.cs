using System;
using System.IO;
namespace ChefBot
{
    static class LocalLearningTests
    {
        static void Check(bool ok, string why) { if(!ok) throw new Exception(why); }
        static void Main()
        {
            string root=Path.Combine(Path.GetTempPath(),"chefbot-local-"+Guid.NewGuid());
            Directory.CreateDirectory(root);
            try
            {
                string seed=Path.Combine(root,"seed"), path=Path.Combine(root,"slot1","ppo15.bin");
                new PpoPolicy(19).Save(seed);
                var model=LocalLearning.Load(path,()=>File.OpenRead(seed));
                Check(File.Exists(path),"seed installed");
                string temporary=path+".tmp";
                model.Save(temporary); LocalLearning.Commit(temporary,path);
                Check(File.Exists(path+".bak"),"last good retained");
                byte[] good=File.ReadAllBytes(path);
                File.WriteAllText(temporary,"bad");
                try { LocalLearning.Commit(temporary,path); throw new Exception("accepted corruption"); }
                catch(InvalidDataException) { }
                Check(Convert.ToBase64String(good)==Convert.ToBase64String(File.ReadAllBytes(path)),"bad write preserved primary");
                File.WriteAllText(path,"corrupt");
                LocalLearning.Load(path,()=>{throw new Exception("backup should recover");});
                Check(Convert.ToBase64String(good)==Convert.ToBase64String(File.ReadAllBytes(path)),"backup recovered");
                string other=Path.Combine(root,"slot2","ppo15.bin");
                LocalLearning.Load(other,()=>File.OpenRead(seed));
                Check(File.Exists(other) && path!=other,"isolated save");
                Console.WriteLine("LocalLearningTests passed");
            }
            finally {Directory.Delete(root,true);}
        }
    }
}
