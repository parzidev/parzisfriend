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
        // Giving way, waiting, washing and the order of work are the same skill in every restaurant. Routes, counters
        // and menus are not, those start anew. Returns the restaurant it came from, null when nothing was copied.
        internal static string CarryOver(string all, string directory)
        {
            if (Directory.Exists(directory) || !Directory.Exists(all)) return null;
            string from = null; var newest = DateTime.MinValue;
            foreach (string other in Directory.GetDirectories(all))
            {
                string file = Path.Combine(other, "methods-v1.tsv"); if (!File.Exists(file)) continue;
                var at = File.GetLastWriteTimeUtc(file); if (at > newest) { newest = at; from = other; }
            }
            if (from == null) return null;
            var known = MethodMemory.Load(Path.Combine(from, "methods-v1.tsv"));
            Directory.CreateDirectory(directory);
            known.Weaken(.4); known.Save(Path.Combine(directory, "methods-v1.tsv"));
            foreach (string name in new[] { "jobs-v1.bin", "washer-start-v1.bin", "dish-learning-v1.bin" })
                if (File.Exists(Path.Combine(from, name))) File.Copy(Path.Combine(from, name), Path.Combine(directory, name), false);
            return Path.GetFileName(from);
        }
        internal static void Commit(string temporary, string path)
        {
            PpoPolicy.Load(temporary);
            if (File.Exists(path)) File.Replace(temporary, path, path + ".bak");
            else File.Move(temporary, path);
        }
    }
}
