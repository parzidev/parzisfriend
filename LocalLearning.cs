using System;
using System.IO;
namespace ChefBot
{
    // Checkpoint transactions never modify the active model until validation succeeds.
    internal static class LocalLearning
    {
        internal static PpoPolicy Load(string path, Func<Stream> seed)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            foreach (string candidate in new[] { path, path + ".bak" })
            {
                if (!File.Exists(candidate)) continue;
                try
                {
                    var model = PpoPolicy.Load(candidate);
                    if (candidate != path)
                    {
                        model.Save(path + ".recover.tmp");
                        if (File.Exists(path)) File.Replace(path + ".recover.tmp", path, null);
                        else File.Move(path + ".recover.tmp", path);
                    }
                    return model;
                }
                catch (Exception) { }
            }
            string temporary = path + ".seed.tmp";
            try
            {
                using (var input = seed())
                {
                    if (input == null) throw new InvalidDataException("Bundled PPO seed missing.");
                    using (var output = File.Create(temporary)) input.CopyTo(output);
                }
                var model = PpoPolicy.Load(temporary);
                // A corrupt primary must not replace a valid backup.
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
                return model;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        internal static void Commit(string temporary, string path)
        {
            PpoPolicy.Load(temporary);
            if (File.Exists(path)) File.Replace(temporary, path, path + ".bak");
            else File.Move(temporary, path);
        }
    }
}
