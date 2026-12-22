using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        readonly PrepSequencePolicy prepSequence = new PrepSequencePolicy();
        readonly Dictionary<int, PrepTrial> prepTrials = new Dictionary<int, PrepTrial>();
        string prepSequenceLast = "none";
        int prepSequenceSaved;
        static string PrepSequencePath => Path.Combine(Dump.Dir, "prep-sequence-v1.bin");
        sealed class PrepTrial
        {
            public Entity Group;
            public string Context, First, Layout;
            public float Started;
            public readonly Dictionary<string, int> Remaining = new Dictionary<string, int>();
            public readonly HashSet<Entity> Handed = new HashSet<Entity>();
        }
        bool SafePrepExplore(Entity group)
        {
            // Unknown patience is not permission to experiment.
            if (!EntityManager.Exists(group) || !EntityManager.HasComponent<CPatience>(group)) return false;
            var p = EntityManager.GetComponentData<CPatience>(group);
            return historyDay && enabled && !Time.IsPaused && !HasSingleton<SIsNightTime>()
                && (!p.Active || (p.StartTime > 0 && p.RemainingTime > p.StartTime * .6f));
        }
        string PrepContext(List<Order> missing)
        {
            // Only intermediate products that can feed these recipes matter. Plates,
            // customers and entity IDs never enter the persistent context.
            BuildIndexes();
            var excluded = new HashSet<int>(CleanIds());
            excluded.UnionWith(dirtyIds);
            var relevant = new HashSet<int>(missing.SelectMany(o => new[] { o.ItemId, o.ExtraId }
                .Concat(o.Comps ?? new List<int>()).Concat(o.Sides ?? new List<int>())).Where(id => id != 0 && !excluded.Contains(id)));
            var pending = new Queue<int>(relevant);
            while (pending.Count > 0)
            {
                int item = pending.Dequeue();
                if (!madeBy.TryGetValue(item, out var sources)) continue;
                foreach (var source in sources)
                    if (!source.Bad && !excluded.Contains(source.Src.ID) && relevant.Add(source.Src.ID))
                        pending.Enqueue(source.Src.ID);
            }
            var products = new List<int>();
            foreach (var a in Appls.Where(a => a.HasHolder && !a.IsTable && !ServerBuffet(a)
                && Reachable(a) && !Reserved.Contains(a.E) && !ClaimedByOther(MealStockClaim(a.E))))
            {
                var held = HeldBy(a.E);
                if (held == Entity.Null || !EntityManager.HasComponent<CItem>(held)) continue;
                int id = EntityManager.GetComponentData<CItem>(held).ID;
                if (!excluded.Contains(id) && relevant.Contains(id) && madeBy.TryGetValue(id, out var derivations)
                    && derivations.Any(d => !d.Bad) && !ClaimedByOther(MealStockClaim(held))) products.Add(id);
            }
            string context = RouteLayout() + "|d=" + string.Join(";", missing.Select(MealVariant).GroupBy(x => x).OrderBy(g => g.Key).Select(g => g.Key + "*" + g.Count()))
                + "|i=" + string.Join(",", products.GroupBy(x => x).OrderBy(g => g.Key).Select(g => g.Key + "*" + g.Count()));
            using (var hash = System.Security.Cryptography.SHA256.Create())
                return "prep-v1:" + BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(context))).Replace("-", "");
        }
        List<int> PrepSequenceOrder(List<Order> orders, Dictionary<int, Entity> allocated)
        {
            var indices = Enumerable.Range(0, orders.Count).ToList();
            // Select the first eligible service group; never move work across tables.
            var eligible = indices.Where(i => !allocated.ContainsKey(i) && OwnsAutomaticMeal(orders[i].ItemId)
                && !ClaimedByOther(MealClaim(orders[i])) && !ClaimedByOther(AutomaticMealClaim(orders[i].ItemId))
                && (!cookRetryAfter.TryGetValue(MealClaim(orders[i]), out float retry) || Now >= retry)).ToList();
            if (eligible.Count == 0) return indices;
            var group = orders[eligible[0]].Group;
            if (prepTrials.TryGetValue(cur.Index, out var prior) && prior.Group != group)
                prepTrials.Remove(cur.Index);
            var same = indices.Where(i => orders[i].Group == group && !allocated.ContainsKey(i)).ToList();
            if (same.Any(i => !eligible.Contains(i))) return indices;
            var options = same.Select(i => MealVariant(orders[i])).Distinct().ToList();
            if (options.Count < 2 || prepTrials.ContainsKey(cur.Index)) return indices;
            string context = PrepContext(same.Select(i => orders[i]).ToList());
            string choice = LiveLearningActive ? LivePrepVariant(orders, same)
                : prepSequence.Choose(context, options, SafePrepExplore(group));
            int selected = same.FirstOrDefault(i => MealVariant(orders[i]) == choice);
            if (!same.Contains(selected) || MealVariant(orders[selected]) != choice) return indices;
            // Swap only unallocated slots of this group, leaving every supply mapping intact.
            var ordered = same.Where(i => MealVariant(orders[i]) == choice)
                .Concat(same.Where(i => MealVariant(orders[i]) != choice)).ToList();
            for (int n = 0; n < same.Count; n++) indices[same[n]] = ordered[n];
            return indices;
        }
        void BeginPrepSequence(List<Order> orders, Dictionary<int, Entity> allocated, int index)
        {
            var order = orders[index];
            if (prepTrials.TryGetValue(cur.Index, out var active))
            {
                if (active.Group != order.Group || !active.Remaining.ContainsKey(MealVariant(order)))
                    prepTrials.Remove(cur.Index);
                else
                {
                    var missingNow = Enumerable.Range(0, orders.Count).Where(i => orders[i].Group == order.Group && !allocated.ContainsKey(i))
                        .Select(i => MealVariant(orders[i])).GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
                    if (active.Remaining.Any(p => !missingNow.TryGetValue(p.Key, out int n) || n < p.Value)) prepTrials.Remove(cur.Index);
                    return;
                }
            }
            if (!historyDay || !enabled || Time.IsPaused || allocated.ContainsKey(index)) return;
            var missing = Enumerable.Range(0, orders.Count).Where(i => orders[i].Group == order.Group
                && !allocated.ContainsKey(i)).Select(i => orders[i]).ToList();
            // A trial must be entirely owned by this chef.
            if (missing.Select(MealVariant).Distinct().Count() < 2 || missing.Any(o => !OwnsAutomaticMeal(o.ItemId)
                || ClaimedByOther(MealClaim(o)) || ClaimedByOther(AutomaticMealClaim(o.ItemId)))) return;
            var trial = new PrepTrial { Group = order.Group, Context = PrepContext(missing),
                First = MealVariant(order), Started = Now, Layout = RouteLayout() };
            foreach (var meal in missing)
            {
                string key = MealVariant(meal);
                trial.Remaining.TryGetValue(key, out int count); trial.Remaining[key] = count + 1;
            }
            prepTrials[cur.Index] = trial;
            prepSequenceLast = "first=" + trial.First + " pending=" + missing.Count;
            CaptureServiceDecision("prep-sequence " + prepSequenceLast);
        }
        void FinishPrepSequence(Order order, Entity physical)
        {
            if (cur == null || !prepTrials.TryGetValue(cur.Index, out var trial)) return;
            string variant = MealVariant(order);
            if (physical == Entity.Null || !enabled || Time.IsPaused || trial.Group != order.Group
                || !trial.Remaining.TryGetValue(variant, out int count) || !trial.Handed.Add(physical))
            { prepTrials.Remove(cur.Index); return; }
            CreditLivePrep(order);
            if (count == 1) trial.Remaining.Remove(variant); else trial.Remaining[variant] = count - 1;
            if (trial.Remaining.Count != 0) return;
            prepTrials.Remove(cur.Index);
            float elapsed = Now - trial.Started;
            if (!prepSequence.Observe(trial.Context, trial.First, elapsed)) return;
            prepSequenceLast = "first=" + trial.First + " seconds=" + elapsed.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)
                + " samples=" + prepSequence.Samples(trial.Context, trial.First);
            CaptureServiceDecision("prep-sequence " + prepSequenceLast);
            Log("prep-sequence " + prepSequenceLast);
            SavePrepSequence();
        }
        void SamplePrepSequence()
        {
            foreach (var pair in prepTrials.ToList())
            {
                var t = pair.Value;
                var bot = agents.FirstOrDefault(a => a.Index == pair.Key);
                if (!enabled || Time.IsPaused || !historyDay || !HasSingleton<SLayout>() || HasSingleton<SIsNightTime>()
                    || bot == null || bot.RemoveMe || bot.Role != BotRole.Cook || bot.Me == Entity.Null
                    || !EntityManager.Exists(bot.Me) || !EntityManager.Exists(t.Group) || Now - t.Started > 180f
                    || (EntityManager.HasComponent<CPatience>(t.Group) && EntityManager.GetComponentData<CPatience>(t.Group).Active
                        && EntityManager.GetComponentData<CPatience>(t.Group).RemainingTime <= 0))
                    prepTrials.Remove(pair.Key);
            }
        }
        void SavePrepSequence()
        {
            if (prepSequence.Updates == prepSequenceSaved) return;
            try
            {
                Directory.CreateDirectory(Dump.Dir);
                prepSequence.Save(PrepSequencePath);
                prepSequenceSaved = prepSequence.Updates;
            }
            catch (Exception ex) { UnityEngine.Debug.LogWarning("[parzisfriend] prep sequence save: " + ex.Message); }
        }
        string PrepSequenceDump() => "PREP_SEQUENCE updates=" + prepSequence.Updates + " active=" + prepTrials.Count + " " + prepSequenceLast + "\n";
    }
}
