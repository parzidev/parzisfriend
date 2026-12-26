using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kitchen;
using KitchenData;
using Unity.Entities;

namespace ChefBot
{
    // An idle cook plates the meals the next group will most likely order. What is likely is
    // learned from this restaurant's own orders, so it follows every menu.
    public partial class ChefBotSystem
    {
        const int PlateItem = 793377380, SteakMeal = -1034349623;
        readonly OrderRounds<Entity> demandSeen = new OrderRounds<Entity>();
        readonly HashSet<Entity> reserveMeals = new HashSet<Entity>();
        DemandForecast demand, later; string demandRoot;
        float demandAt; int reserveMade, reserveUsed;
        string DemandPath => Path.Combine(TrainingRoot, "meal-demand-v1.tsv");

        string LaterPath => Path.Combine(TrainingRoot, "meal-demand-later-v1.tsv");
        // What tables order after their first course, learned apart: it says what to plate while they still eat.
        DemandForecast Later() { Demand(); return later; }
        DemandForecast Demand()
        {
            if (demand != null && demandRoot == TrainingRoot) return demand;
            demandRoot = TrainingRoot;
            try { demand = DemandForecast.Load(DemandPath); }
            catch (Exception ex) { demand = new DemandForecast(); Log("RESERVE demand unavailable: " + ex.Message); }
            try { later = DemandForecast.Load(LaterPath); }
            catch (Exception ex) { later = new DemandForecast(); Log("RESERVE later demand unavailable: " + ex.Message); }
            return demand;
        }
        // A plain steak plate can still take a side or sauce, so all its orders share one base.
        static Order ReserveBase(Order o)
        {
            var comps = (o.Comps ?? new List<int>()).Where(x => x != 0).OrderBy(x => x).ToList();
            if (o.ItemId != SteakMeal)
                return new Order { ItemId = o.ItemId, ExtraId = o.ExtraId, Comps = comps, Sides = (o.Sides ?? new List<int>()).Where(x => x != 0).OrderBy(x => x).ToList() };
            return new Order { ItemId = o.ItemId, Comps = comps.Where(x => x == PlateItem || MeatDecision.Steak(x)).ToList(), Sides = new List<int>() };
        }
        static string ReserveKey(Order o) => o.ItemId + ":" + o.ExtraId + ":" + string.Join(",", o.Comps) + ":" + string.Join(",", o.Sides);
        static bool ReserveOrder(string key, out Order order)
        {
            order = default(Order); var c = key.Split(':');
            if (c.Length != 4 || !int.TryParse(c[0], out int item) || !int.TryParse(c[1], out int extra)) return false;
            List<int> Ids(string s) => s.Split(',').Where(x => x.Length > 0).Select(x => int.TryParse(x, out int id) ? id : 0).ToList();
            order = new Order { ItemId = item, ExtraId = extra, Comps = Ids(c[2]), Sides = Ids(c[3]) };
            return !order.Comps.Contains(0) && !order.Sides.Contains(0);
        }
        void ObserveDemand()
        {
            if (!historyDay || Now < demandAt) return;
            demandAt = Now + 1f;
            var tables = OpenMeals().GroupBy(o => o.Group).ToList(); var fresh = demandSeen.Fresh(tables.Select(g => g.Key));
            foreach (var group in tables)
            {
                if (!fresh.Contains(group.Key)) continue;
                var orders = group.ToList(); var spare = new List<Entity>(reserveMeals.Where(e => EntityManager.Exists(e)));
                int hits = 0;
                foreach (var o in orders)
                {
                    var basis = ReserveBase(o); var hit = spare.FirstOrDefault(e => MealMatches(basis, e) || MealMatches(o, e));
                    if (hit == Entity.Null) continue;
                    spare.Remove(hit); reserveMeals.Remove(hit); hits++;
                }
                reserveUsed += hits;
                Demand().Observe(orders.Select(o => ReserveKey(ReserveBase(o))), MenuItems());
                if (demandSeen.Course(group.Key) == 1) Later().Started(orders.Count); else Later().Observe(orders.Select(o => ReserveKey(ReserveBase(o))), MenuItems());
                SaveDemand();   // kept too when the day is left unfinished
                Log("RESERVE group size=" + orders.Count + " ready=" + hits + " spare=" + spare.Count + " seen=" + Demand().Guests.ToString("F1"));
            }
        }
        // room: seconds until something else needs the cook. With orders open only a plate that fits into it is made ahead.
        IEnumerable<int> MealReserve(float room = float.PositiveInfinity)
        {
            R = false;
            if (!historyDay || cur == null || cur.Role != BotRole.Cook || cur.Spec.Make.Count != 0 || cfg.Make.Count != 0
                || MyHeld() != Entity.Null || hobBatches.ContainsKey(cur.Index) || !ServerOnDuty()) yield break;
            Snapshot();
            var passes = Appls.Where(a => IsServiceCounter(a) && !IsReturnCounter(a) && Reachable(a) && WaiterCanReach(a)).ToList();
            var free = passes.Where(a => HeldBy(a.E) == Entity.Null && !Reserved.Contains(a.E) && !ClaimedByOther(MealStockClaim(a.E))).ToList();
            // Two passes always stay open for orders that nobody predicted.
            if (free.Count <= 2) yield break;
            var supply = HobSupply(); var orders = OpenMeals();
            if (float.IsInfinity(room) && MealTimingPolicy.Ready(orders, supply, MealMatches) < orders.Count) yield break;
            foreach (var o in orders) { var used = supply.FirstOrDefault(e => MealMatches(o, e)); if (used != Entity.Null) supply.Remove(used); }

            var menu = MenuItems(); var ready = new Dictionary<string, int>(); var possible = new List<string>(); int waiting = 0;
            foreach (var key in Demand().Variants.Concat(Later().Variants).Distinct().ToList())
            {
                if (!ReserveOrder(key, out var o) || NoPlating(o) || !menu.Contains(o.ItemId) || o.ItemId == TacoPrep.Individual || FrozenRecipe.IsFrozen(o.ItemId)
                    || !OwnsAutomaticMeal(o.ItemId) || (cookRetryAfter.TryGetValue("reserve:" + key, out float retry) && Now < retry)) continue;
                int have = 0;
                while (true) { var e = supply.FirstOrDefault(x => MealMatches(o, x)); if (e == Entity.Null) break; supply.Remove(e); have++; }
                ready[key] = have; waiting += have; possible.Add(key);
            }
            if (waiting >= passes.Count - 2) yield break;
            int eating = demandSeen.OnFirst.Where(g => EntityManager.Exists(g)).Sum(g => TablePartySize(g));
            string pick = Later().NextLater(possible, ready, eating, .4) ?? Demand().Next(possible, ready, .3);
            if (pick == null || !ReserveOrder(pick, out var order)) yield break;
            string claim = "reserve:" + pick, automatic = AutomaticMealClaim(order.ItemId);
            if (ClaimedByOther(claim) || ClaimedByOther(automatic)) yield break;
            // Hide plates that are already promised, so the plan really adds one.
            var hidden = new List<Entity>();
            Node root;
            foreach (var a in Appls)
                if (a.HasHolder && !a.IsProvider && ItemId(HeldBy(a.E)) == order.ItemId && Reserved.Add(a.E)) hidden.Add(a.E);
            try { root = PlanOrder(order); } finally { foreach (var e in hidden) Reserved.Remove(e); }
            if (root == null) { cookRetryAfter[claim] = Now + 20f; yield break; }
            float standingBy = 0; JobHands(root, ref standingBy); if (standingBy > IdleWait) yield break;   // its pot is still cooking
            float work = JobHands(root, ref standingBy) + JobWalk; if (work > room + 2) yield break;
            foreach (var step in SaveFood(work, root)) yield return step;
            if (R) yield break;
            if (Closure(root).Contains(PlateItem) && Appls.Where(a => a.IsProvider && a.Prov.ProvidedItem == PlateItem).Sum(a => LiveProviderCount(a.E)) < 4) yield break;
            var pass = free.OrderBy(a => (a.Pos - MyPos).sqrMagnitude).First();
            Claim(claim); Claim(automatic); Claim(MealStockClaim(pass.E)); Reserved.Add(pass.E);
            bool made = false;
            try
            {
                Status = "Preparing a likely order";
                Log("RESERVE start " + pick + " ready=" + ready[pick] + " chance=" + Demand().AtLeast(pick, ready[pick] + 1).ToString("F2")
                    + " later=" + Later().Later(pick, ready[pick] + 1, eating).ToString("F2") + " eating=" + eating + " work=" + work.ToString("F0") + "s");
                foreach (var step in ExecHand(root, 0)) yield return step;
                var meal = MyHeld();
                if (R && meal == Entity.Null) made = Track(HeldBy(pass.E), order);
                else if (R && MealMatches(order, meal))
                {
                    foreach (var step in CookGo(pass.E)) yield return step;
                    if (R && MyHeld() == meal && HeldBy(pass.E) == Entity.Null) foreach (var step in Grab(pass.E)) yield return step;
                    made = MyHeld() == Entity.Null && Track(HeldBy(pass.E), order);
                }
                if (made) RecordServiceWork("made", HeldBy(pass.E), pass.E);
                R = true;
            }
            finally
            {
                Log("RESERVE " + (made ? "ready" : "failed") + " " + pick);
                if (!made) cookRetryAfter[claim] = Now + 10f;
                Reserved.Clear(); Release(claim); Release(automatic); Release(MealStockClaim(pass.E));
            }
        }
        bool Track(Entity meal, Order order)
        {
            if (meal == Entity.Null || !MealMatches(order, meal)) return false;
            reserveMeals.Add(meal); reserveMade++; return true;
        }
        void FinishReserveDay(bool won)
        {
            LiveLog("RESERVE day won=" + won + " made=" + reserveMade + " used=" + reserveUsed);
            SaveDemand(); ResetReserveDay();
        }
        void SaveDemand()
        {
            if (!LearningSwitch.On) return;
            try { Directory.CreateDirectory(TrainingRoot); Demand().Save(DemandPath); Later().Save(LaterPath); }
            catch (Exception ex) { LiveLog("RESERVE demand not saved: " + ex.Message); }
        }
        void ResetReserveDay() { demandSeen.Clear(); reserveMeals.Clear(); reserveMade = reserveUsed = 0; demandAt = 0; }
        string ReserveDump() => "RESERVE made=" + reserveMade + " used=" + reserveUsed + " group=" + Demand().GroupSize.ToString("F1") + " "
            + string.Join(" ", Demand().Variants.Select(v => v + "=" + Demand().Share(v).ToString("F2"))) + "\n";
    }
}
