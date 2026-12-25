using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Entities;

namespace ChefBot
{
    // The bots' own experience with every action, recipe step and preparation order. It is measured on
    // whatever menu is being played, so a new dish needs no code of its own. See MethodMemory.
    public partial class ChefBotSystem
    {
        MethodMemory methods; string methodsRoot;
        readonly Dictionary<int, int> stepFailures = new Dictionary<int, int>();
        string MethodsPath => Path.Combine(TrainingRoot, "methods-v1.tsv");
        MethodMemory Methods()
        {
            if (methods != null && methodsRoot == TrainingRoot) return methods;
            methodsRoot = TrainingRoot; prepTrial = null;
            try { methods = MethodMemory.Load(MethodsPath); }
            catch (Exception ex) { methods = new MethodMemory(); Log("METHOD memory unavailable: " + ex.Message); }
            return methods;
        }
        void SaveMethods()
        {
            if (methods == null || methodsRoot != TrainingRoot) return;
            try { Directory.CreateDirectory(TrainingRoot); methods.Save(MethodsPath); } catch (Exception ex) { Log("METHOD save failed: " + ex.Message); }
        }

        // ---------- recipe steps ----------
        static string StepKey(NK kind, int item) => "step:" + kind + ":" + item;
        IEnumerable<int> ExecHand(Node n, int depth, bool stockPrep = false)
        {
            int who = cur == null ? -1 : cur.Index; float began = Now, paused = pausedTotal;
            stepFailures.TryGetValue(who, out int before);
            foreach (var step in ExecStep(n, depth, stockPrep)) yield return step;
            bool ok = R; stepFailures.TryGetValue(who, out int after);
            // Only the step that really went wrong is blamed, not the dish around it.
            if (!ok) { if (after != before) yield break; stepFailures[who] = before + 1; }
            Methods().Observe(StepKey(n.Kind, n.Item), "do", Now - began - (pausedTotal - paused), ok);
            if (!ok) Log("STEP failed " + n.Kind + " " + Dump.Name(n.Item) + " trouble=" + Methods().Trouble(StepKey(n.Kind, n.Item), "do").ToString("F0"));
        }
        float StepTrouble(NK kind, int item) => abstractMode ? 0 : Methods().Trouble(StepKey(kind, item), "do");
        float StepSeconds(Node n) { float wait = 0, hands = JobHands(n, ref wait); return hands + wait; }

        // ---------- what to prepare first ----------
        sealed class PrepChoice { internal string Context, Way; internal float At; internal double Waited; }
        const float PrepWatch = 60f;
        PrepChoice prepTrial; string prepContext, lastPrepOrder; HashSet<int> prepWays = new HashSet<int>();
        double orderWait; float orderWaitAt, pausedTotal;
        // Guests' waiting time in the minute after a choice is what that choice cost.
        void ObservePrepOrder()
        {
            float elapsed = Now - orderWaitAt; if (elapsed < (Time.IsPaused ? .05f : 1f) && elapsed >= 0) return;
            orderWaitAt = Now;
            if (!historyDay) { prepTrial = null; waitTrials.Clear(); filled = 0; standing = 0; stoodStill.Clear(); return; }
            if (Time.IsPaused && elapsed > 0)
            {
                // The pots stand still while the game is paused; so do their timers and everything being measured.
                pausedTotal += elapsed;
                foreach (var job in aheadJobs) job.Started += elapsed;
                foreach (var trial in waitTrials) trial.At += elapsed;
                if (prepTrial != null) prepTrial.At += elapsed;
            }
            if (!enabled || Time.IsPaused) return;
            if (elapsed > 0 && elapsed < 3f) orderWait += OpenMeals().Count * elapsed;
            SettleWaits();
            if (prepTrial == null || Now - prepTrial.At < PrepWatch) return;
            double cost = orderWait - prepTrial.Waited;
            Methods().Observe(prepTrial.Context, prepTrial.Way, cost, true);
            Log("PREP result " + prepTrial.Way + " waited=" + cost.ToString("F1") + "s " + string.Join("; ", Methods().Lines(prepTrial.Context)));
            prepTrial = null;
        }
        void PrepStarted(int dish)
        {
            if (prepTrial != null || prepContext == null || !prepWays.Contains(dish)) return;
            prepTrial = new PrepChoice { Context = prepContext, Way = dish.ToString(), At = Now, Waited = orderWait };
        }
        // First guess: long work on a dish that is ordered often. Then the measured waiting time decides.
        List<PrepEntry> LongestFirst(List<PrepEntry> list)
        {
            prepContext = null;
            var slots = Enumerable.Range(0, list.Count).Where(i => list[i].MenuItem != 0 && !list[i].Manual).ToList();
            var dishes = slots.Select(i => list[i].MenuItem).ToList();
            var missing = slots.Where(i => Appls.Count(a => !a.IsTable && a.HeldId == list[i].Item) < list[i].Want).Select(i => list[i].MenuItem).Distinct().ToList();
            if (missing.Count < 2) return list;
            int menu = MenuItems().Count();
            var seconds = slots.Select(i => StepSeconds(Plan(list[i].Item, new HashSet<int>(), 0, noLoose: true))).ToList();
            var value = missing.ToDictionary(d => d, d => Demand().Chance(d, menu) * Enumerable.Range(0, slots.Count).Where(k => dishes[k] == d).Max(k => (double)seconds[k]));
            var order = PortionRule.Order(dishes, seconds, d => Demand().Chance(d, menu));
            // Leaving a dish for later risks its whole preparation time.
            missing = missing.OrderBy(d => d).ToList();
            var prior = missing.Select(d => value.Where(v => v.Key != d).Sum(v => v.Value)).ToList();
            prepContext = "prep:" + string.Join(",", MenuItems().OrderBy(x => x)) + ":" + Math.Min(2, OpenMeals().Count);
            prepWays = new HashSet<int>(missing);
            var names = missing.Select(d => d.ToString()).ToList();
            int first = missing[Methods().Choose(prepContext, names, Methods().OnSameLevel(prepContext, names, prior),
                OpenMeals().Count > 0 ? 0 : .5)];   // no experiments while guests are waiting;
            order = order.Where(k => dishes[k] == first).Concat(order.Where(k => dishes[k] != first)).ToList();
            var sorted = new List<PrepEntry>(list);
            for (int k = 0; k < slots.Count; k++) sorted[slots[k]] = list[slots[order[k]]];
            string text = string.Join(", ", order.Select(k => list[slots[k]].Name + " " + seconds[k].ToString("F0") + "s x " + Demand().Chance(dishes[k], menu).ToString("F2")));
            if (text != lastPrepOrder) { lastPrepOrder = text; Log("PREP order " + text); }
            return sorted;
        }
        string MethodsDump()
        {
            var m = Methods();
            return IdleDump() + string.Concat(m.Lines("portion:").Concat(m.Lines("pot:")).Concat(m.Lines("idle:")).Concat(m.Lines("stain:")).Concat(m.Lines("prep:")).Concat(m.Lines("step:").Where(l => !l.EndsWith("ok100%", StringComparison.Ordinal))).Take(40).Select(l => "METHOD " + l + "\n"));
        }
    }
}
