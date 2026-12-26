using System;
using System.Collections.Generic;
using System.IO;

namespace ChefBot
{
    // Each observation is an executed table edge, including its final handoff.
    internal sealed class DeliveryPolicy
    {
        sealed class Sample { public float Seconds; public int Success, Failure; }
        readonly Dictionary<string, Sample> samples = new Dictionary<string, Sample>();
        public static bool ValidTrial(bool activeDay, bool holdingOriginal, bool delivered, float seconds)
            => activeDay && (delivered || holdingOriginal) && seconds >= .05f && seconds <= 120;
        public float Cost(string key, int steps)
        {
            if (!samples.TryGetValue(key, out var s)) return steps * .35f + 1;
            return steps * .35f + s.Seconds + 12f * s.Failure / (1 + s.Success);
        }
        public void Observe(string key, float seconds, bool delivered)
        {
            if (!LearningSwitch.On) return;
            if (string.IsNullOrEmpty(key) || float.IsNaN(seconds) || float.IsInfinity(seconds) || seconds < 0 || seconds > 120) return;
            if (!samples.TryGetValue(key, out var s))
            {
                if (samples.Count >= 8192) return;
                samples[key] = s = new Sample();
            }
            s.Seconds = s.Success + s.Failure == 0 ? seconds : .75f * s.Seconds + .25f * seconds;
            if (delivered) s.Success = Math.Min(10000, s.Success + 1);
            else s.Failure = Math.Min(10000, s.Failure + 1);
        }
        public void Save(string path)
        {
            var temp = path + ".tmp";
            using (var w = new BinaryWriter(File.Create(temp)))
            {
                w.Write(1); w.Write(samples.Count);
                foreach (var p in samples) { w.Write(p.Key); w.Write(p.Value.Seconds); w.Write(p.Value.Success); w.Write(p.Value.Failure); }
            }
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }
        public void Load(string path)
        {
            if (!File.Exists(path)) return;
            try
            {
                var loaded = new Dictionary<string, Sample>();
                using (var r = new BinaryReader(File.OpenRead(path)))
                {
                    if (r.ReadInt32() != 1) return;
                    int count = r.ReadInt32(); if (count < 0 || count > 8192) return;
                    for (int i = 0; i < count; i++)
                    {
                        string key = r.ReadString(); float seconds = r.ReadSingle(); int success = r.ReadInt32(), failure = r.ReadInt32();
                        if (key.Length > 4096 || float.IsNaN(seconds) || float.IsInfinity(seconds) || seconds < 0 || seconds > 120 || success < 0 || failure < 0) return;
                        loaded.Add(key, new Sample { Seconds = seconds, Success = success, Failure = failure });
                    }
                }
                samples.Clear(); foreach (var p in loaded) samples.Add(p.Key, p.Value);
            }
            catch (IOException) { } catch (ArgumentException) { }
        }
    }
}
