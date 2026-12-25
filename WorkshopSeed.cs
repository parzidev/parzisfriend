using System;
using System.IO;
using System.Reflection;

namespace ChefBot
{
    internal static class WorkshopSeed
    {
        const string Prefix = "ChefBot.Seed.";
        internal static Stream OpenPolicy(Assembly source, int dish)
        {
            return source.GetManifestResourceStream(Prefix + "Menu." + dish.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".bin")
                ?? source.GetManifestResourceStream(Prefix + "ppo15.bin");
        }

        // The DLL is immutable. Never overwrite an existing restaurant's learned state.
        internal static void Install(Assembly source, string directory)
        {
            Directory.CreateDirectory(directory);
            foreach (var entry in source.GetManifestResourceNames())
            {
                if (!entry.StartsWith(Prefix, StringComparison.Ordinal)) continue;
                string name = entry.Substring(Prefix.Length);
                if (name == "ppo15.bin" || name.StartsWith("Menu.", StringComparison.Ordinal)) continue;
                if (Path.GetFileName(name) != name) throw new InvalidDataException("Invalid model name");
                string destination = Path.Combine(directory, name);
                if (File.Exists(destination)) continue;
                string temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var input = source.GetManifestResourceStream(entry))
                    using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write)) input.CopyTo(output);
                    File.Move(temp, destination);
                }
                catch (IOException) when (File.Exists(destination)) { }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }
    }
}
