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
        sealed class AssemblyRoute
        {
            public string Key;
            public Appl Target;
            public Entity Item;
            public bool PlateFirst, Provider, Hot;
            public float Prediction;
        }
        bool AssemblyHandled(Node n) => cur != null && platingJobs.TryGetValue(cur.Index, out var j)
            && j.Root == n && j.AssemblyAction != null && j.AssemblyAction != "normal";
        bool AssemblyLive(PlatingJob j) => !j.Invalid && j.Day == routeDay && j.Pause == routePause
            && !Time.IsPaused && j.Layout == RouteLayout() && MealStillOpen(j.Order);
        bool AssemblySurface(Appl a, PlatingJob j) => a != null && !OnFire(a.E) && a.HasHolder && !a.IsProvider && !a.IsTable
            && !ServerBuffet(a) && !IsReturnCounter(a) && !PlatingBlocked(a.E) && Reachable(a)
            && (!Reserved.Contains(a.E) || a.E == j.Pass || j.Root.Parts.Any(p => p.Kind == NK.Pickup && p.Holder == a.E));
        bool AssemblyExact(PlatingJob j, Entity item) => MealMatches(j.Order, item);
        IEnumerable<int> TryDirectAssembly(Node n, int depth)
        {
            if (cur == null || !platingJobs.TryGetValue(cur.Index, out var job) || job.Root != n || job.Chosen
                || job.AssemblyAction != null || MyHeld() != Entity.Null || n.Parts.Count != 2
                || n.Parts[0].Item != 793377380 || !PlatingSupported(n.Parts[1])
                || hobBatches.ContainsKey(cur.Index)) yield break;
            Snapshot();
            var basePart = n.Parts[0]; var food = n.Parts[1];
            var fallback = Appls.Where(a => AssemblySurface(a, job) && IsStash(a) && HeldBy(a.E) == Entity.Null)
                .OrderBy(a => CookWalkSteps(a)).FirstOrDefault();
            // Every speculative merge has a reserved ordinary assembly surface available.
            if (fallback == null) yield break;
            if (food.Kind == NK.Process && food.Process == MeatDecision.CookProcess && MeatDecision.Steak(food.Item)
                && PlainHobOrder(job.Order, food.Item))
            {
                job.AssemblyAction = "fresh-plate-to-hob";
                job.Chosen = true; job.Counter = fallback.E;
                job.Started = job.AssemblyStarted = Now;
                job.Context = "fresh-assembly-v1:" + RouteLayout() + "|" + MealVariant(job.Order) + "|" + PlatingRecipe(n);
                job.Choice = job.AssemblyAction;
                job.Day = routeDay; job.Pause = routePause; job.Layout = RouteLayout();
                job.FreshProcess = food; job.FreshFallback = fallback;
                bool reserved = Reserved.Contains(fallback.E);
                Reserved.Add(fallback.E);
                try
                {
                    foreach (var step in ExecHand(food, depth + 1)) yield return step;
                    if (AssemblyExact(job, MyHeld())) { R = true; yield break; }
                    if (!R || !AssemblyLive(job)) yield break;
                    job.AssemblyFailed = true;
                    // Reuse the cooked portion. Never execute its raw recipe a second time.
                    if (ItemId(MyHeld()) != food.Item) { R = false; yield break; }
                    if (HeldIdOf(fallback.E) == basePart.Item)
                    {
                        foreach (var step in PutOn(fallback.E)) yield return step;
                        if (MyHeld() == Entity.Null && AssemblyExact(job, HeldBy(fallback.E)))
                            foreach (var step in TakeFrom(fallback.E, n.Item)) yield return step;
                        R = AssemblyExact(job, MyHeld());
                    }
                    else
                        foreach (var step in AssemblyFallback(n, job, fallback, depth)) yield return step;
                }
                finally
                {
                    job.FreshProcess = null; job.FreshFallback = null;
                    if (!reserved) Reserved.Remove(fallback.E);
                }
                yield break;
            }
            var normalFrom = MyPos;
            float normal = PlatingIngredient(basePart, ref normalFrom) + PlatingLeg(ref normalFrom, fallback)
                + PlatingIngredient(food, ref normalFrom) + PlatingLeg(ref normalFrom, fallback)
                + PlatingLeg(ref normalFrom, AppOf(job.Pass));
            var routes = new List<AssemblyRoute> { new AssemblyRoute { Key = "normal", Target = fallback, Prediction = normal * .3f } };
            if (food.Kind == NK.Pickup)
            {
                var surface = AppOf(food.Holder); var item = HeldBy(food.Holder);
                // A plate detour must never leave a cooking portion unattended.
                if (AssemblySurface(surface, job) && ItemId(item) == food.Item
                    && !ClaimedByOther(MealStockClaim(item)))
                {
                    var from = MyPos;
                    float steps = PlatingIngredient(basePart, ref from) + PlatingLeg(ref from, surface)
                        + PlatingLeg(ref from, AppOf(job.Pass));
                    bool hot = EntityManager.HasComponent<CItemUndergoingProcess>(item);
                    var approachFrom = MyPos;
                    float approach = PlatingIngredient(basePart, ref approachFrom) + PlatingLeg(ref approachFrom, surface);
                    bool othersSafe = Appls.Where(a => a.E != surface.E && HeldBy(a.E) != Entity.Null
                        && EntityManager.HasComponent<CItemUndergoingProcess>(HeldBy(a.E)) && HobSpeed(a) > 0)
                        .All(a => {
                            var back = AppOf(job.Pass).Pos;
                            return AssemblyWindow(a) > steps * .4f + 2f + HobLeg(ref back, a);
                        });
                    if (othersSafe && (!hot || AssemblyWindow(surface) > approach * .4f + 1f))
                    routes.Add(new AssemblyRoute { Hot = hot, Key = "plate-to-food@" + PlatingCell(surface), Target = surface,
                        Item = item, PlateFirst = true, Prediction = steps * .3f });
                }
            }
            foreach (var a in Appls)
            {
                bool provider = a.IsProvider && a.Prov.ProvidedItem == basePart.Item && a.Prov.Available > 0
                    && !PlatingBlocked(a.E) && Reachable(a) && !IsReturnCounter(a);
                bool plate = AssemblySurface(a, job) && HeldIdOf(a.E) == basePart.Item
                    && !ClaimedByOther(MealStockClaim(HeldBy(a.E)));
                if (!provider && !plate) continue;
                var from = MyPos;
                float steps = PlatingIngredient(food, ref from) + PlatingLeg(ref from, a) + PlatingLeg(ref from, AppOf(job.Pass));
                routes.Add(new AssemblyRoute { Key = (provider ? "food-to-provider@" : "food-to-plate@") + PlatingCell(a),
                    Target = a, Item = provider ? Entity.Null : HeldBy(a.E), Provider = provider, Prediction = steps * .3f });
            }
            string raw = RouteLayout() + "|" + MealVariant(job.Order) + "|" + PlatingRecipe(n) + "|pass=" + PlatingCell(AppOf(job.Pass));
            using (var hash = System.Security.Cryptography.SHA256.Create())
                job.AssemblyContext = "assembly-v1:" + BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(raw))).Replace("-", "");
            routes = routes.Where(r => !float.IsInfinity(r.Prediction) && !float.IsNaN(r.Prediction)
                && (!r.Provider || (!plating.Failed(job.AssemblyContext, r.Key)
                    && (SafePrepExplore(job.Order.Group) || plating.Samples(job.AssemblyContext, r.Key) > 0)))).ToList();
            if (routes.Count <= 1) { job.AssemblyContext = null; yield break; }
            var keys = routes.Select(r => r.Key).ToList();
            string selected = plating.Choose(job.AssemblyContext, keys, routes.Select(r => r.Prediction).ToList(), SafePrepExplore(job.Order.Group));
            // A safe plate-to-food route drains existing cooked stock immediately.
            var route = routes.Where(r => r.PlateFirst).OrderBy(r => r.Prediction).FirstOrDefault()
                ?? routes.FirstOrDefault(r => r.Key == selected);
            if (route == null) { job.AssemblyContext = null; yield break; }
            job.AssemblyAction = route.Key; job.AssemblyStarted = Now;
            job.AssemblyAlternatives = string.Join(";", routes.Select(r => r.Key + ":walk=" + r.Prediction.ToString("F2")
                + ":n=" + plating.Samples(job.AssemblyContext, r.Key) + ":estimate=" + plating.Estimate(job.AssemblyContext, r.Key).ToString("F2")));
            job.Day = routeDay; job.Pause = routePause; job.Layout = RouteLayout();
            CaptureServiceDecision("assembly choose=" + route.Key + " alternatives=" + string.Join(";", keys));
            if (route.Key == "normal") yield break; // Existing counter chooser remains responsible for this route.
            job.Chosen = true; job.Started = job.AssemblyStarted; job.Context = job.AssemblyContext; job.Choice = route.Key;
            job.Counter = route.Target.E;
            bool fallbackReserved = Reserved.Contains(fallback.E), targetReserved = Reserved.Contains(route.Target.E);
            Reserved.Add(fallback.E); Reserved.Add(route.Target.E);
            Claim(MealStockClaim(route.Target.E));
            if (route.Item != Entity.Null) Claim(MealStockClaim(route.Item));
            bool merged = false;
            try
            {
                foreach (var step in ExecHand(route.PlateFirst ? basePart : food, depth + 1)) yield return step;
                if (!R || !AssemblyLive(job)) yield break;
                foreach (var step in CookGo(route.Target.E)) yield return step;
                if (!R || !AssemblyLive(job) || PlatingBlocked(route.Target.E)) yield break;
                if (route.Provider)
                {
                    if (!EntityManager.HasComponent<CItemProvider>(route.Target.E)) yield break;
                    var provider = EntityManager.GetComponentData<CItemProvider>(route.Target.E);
                    if (provider.ProvidedItem != basePart.Item || provider.Available <= 0) yield break;
                }
                else if (HeldBy(route.Target.E) != route.Item
                    || HeldIdOf(route.Target.E) != (route.PlateFirst ? food.Item : basePart.Item)) yield break;
                if (ItemId(MyHeld()) != (route.PlateFirst ? basePart.Item : food.Item)) yield break;
                if (route.Hot && AssemblyWindow(route.Target) <= .7f) yield break;
                // One ordinary grab is the trial. No direct ECS mutation or repeated attempts.
                foreach (var step in Grab(route.Target.E)) yield return step;
                if (AssemblyExact(job, MyHeld())) merged = true;
                else if (MyHeld() == Entity.Null && AssemblyExact(job, HeldBy(route.Target.E)))
                {
                    foreach (var step in TakeFrom(route.Target.E, n.Item)) yield return step;
                    merged = AssemblyExact(job, MyHeld());
                }
                job.AssemblyFailed = !merged;
                CaptureServiceDecision("assembly action=" + route.Key + " merged=" + merged);
                if (!merged && AssemblyLive(job))
                    foreach (var step in AssemblyFallback(n, job, fallback, depth)) yield return step;
                R = AssemblyExact(job, MyHeld());
            }
            finally
            {
                if (!merged) job.AssemblyFailed = true;
                if (!fallbackReserved) Reserved.Remove(fallback.E);
                if (!targetReserved) Reserved.Remove(route.Target.E);
                Release(MealStockClaim(route.Target.E));
                if (route.Item != Entity.Null) Release(MealStockClaim(route.Item));
            }
        }
        PlatingJob FreshAssembly(Node process) => cur != null && platingJobs.TryGetValue(cur.Index, out var job)
            && job.FreshProcess == process && AssemblyLive(job) ? job : null;
        // The recipe's original plate source was chosen before we knew which hob was free.
        // Compare the full trip back to the live hob, including clean loose plates.
        Appl NearestHobPlate(Appl hob)
        {
            Appl best = null;
            float shortest = float.PositiveInfinity;
            foreach (var a in Appls)
            {
                if (OnFire(a.E) || a.E == hob.E || a.IsTable || a.IsBin || !EntityManager.Exists(a.E)) continue;
                if (a.IsProvider)
                {
                    if (LiveProviderItem(a.E) != 793377380 || LiveProviderCount(a.E) <= 0) continue;
                }
                else if (!a.HasHolder || HeldIdOf(a.E) != 793377380 || ServerBuffet(a)
                    || ClaimedByOther(MealStockClaim(HeldBy(a.E)))) continue;
                if (PlatingBlocked(a.E) || PlatingBusy(a.E) || IsReturnCounter(a)) continue;
                var from = MyPos;
                float trip = HobLeg(ref from, a) + HobLeg(ref from, hob);
                if (trip < shortest) { shortest = trip; best = a; }
            }
            return best;
        }
        IEnumerable<int> FetchFreshPlate(Node process, Appl hob)
        {
            var job = FreshAssembly(process);
            if (job == null || OnFire(hob.E) || MyHeld() != Entity.Null || hob.NeedsActivation || HobSpeed(hob) <= 0) yield break;
            var plate = NearestHobPlate(hob);
            if (plate == null) { Log("HOBS fresh plate skipped: no accessible plate"); yield break; }
            var from = MyPos;
            float trip = HobLeg(ref from, plate) + HobLeg(ref from, hob);
            float remaining = HobRemaining(hob, process.Item);
            if (!HobPlating.FetchSafe(remaining, trip, HobSpeed(hob), HobStageTolerance(hob, process.Item)))
            {
                Log("HOBS fresh plate skipped: target in " + remaining.ToString("F2")
                    + " trip=" + trip.ToString("F2"));
                yield break;
            }
            if (Appls.Any(a => a.E != hob.E && HobSpeed(a) > 0 && HeldBy(a.E) != Entity.Null
                && EntityManager.HasComponent<CItemUndergoingProcess>(HeldBy(a.E))
                && !FreshPlateReturnSafe(a, hob, Math.Max(trip, remaining) + 1.5f)))
            { Log("HOBS fresh plate skipped: other hob deadline"); yield break; }
            foreach (var step in TakeFrom(plate.E, 793377380)) yield return step;
            if (ItemId(MyHeld()) == 793377380)
                Log("HOBS fresh plate pickup confirmed plate=" + plate.E.Index + " hob=" + hob.E.Index);
            // Return immediately even when the plate provider changed during the detour.
            foreach (var step in CookGo(hob.E)) yield return step;
        }
        bool FreshPlateReturnSafe(Appl other, Appl hob, float occupied)
        {
            var from = HobStand(hob);
            return HobPlating.Covers(AssemblyWindow(other), occupied + HobLeg(ref from, other) + 1.5f);
        }
        // Stay at the hob after a refused interaction. A changed stage, fire or
        // closed order ends retries immediately.
        IEnumerable<int> RetryHobPlate(Appl hob, int target, Order order)
        {
            for (int attempt = 0; HobPlating.RetryMerge(attempt, ItemId(MyHeld()) == 793377380,
                HeldIdOf(hob.E) == target, OnFire(hob.E), MealStillOpen(order)); attempt++)
            {
                if (MealMatches(order, MyHeld()) || MealMatches(order, HeldBy(hob.E))) yield break;
                if (attempt > 0) { body.Grab = false; yield return 0; }
                foreach (var step in Grab(hob.E)) yield return step;
                if (MealMatches(order, MyHeld()) || MealMatches(order, HeldBy(hob.E))) yield break;
            }
        }
        Appl UrgentPlateParking(Appl hob, Appl owned = null)
        {
            return Appls.Where(a => !OnFire(a.E) && a.E != hob.E && a.HasHolder && !a.IsTable
                && !a.IsBin && !IsReturnCounter(a) && Reachable(a) && (!Reserved.Contains(a.E) || (owned != null && a.E == owned.E))
                && !ClaimedByOther(MealStockClaim(a.E)) && !PlatingBlocked(a.E) && !PlatingBusy(a.E)
                && ((!a.IsProvider && IsStash(a) && HobSpeed(a) == 0 && HeldBy(a.E) == Entity.Null)
                    || (a.IsProvider && LiveProviderItem(a.E) == 793377380)))
                .OrderBy(a => { var from = MyPos; return HobLeg(ref from, a) + HobLeg(ref from, hob); })
                .FirstOrDefault();
        }
        IEnumerable<int> MergeFreshPlate(Node process, Appl hob)
        {
            var job = FreshAssembly(process);
            if (job == null || OnFire(hob.E) || ItemId(MyHeld()) != job.Root.Parts[0].Item) yield break;
            bool hot = EntityManager.HasComponent<CItemUndergoingProcess>(HeldBy(hob.E));
            if (HeldIdOf(hob.E) == process.Item && (!hot || AssemblyWindow(hob) > .7f))
            {
                foreach (var step in RetryHobPlate(hob, process.Item, job.Order)) yield return step;
                if (MyHeld() == Entity.Null && AssemblyExact(job, HeldBy(hob.E)))
                    foreach (var step in TakeFrom(hob.E, job.Root.Item)) yield return step;
                if (AssemblyExact(job, MyHeld()))
                {
                    Log("HOBS fresh direct merge confirmed hob=" + hob.E.Index);
                    R = true; yield break;
                }
            }
            // A refused merge leaves the plate in hand; park it before normal food pickup.
            if (ItemId(MyHeld()) == job.Root.Parts[0].Item)
            {
                var park = UrgentPlateParking(hob, job.FreshFallback);
                if (park == null) yield break;
                foreach (var step in PutOn(park.E)) yield return step;
                foreach (var step in CookGo(hob.E)) yield return step;
            }
        }
        float AssemblyWindow(Appl surface)
        {
            var item = HeldBy(surface.E);
            if (item == Entity.Null || !Data.TryGet<Item>(ItemId(item), out var def) || def.DerivedProcesses == null) return -1;
            float speed = HobSpeed(surface);
            if (speed <= 0 || !EntityManager.HasComponent<CItemUndergoingProcess>(item)) return -1;
            var next = def.DerivedProcesses.FirstOrDefault(p => p.Process.ID == MeatDecision.CookProcess);
            if (next.Result == null) return -1;
            return next.Duration * (1 - Mathf.Clamp01(EntityManager.GetComponentData<CItemUndergoingProcess>(item).Progress)) / speed;
        }
        IEnumerable<int> AssemblyFallback(Node n, PlatingJob job, Appl counter, int depth)
        {
            int held = ItemId(MyHeld());
            if ((held != n.Parts[0].Item && held != n.Parts[1].Item) || HeldBy(counter.E) != Entity.Null) { R = false; yield break; }
            foreach (var step in PutOn(counter.E)) yield return step;
            if (!R || !AssemblyLive(job)) yield break;
            foreach (var step in ExecHand(held == n.Parts[0].Item ? n.Parts[1] : n.Parts[0], depth + 1)) yield return step;
            if (!R || !AssemblyLive(job)) yield break;
            foreach (var step in PutOn(counter.E)) yield return step;
            if (MyHeld() == Entity.Null && AssemblyExact(job, HeldBy(counter.E)))
                foreach (var step in TakeFrom(counter.E, n.Item)) yield return step;
            R = AssemblyExact(job, MyHeld());
        }
    }
}
