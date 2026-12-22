using System;
using System.Collections.Generic;
using System.Linq;
using Kitchen;
using KitchenData;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        sealed class LivePrepChoice
        {
            internal Entity Group;
            internal string Variant;
            internal float[] State;
            internal int Action;
            internal int Day, Pause;
        }
        readonly Dictionary<int, LivePrepChoice> livePrepChoices = new Dictionary<int, LivePrepChoice>();

        float[] LiveKitchenState()
        {
            int capacity = 0, occupied = 0, prepped = 0, cooked = 0, stock = 0;
            float risk = 0;
            var orders = ServiceMeals();
            foreach (var a in Appls.Where(a => a.HasHolder && !a.IsTable))
            {
                bool hob = HobSpeed(a) > 0;
                var item = HeldBy(a.E);
                if (hob) { capacity++; if (item != Entity.Null) occupied++; }
                if (item == Entity.Null) continue;
                int id = ItemId(item);
                if (!hob && id == MeatDecision.Raw) prepped++;
                if (hob && MeatDecision.Steak(id))
                {
                    cooked++;
                    if (GameData.Main.ProcessesView.GetRelevantProcess(id, a.Id, out var process)
                        && process.IsBad && EntityManager.HasComponent<CItemUndergoingProcess>(item))
                        risk = Math.Max(risk, EntityManager.GetComponentData<CItemUndergoingProcess>(item).Progress);
                }
                if (!hob && orders.Any(o => MealMatches(o, item))) stock++;
            }
            return LiveKitchenPolicy.State(orders.Count, occupied, capacity, prepped, cooked, risk, stock);
        }

        string LivePrepVariant(List<Order> orders, List<int> same)
        {
            // Stable ordinal variant IDs stand in for simulation recipe variant indices.
            var variants = same.Select(i => MealVariant(orders[i])).Distinct().OrderBy(v => v, StringComparer.Ordinal).ToList();
            var requests = same.Select(i => variants.IndexOf(MealVariant(orders[i]))).ToList();
            int mask;
            var choices = LiveKitchenPolicy.Production(requests, out mask);
            var state = LiveKitchenState();
            int action = LiveChoose(3, state, mask);
            string variant = variants[choices[action]];
            livePrepChoices[cur.Index] = new LivePrepChoice { Group = orders[same[0]].Group, Variant = variant,
                State = state, Action = action, Day = routeDay, Pause = routePause };
            return variant;
        }

        int hobExplorationDecisions;
        bool hobLastExplored, hobExplorationLoaded;
        void AdvanceHobExploration()
        {
            string path = HobPath + ".exploration";
            if (!hobExplorationLoaded)
            {
                hobExplorationLoaded = true;
                try
                {
                    int saved;
                    if (System.IO.File.Exists(path) && int.TryParse(System.IO.File.ReadAllText(path), out saved) && saved >= 0)
                        hobExplorationDecisions = saved;
                }
                catch (Exception ex) { Log("HOBS exploration load failed: " + ex.Message); }
            }
            hobExplorationDecisions++;
            try
            {
                System.IO.Directory.CreateDirectory(Dump.Dir);
                string temp = path + ".tmp";
                System.IO.File.WriteAllText(temp, hobExplorationDecisions.ToString());
                if (System.IO.File.Exists(path)) System.IO.File.Replace(temp, path, null);
                else System.IO.File.Move(temp, path);
            }
            catch (Exception ex) { Log("HOBS exploration save failed: " + ex.Message); }
        }
        string HobComparison(List<(HobBatch batch, bool safe, float cost)> candidates, HobBatch chosen)
        {
            var feasible = candidates.Where(c => c.safe && c.batch.Orders[0].Group == chosen.Orders[0].Group).ToList();
            string Comparison(bool parallel)
            {
                var plans = feasible.Where(c => c.batch.Parallel == parallel).ToList();
                string name = parallel ? "Parallel" : "Serial";
                return " best" + name + "=" + (plans.Count == 0 ? "none-safe" : plans.Min(c => c.cost).ToString("F2"))
                    + " physical" + name + "=" + (plans.Count == 0 ? "none-safe" : plans.Min(c => c.batch.PredictedCost).ToString("F2"));
            }
            return Comparison(false) + Comparison(true) + " explorationDecision=" + hobExplorationDecisions;
        }
        HobBatch LiveHobProduction(HobBatch fallback,
            List<(HobBatch batch, bool safe, float cost)> candidates, List<Order> requested)
        {
            var group = fallback.Orders[0].Group;
            // Production can compare only genuinely close, feasible service plans.
            // Enumerating proposals never generates a learning reward.
            var close = candidates.Where(c => c.safe && c.batch.Orders.All(o => o.Group == group)
                && HobOutcomeModel.Close(fallback.RankedCost, c.cost)).ToList();
            // A learned failure penalty must not permanently exclude every other
            // execution mode. Occasionally retry analytically safe plans that are
            // close by physical time, even when their learned residual is stale.
            var feasible = candidates.Where(c => c.safe && c.batch.Orders.All(o => o.Group == group)).ToList();
            if (feasible.Count > 1) AdvanceHobExploration();
            if (feasible.Count > 1 && hobExplorationDecisions % 16 == 0)
            {
                float physicalBest = feasible.Min(c => c.batch.PredictedCost);
                var probes = feasible.Where(c => HobOutcomeModel.Close(physicalBest, c.batch.PredictedCost))
                    .OrderBy(c => c.batch.PredictedCost).ToList();
                hobLastExplored = true;
                var explored = probes[(hobExplorationDecisions / 16 - 1) % probes.Count].batch;
                Log("HOBS bounded exploration best=" + fallback.RankedCost.ToString("F2")
                    + " selected=" + explored.RankedCost.ToString("F2")
                    + " physical=" + explored.PredictedCost.ToString("F2"));
                return explored;
            }
            var valid = close.GroupBy(c => c.batch.Targets[0])
                .ToDictionary(g => g.Key, g => g.OrderBy(c => c.cost).First().batch);
            if (valid.Count < 2) return fallback;
            var variants = requested.Where(o => o.Group == group).Select(o =>
                o.Comps == null ? 0 : o.Comps.FirstOrDefault(MeatDecision.Steak)).Where(valid.ContainsKey).ToList();
            if (variants.Distinct().Count() < 2) return fallback;
            int mask;
            var choices = LiveKitchenPolicy.Production(variants, out mask);
            var state = LiveKitchenState();
            int action = LiveChoose(3, state, mask);
            var selected = valid[choices[action]];
            selected.LiveProductionState = state;
            selected.LiveProductionAction = action;
            selected.LiveProductionTarget = selected.Targets[0];
            selected.LiveProductionGroup = group;
            Log("HOBS live production action=" + action + " first=" + selected.Targets[0] + " mask=" + mask);
            return selected;
        }

        void CreditLivePrep(Order order)
        {
            if (cur == null || !livePrepChoices.TryGetValue(cur.Index, out var choice)) return;
            livePrepChoices.Remove(cur.Index);
            if (LiveLearningActive && choice.Day == routeDay && choice.Pause == routePause
                && choice.Group == order.Group && choice.Variant == MealVariant(order))
                LiveCredit(3, choice.State, choice.Action);
        }
    }
}
