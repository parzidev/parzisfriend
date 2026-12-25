// Runs every test class of this folder from one build. usage: RunAll.exe [name filter]
using System;
using System.Linq;
using System.Reflection;
static class RunAll
{
    static int Main(string[] args)
    {
        int failed = 0, count = 0;
        foreach (var type in Assembly.GetExecutingAssembly().GetTypes().Where(t => t.Name.EndsWith("Tests")).OrderBy(t => t.Name))
        {
            if (args.Length > 0 && !type.Name.Contains(args[0])) continue;
            var main = type.GetMethod("Main", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            if (main == null) continue;
            count++;
            try
            {
                object code = main.Invoke(null, main.GetParameters().Length == 0 ? null : new object[] { new string[0] });
                if (code is int n && n != 0) throw new Exception("exit code " + n);
            }
            catch (Exception ex) { failed++; Console.WriteLine("FAILED " + type.Name + ": " + (ex.InnerException ?? ex).Message); }
        }
        Console.WriteLine(count - failed + "/" + count + " test classes passed");
        return failed == 0 ? 0 : 1;
    }
}
