using System;
using System.Collections.Generic;
using System.Linq;
using Kitchen;
using KitchenData;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        // Within one picture nobody moves: the same walk is measured once, however many plans ask for it.
        readonly Dictionary<Entity, int> stepsNow = new Dictionary<Entity, int>(); int stepsFrame = -1, stepsBot = -1; Vector3 stepsFrom;
        int CookWalkSteps(Appl target)
        {
            if (target == null) return -1;
            int frame = UnityEngine.Time.frameCount, bot = cur == null ? -1 : cur.Index; var here = MyPos;
            if (frame != stepsFrame || bot != stepsBot || here != stepsFrom) { stepsNow.Clear(); stepsFrame = frame; stepsBot = bot; stepsFrom = here; }
            if (!stepsNow.TryGetValue(target.E, out int steps)) stepsNow[target.E] = steps = MeasureCookSteps(target);
            return steps;
        }
        int MeasureCookSteps(Appl target)
        {
            if (target == null || !HasInteractionPosition(target.E)) return -1;
            var path = GoPath(new HashSet<Vector2Int>(nav.StandingCells(target.Pos)));
            if (path == null) path = GoPath(new HashSet<Vector2Int>(nav.StandingCells(target.Pos, filtered: false)));
            return path == null ? -1 : path.Count;
        }

        sealed class CookServiceLeg
        {
            public int Waiter, Table;
        }

        CookServiceLeg CookServiceSteps(Appl pass, Vector3 table, bool stock)
        {
            CookServiceLeg best = null;
            var passGoals = new HashSet<Vector2Int>(nav.StandingCells(pass.Pos));
            var tableGoals = stock ? null : new HashSet<Vector2Int>(nav.StandingCells(table));
            foreach (var waiter in agents.Where(a => !a.RemoveMe && a.Role == BotRole.Server && HasInteractionPosition(a.Me)))
            {
                var start = PosOf(waiter.Me);
                var approach = nav.ServicePath(start, passGoals, false);
                if (approach == null) continue;
                var arrival = approach.Count == 0 ? start : approach[approach.Count - 1];
                var onward = stock ? null : nav.ServicePath(arrival, tableGoals, false);
                if (!stock && onward == null) continue;
                var leg = new CookServiceLeg { Waiter = approach.Count, Table = onward == null ? 0 : onward.Count };
                if (best == null || leg.Waiter + leg.Table < best.Waiter + best.Table) best = leg;
            }
            return best ?? new CookServiceLeg { Waiter = ServerOnDuty() ? -1 : 0, Table = 0 };
        }

        int CookOnwardSteps(Appl pass, Vector3 table, bool stock = false)
        {
            var leg = CookServiceSteps(pass, table, stock);
            return leg.Waiter < 0 ? -1 : leg.Waiter + leg.Table;
        }

        float CookPickupCost(Appl target)
        {
            int steps = CookWalkSteps(target);
            return steps < 0 ? float.PositiveInfinity : RouteCost(target, steps, 0);
        }

        bool CookStockClaimed(Appl a) => ClaimedByOther(MealStockClaim(a.E))
            || (HeldBy(a.E) != Entity.Null && ClaimedByOther(MealStockClaim(HeldBy(a.E))));

        bool CookPickupAvailable(Appl a, bool chosen = false) => a != null && !OnFire(a.E)
            && (chosen || !Reserved.Contains(a.E)) && !RecoveryBusy(a.E)
            && (HeldBy(a.E) == Entity.Null || !RecoveryBusy(HeldBy(a.E)))
            && !CookStockClaimed(a) && !IsReturnCounter(a) && !ServerBuffet(a)
            && !a.HasStorage && !a.IsConveyor && Reachable(a);

        IEnumerable<Appl> CookPickupAlternatives(Appl chosen)
        {
            // This supplies route comparisons, never changes the caller's planned source.
            if (MyHeld() != Entity.Null || !CookPickupAvailable(chosen, true))
                return Enumerable.Empty<Appl>();
            if (chosen.IsProvider && chosen.Prov.ProvidedItem != 0
                && chosen.Prov.ProvidedComponents.IsNonGroup && Stocked(chosen.Prov))
                return Appls.Where(a => CookPickupAvailable(a) && a.IsProvider
                    && a.Prov.ProvidedItem == chosen.Prov.ProvidedItem
                    && a.Prov.ProvidedComponents.IsNonGroup && Stocked(a.Prov)
                    && a.Prov.DirectInsertionOnly == chosen.Prov.DirectInsertionOnly);
            var item = HeldBy(chosen.E);
            if (ItemId(item) == 0 || chosen.IsTable || chosen.IsBin || chosen.IsSink
                || (chosen.IsProvider && chosen.Id != -1609758240) || !LooseOk(chosen)
                || EntityManager.HasComponent<CItemUndergoingProcess>(item))
                return Enumerable.Empty<Appl>();
            var contents = FrozenComponents(item);
            int id = ItemId(item);
            return Appls.Where(a => CookPickupAvailable(a) && !a.IsTable && !a.IsBin && !a.IsSink
                && (!a.IsProvider || a.Id == -1609758240) && LooseOk(a)
                && ItemId(HeldBy(a.E)) == id
                && !EntityManager.HasComponent<CItemUndergoingProcess>(HeldBy(a.E))
                && FrozenRecipe.Same(FrozenComponents(HeldBy(a.E)), contents));
        }

        IEnumerable<Appl> CookWorkstationAlternatives(Appl chosen)
        {
            int source = ItemId(MyHeld());
            if (source == 0 || chosen.Def == null || HeldBy(chosen.E) != Entity.Null
                || !GameData.Main.ProcessesView.GetRelevantProcess(source, chosen.Id, out var process)
                || process.IsBad) return Enumerable.Empty<Appl>();
            // Compare the same recipe operation and appliance mode only.
            return Appls.Where(a => !OnFire(a.E) && a.HasHolder && a.Def != null && !a.IsTable && !a.IsBin
                && (!a.IsProvider || a.Id == -1609758240) && HeldBy(a.E) == Entity.Null
                && !Reserved.Contains(a.E) && !IsReturnCounter(a) && !ServerBuffet(a)
                && !ClaimedByOther(MealStockClaim(a.E))
                && GameData.Main.ProcessesView.GetRelevantProcess(source, a.Id, out var pair)
                && !pair.IsBad && pair.Process == process.Process && pair.IsAutomatic == process.IsAutomatic
                && a.Name.Contains("Oven") == chosen.Name.Contains("Oven")
                && a.Name.Contains("Mixer") == chosen.Name.Contains("Mixer")
                && a.Name.Contains("Weak") == chosen.Name.Contains("Weak"));
        }

        IEnumerable<int> CookGo(Entity target, int nextSteps = 0, System.Func<IEnumerable<Appl>> alternatives = null, System.Func<Appl, int> onward = null)
        {
            var appliance = AppOf(target);
            if (cur == null || cur.Role != BotRole.Cook || appliance == null)
            {
                foreach (var step in Go(target)) yield return step;
                yield break;
            }
            int steps = CookWalkSteps(appliance);
            if (steps >= 0)
            {
                if (onward != null) nextSteps = onward(appliance);
                var options = alternatives != null ? alternatives() : MyHeld() == Entity.Null
                    ? CookPickupAlternatives(appliance) : CookWorkstationAlternatives(appliance);
                var other = options.Where(a => a.E != appliance.E)
                    .Select(a => new { Target = a, Steps = CookWalkSteps(a), Next = onward == null ? 0 : onward(a) })
                    .Where(a => a.Steps >= 0 && a.Next >= 0)
                    .OrderBy(a => RouteCost(a.Target, a.Steps, a.Next)).FirstOrDefault();
                if (other != null && nextSteps >= 0)
                    NoteRouteAlternative(appliance, steps, nextSteps, other.Target, other.Steps, other.Next);
            }
            var turn = steps < 0 ? null : BeginRoute(appliance, steps, nextSteps);
            float started = Now;
            foreach (var step in Go(target)) yield return step;
            EndRoute(turn, R);
            if (cookTurns.TryGetValue(cur.Index, out var placement) && placement.Pass == target)
                placement.Walking += Now - started;
        }
    }
}
