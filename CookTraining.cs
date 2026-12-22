using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        readonly TrainingNet cookTraining = new TrainingNet();
        string lastCookEvent = "";
        float lastCookTime = -10f;
        sealed class CookTurn
        {
            public float[] State;
            public int Action, Mask;
            public float Walking;
            public Entity Pass;
        }
        readonly Dictionary<string, float> cookRetryAfter = new Dictionary<string, float>();
        readonly Dictionary<int, CookTurn> cookTurns = new Dictionary<int, CookTurn>();

        void ResetCookTrainingDay()
        {
            cookTurns.Clear(); cookRetryAfter.Clear(); lastCookEvent = ""; lastCookTime = -10f;
        }

        // All candidates have already passed the same reachability, reservation,
        // empty-holder and waiter-access checks as the original production pass.
        Appl ChooseCookPass(List<Appl> candidates, Order order, int openOrders, out CookTurn turn, bool stock = false)
        {
            turn = null;
            if (candidates.Count == 0) return null;
            var routes = candidates.Select(a => new { Target = a, Steps = CookWalkSteps(a), Service = CookServiceSteps(a, order.TablePos, stock) })
                .Select(a => new { a.Target, a.Steps, a.Service.Waiter, a.Service.Table })
                .Where(a => a.Steps >= 0 && a.Waiter >= 0 && a.Table >= 0)
                .Select(a => new { a.Target, a.Steps, a.Waiter, a.Table, Cost = RouteCost(a.Target, a.Steps, a.Waiter + a.Table) })
                .OrderBy(a => a.Cost).ToList();
            if (routes.Count == 0) return null;
            if (!historyDay) return routes[0].Target;
            // The production policy may explore only equivalent walking choices.
            // Route learning remains the authority over genuinely longer trips.
            var eligible = routes.Where(a => a.Cost <= routes[0].Cost + .25f).ToList();
            var choices = new[] {
                eligible.OrderBy(a => a.Steps).First().Target,
                eligible.OrderBy(a => a.Waiter).First().Target,
                eligible.OrderBy(a => a.Table).First().Target,
                eligible.OrderBy(a => Appls.Count(b => b.HasHolder && b.HeldId != 0 && (a.Target.Pos - b.Pos).sqrMagnitude < 5)).First().Target
            };
            int mask = 0;
            for (int i = 0; i < choices.Length; i++)
                if (!choices.Take(i).Any(a => a.E == choices[i].E)) mask |= 1 << i;
            var nearest = routes.First(a => a.Target.E == choices[0].E);
            var state = new[] { Math.Min(1f, openOrders / 8f), Math.Min(1f, candidates.Count(a => HeldBy(a.E) == Entity.Null) / 8f),
                Math.Min(1f, nearest.Steps / 15f), Math.Min(1f, nearest.Waiter / 15f),
                Math.Min(1f, nearest.Table / 15f) };
            int action = cookTraining.Choose(state, mask, dutyRandom.NextDouble(), dutyRandom.NextDouble());
            turn = new CookTurn { State = state, Action = action, Mask = mask, Pass = choices[action].E };
            cookTurns[cur.Index] = turn;
            return choices[action];
        }

        Entity ChooseCookStockPass(Entity original, out CookTurn turn)
        {
            turn = null;
            var originalAppl = AppOf(original);
            if (originalAppl == null || !IsStash(originalAppl) || cfg.AllOutputCells.Contains(Nav.Cell(originalAppl.Pos))) return original;
            bool marked = cfg.Stash.Contains(Nav.Cell(originalAppl.Pos));
            var candidates = Appls.Where(a => IsStash(a) && HeldBy(a.E) == Entity.Null
                && !Reserved.Contains(a.E) && !ServerBuffet(a) && !IsReturnCounter(a)
                && !cfg.AllOutputCells.Contains(Nav.Cell(a.Pos))
                && cfg.Stash.Contains(Nav.Cell(a.Pos)) == marked && Reachable(a)
                && (!ServerOnDuty() || WaiterCanReach(a))
                && !ClaimedByOther(MealStockClaim(a.E))).ToList();
            if (!candidates.Any(a => a.E == original)) return original;
            // With no order the table objective duplicates near-cook and is masked.
            var chosen = ChooseCookPass(candidates, new Order { TablePos = MyPos }, 0, out turn, stock: true);
            return chosen == null ? original : chosen.E;
        }

        void FinishCookPass(CookTurn turn, bool success)
        {
            if (turn == null || cur == null || !cookTurns.Remove(cur.Index)) return;
            if ((turn.Mask & (turn.Mask-1)) != 0)
            {
                LiveCredit(0, turn.State, turn.Action);
                cookTraining.LearnChoice(cur.Index, turn.State, turn.Action, CookPolicy.Outcome(success, turn.Walking));
            }
            CookEvent(turn.State, turn.Action, success ? "handed_off" : "cook_failed", success ? 8 : -6);
        }

        void CookEvent(float[] state, int action, string kind, int points)
        {
            cookTraining.ShowEvent(state, action, points);
            lastCookEvent = kind; lastCookTime = UnityEngine.Time.unscaledTime;
            if (cookTraining.Events % 20 == 0) SaveTraining(false);
        }

        void ObserveCookWork(string kind, int bot, int amount)
        {
            if (!historyDay || cur == null || cur.Role != BotRole.Cook || amount == 0) return;
            int points;
            switch (kind)
            {
                case "made": points = 5; break;
                case "processed": case "prepared": case "cooked": points = 2; break;
                case "burned": case "wasted": case "cook_failed": points = -6; break;
                default: return;
            }
            if (cookTurns.TryGetValue(bot, out var turn))
            {
                // Intermediate production is visible, but placement is rewarded
                // only after its actual handoff result is known.
                CookEvent(turn.State, turn.Action, kind, points * amount);
                if (points * amount < 0 && (turn.Mask & (turn.Mask-1)) != 0)
                    cookTraining.LearnChoice(bot, turn.State, turn.Action, -.6f);
            }
            else
            {
                // Legacy recipe paths provide observations without inventing
                // a pass-placement action that this network never selected.
                CookEvent(cookTraining.Inputs, cookTraining.Action, kind, points * amount);
            }
        }
    }
}
