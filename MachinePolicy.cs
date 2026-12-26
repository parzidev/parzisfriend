using System;
using System.Collections.Generic;
using System.IO;

namespace ChefBot
{
    // Learns only completed, attributable execution attempts, never recipe probes.
    internal sealed class MachinePolicy
    {
        sealed class Sample { public int Count, Failed; public float Seconds; }
        readonly Dictionary<string, Sample> samples = new Dictionary<string, Sample>();
        public int Updates { get; private set; }
        public int Successes { get; private set; }
        public int Failures => Updates - Successes;
        static string Key(int source, int process, int appliance) => source + ":" + process + ":" + appliance;
        public int Attempts(int source, int process, int appliance)
            => samples.TryGetValue(Key(source, process, appliance), out var s) ? s.Count : 0;
        public float Score(int source, int process, int appliance)
        {
            if (!samples.TryGetValue(Key(source, process, appliance), out var s)) return 0;
            return -Math.Min(6f, s.Seconds * .05f) - 8f * s.Failed / s.Count;
        }
        // Caller supplies only compatible, reachable, unoccupied, safe stations.
        // Exploration is deterministic and bounded by the existing travel ranking.
        public int Choose(int source, int process, int[] applianceIds, float[] baseScores, bool explore)
        {
            if (applianceIds == null || baseScores == null || applianceIds.Length != baseScores.Length) return -1;
            int best = -1; float value = float.NegativeInfinity, baseline = float.NegativeInfinity;
            for (int i = 0; i < baseScores.Length; i++)
            {
                if (float.IsNaN(baseScores[i]) || float.IsInfinity(baseScores[i])) continue;
                baseline = Math.Max(baseline, baseScores[i]);
                float score = baseScores[i] + Score(source, process, applianceIds[i]);
                if (score > value) { value = score; best = i; }
            }
            if (best < 0 || !explore || !LearningSwitch.On || Updates % 8 != 0) return best;
            int novel = -1;
            for (int i = 0; i < baseScores.Length; i++)
                if (!float.IsNaN(baseScores[i]) && !float.IsInfinity(baseScores[i])
                    && baseScores[i] >= baseline - 2f && Attempts(source, process, applianceIds[i]) == 0
                    && (novel < 0 || baseScores[i] > baseScores[novel])) novel = i;
            return novel >= 0 ? novel : best;
        }
        public void Observe(int source, int process, int appliance, bool success, float seconds)
        {
            if (!LearningSwitch.On) return;
            if (float.IsNaN(seconds) || float.IsInfinity(seconds) || seconds < 0 || seconds > 240f) return;
            string key = Key(source, process, appliance);
            if (!samples.TryGetValue(key, out var s))
            {
                if (samples.Count >= 4096) return;
                samples[key] = s = new Sample();
            }
            if (s.Count >= 1000000) return;
            s.Seconds = s.Count == 0 ? seconds : s.Seconds + .25f * (seconds - s.Seconds);
            s.Count++; if (!success) s.Failed++;
            Updates++; if (success) Successes++;
        }
        public string Summary()
        {
            var lines = new List<string>();
            foreach (var kv in samples)
                lines.Add("MACHINE source:process:appliance=" + kv.Key + " attempts=" + kv.Value.Count
                    + " failures=" + kv.Value.Failed + " seconds=" + kv.Value.Seconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
            lines.Sort(StringComparer.Ordinal);
            return string.Join("\n", lines) + (lines.Count > 0 ? "\n" : "");
        }
        public void Save(string path)
        {
            string temp = path + ".tmp";
            using (var w = new BinaryWriter(File.Create(temp)))
            {
                w.Write(1); w.Write(samples.Count);
                foreach (var kv in samples) { w.Write(kv.Key); w.Write(kv.Value.Count); w.Write(kv.Value.Failed); w.Write(kv.Value.Seconds); }
            }
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        public void Load(string path)
        {
            if (!File.Exists(path)) return;
            try
            {
                var loaded = new Dictionary<string, Sample>(); int updates = 0, successes = 0;
                using (var r = new BinaryReader(File.OpenRead(path)))
                {
                    if (r.ReadInt32() != 1) return;
                    int count = r.ReadInt32(); if (count < 0 || count > 4096) return;
                    for (int i = 0; i < count; i++)
                    {
                        string key = r.ReadString(); int n = r.ReadInt32(), failed = r.ReadInt32(); float seconds = r.ReadSingle();
                        if (key.Length > 80 || n <= 0 || n > 1000000 || failed < 0 || failed > n || float.IsNaN(seconds) || float.IsInfinity(seconds) || seconds < 0 || seconds > 240f || loaded.ContainsKey(key)) return;
                        loaded[key] = new Sample { Count = n, Failed = failed, Seconds = seconds };
                        updates += n; successes += n - failed;
                    }
                }
                samples.Clear(); foreach (var kv in loaded) samples.Add(kv.Key, kv.Value);
                Updates = updates; Successes = successes;
            }
            catch (IOException) { }
            catch (ArgumentException) { }
        }
    }
}
