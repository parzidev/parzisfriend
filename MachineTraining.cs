using System;
using System.IO;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        readonly MachinePolicy machines = new MachinePolicy();
        string MachinePath => Path.Combine(TrainingRoot, "rookie-machines-v1.bin");
        string lastMachine = "none";
        void ObserveMachine(int source, int process, int appliance, bool success, float seconds)
        {
            if (!historyDay || cur == null || cur.Role != BotRole.Cook) return;
            int before = machines.Updates;
            machines.Observe(source, process, appliance, success, seconds);
            if (machines.Updates == before) return;
            lastMachine = $"{Dump.Name(appliance)} process={Dump.Name(process)} result={(success ? "ok" : "failed")} seconds={seconds:0.0}";
            SaveMachines();
        }
        void SaveMachines()
        {
            if (!LearningSwitch.On) return;
            if (machines.Updates == 0) return;
            try { Directory.CreateDirectory(Dump.Dir); machines.Save(MachinePath); }
            catch (Exception ex) { Debug.LogWarning("[parzisfriend] machine save: " + ex.Message); }
        }
        string MachinesDump() => $"MACHINES updates={machines.Updates} successes={machines.Successes} failures={machines.Failures} last={lastMachine}\n" + machines.Summary();
    }
}
