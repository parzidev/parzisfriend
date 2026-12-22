using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kitchen;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        readonly PlatingPolicy plating = new PlatingPolicy();
        readonly Dictionary<int, PlatingJob> platingJobs = new Dictionary<int, PlatingJob>();
        int platingSaved;
        string platingLast = "none";
        static string PlatingPath => Path.Combine(Dump.Dir, "plating-v1.bin");
        sealed class PlatingJob
        {
            public Node Root;
            public Order Order;
            public Entity Pass, Counter, DirectItem;
            public string Context, Choice, Alternative, Layout;
            public float Started, Prediction;
            public int Day, Pause;
            public bool Chosen, Invalid;
            public string AssemblyContext, AssemblyAction, AssemblyAlternatives;
            public float AssemblyStarted;
            public bool AssemblyFailed;
            public Node FreshProcess;
            public Appl FreshFallback;
        }
        string PlatingCell(Appl a) => Nav.Cell(a.Pos).x + "," + Nav.Cell(a.Pos).y;
        bool PlatingBlocked(Entity e) => agents.Any(a => a != cur && a.Reserved.Contains(e))
            || ClaimedByOther(MealStockClaim(e));
        // Never publish an intermediate assembly, including when it happens to have
        // the final item ID before all requested sides have been added.
        bool PlatingBusy(Entity e) => platingJobs.Values.Any(j => j.Chosen && j.Counter == e);
        bool PlatingInPlace(Node n, Entity counter)
        {
            return cur != null && platingJobs.TryGetValue(cur.Index, out var job)
                && job.Root == n && counter == job.Pass && MyHeld() == Entity.Null
                && MealMatches(job.Order, HeldBy(counter));
        }
        float PlatingLeg(ref Vector3 from, Appl to)
        {
            if (to == null) return float.PositiveInfinity;
            var blocked = new HashSet<Vector2Int>(nav.RoomCells().Where(c => !nav.IsKitchen(Nav.Center(c))));
            var goals = new HashSet<Vector2Int>(nav.StandingCells(to.Pos));
            goals.ExceptWith(blocked);
            var path = nav.Path(from, goals, blocked);
            if (path == null) return float.PositiveInfinity;
            if (path.Count > 0) from = path[path.Count - 1];
            return path.Count;
        }
        float PlatingIngredient(Node n, ref Vector3 from)
        {
            if (n.Kind == NK.Fetch) return PlatingLeg(ref from, AppOf(n.Provider));
            if (n.Kind == NK.Pickup) return PlatingLeg(ref from, AppOf(n.Holder));
            if (n.Kind == NK.Process && n.Child != null)
            {
                float steps = PlatingIngredient(n.Child, ref from);
                var station = FindWorkstation(n.Child.Item, n.Process, out bool automatic, requireFree: false, near: from);
                return steps + PlatingLeg(ref from, station);
            }
            // Nested assembly/splitting have their own changing work surfaces.
            return float.PositiveInfinity;
        }
        bool PlatingSupported(Node n) => n != null && (n.Kind == NK.Fetch || n.Kind == NK.Pickup
            || (n.Kind == NK.Process && PlatingSupported(n.Child)));
        string PlatingRecipe(Node n)
        {
            if (n == null) return "";
            var source = n.Kind == NK.Fetch ? AppOf(n.Provider) : n.Kind == NK.Pickup ? AppOf(n.Holder) : null;
            return n.Kind + ":" + n.Item + ":" + n.Process + (source == null ? "" : "@" + PlatingCell(source))
                + "(" + PlatingRecipe(n.Child) + string.Join(";", n.Parts.Select(PlatingRecipe)) + ")";
        }
        Entity ChoosePlating(Node n, int part, out bool supported)
        {
            supported = false;
            if (cur == null || !platingJobs.TryGetValue(cur.Index, out var job) || job.Root != n
                || job.Chosen || part != 1 || MyHeld() == Entity.Null) return Entity.Null;
            supported = n.Parts.Skip(part).All(PlatingSupported);
            if (!supported) return Entity.Null;
            var outputs = new HashSet<Vector2Int>(cfg.AllOutputCells);
            var candidates = Appls.Where(a => IsStash(a) && !ServerBuffet(a) && !IsReturnCounter(a)
                && HeldBy(a.E) == Entity.Null && !PlatingBlocked(a.E)
                && ((!Reserved.Contains(a.E) && !outputs.Contains(Nav.Cell(a.Pos))) || a.E == job.Pass)) .ToList();
            bool direct = n.Parts.Count == 2 && n.Parts[1].Kind == NK.Pickup;
            var source = direct ? AppOf(n.Parts[1].Holder) : null;
            if (source != null && IsStash(source) && !ServerBuffet(source) && !IsReturnCounter(source)
                && !PlatingBlocked(source.E) && !ClaimedByOther(MealStockClaim(HeldBy(source.E))) && HeldIdOf(source.E) == n.Parts[1].Item
                && (source.E == job.Pass || !outputs.Contains(Nav.Cell(source.Pos)))) candidates.Add(source);
            var marked = candidates.Where(a => cfg.Stash.Contains(Nav.Cell(a.Pos))).ToList();
            if (marked.Count > 0) candidates = marked;
            var valid = new List<Appl>(); var predicted = new List<float>();
            foreach (var a in candidates)
            {
                var from = MyPos;
                float steps = PlatingLeg(ref from, a);
                if (a != source)
                    for (int i = part; i < n.Parts.Count; i++)
                    { steps += PlatingIngredient(n.Parts[i], ref from); steps += PlatingLeg(ref from, a); }
                steps += PlatingLeg(ref from, AppOf(job.Pass));
                int onward = CookOnwardSteps(AppOf(job.Pass), job.Order.TablePos);
                if (onward < 0 || float.IsInfinity(steps)) continue;
                valid.Add(a); predicted.Add((steps + onward) * .3f);
            }
            if (valid.Count == 0) return Entity.Null;
            string context = RouteLayout() + "|" + MealVariant(job.Order) + "|pass=" + PlatingCell(AppOf(job.Pass))
                + "|recipe=" + PlatingRecipe(n);
            using (var hash = System.Security.Cryptography.SHA256.Create())
                job.Context = "plating-v1:" + BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(context))).Replace("-", "");
            var keys = valid.Select(PlatingCell).ToList();
            string choice = plating.Choose(job.Context, keys, predicted, SafePrepExplore(job.Order.Group));
            int selected = keys.IndexOf(choice);
            if (selected < 0) return Entity.Null;
            job.Counter = valid[selected].E; job.Choice = choice; job.Prediction = predicted[selected];
            job.Alternative = string.Join(";", keys.Select((k, i) => k + ":walk=" + predicted[i].ToString("F2")
                + ":n=" + plating.Samples(job.Context, k) + ":estimate=" + plating.Estimate(job.Context, k).ToString("F2")));
            job.Chosen = true; job.Started = Now; job.Layout = RouteLayout(); job.Day = routeDay; job.Pause = routePause;
            if (valid[selected] == source) job.DirectItem = HeldBy(source.E);
            Reserved.Add(job.Counter);
            platingLast = "counter=" + choice + " active alternatives=" + job.Alternative;
            return job.Counter;
        }
        bool DirectPlating(Node n, Entity d) => cur != null && platingJobs.TryGetValue(cur.Index, out var job)
            && job.Root == n && job.Counter == d && job.DirectItem != Entity.Null && HeldBy(d) == job.DirectItem;
        void FinishPlating(bool success)
        {
            if (cur == null || !platingJobs.TryGetValue(cur.Index, out var job)) return;
            platingJobs.Remove(cur.Index);
            if ((!job.Chosen && job.AssemblyAction == null) || job.Invalid || !enabled || !historyDay || Time.IsPaused || HasSingleton<SIsNightTime>()
                || job.Day != routeDay || job.Layout != RouteLayout()
                || cur.RemoveMe || cur.Role != BotRole.Cook || !MealStillOpen(job.Order)) return;
            float seconds = Now - job.Started;
            bool handedOff = success;
            success &= !job.AssemblyFailed;
            bool observed = false;
            if (job.AssemblyAction == "normal")
                observed = plating.Observe(job.AssemblyContext, "normal", Now - job.AssemblyStarted, success);
            if (job.Chosen) observed |= plating.Observe(job.Context, job.Choice, seconds, success);
            if (!observed) return;
            if (job.AssemblyAction != null)
                CaptureServiceDecision("assembly outcome=" + job.AssemblyAction + " route_ok=" + !job.AssemblyFailed
                    + " handoff=" + handedOff + " seconds=" + (Now - job.AssemblyStarted).ToString("F2")
                    + " alternatives=" + job.AssemblyAlternatives);
            platingLast = (job.AssemblyAction == null ? "" : "assembly=" + job.AssemblyAction + " route_ok=" + !job.AssemblyFailed + " ") + "counter=" + job.Choice + " seconds=" + seconds.ToString("F2") + " success=" + success
                + " samples=" + plating.Samples(job.Context, job.Choice) + " alternatives=" + job.Alternative;
            CaptureServiceDecision("plating " + platingLast);
            SavePlating();
        }
        void SamplePlating()
        {
            foreach (var pair in platingJobs.ToList())
            {
                var bot = agents.FirstOrDefault(a => a.Index == pair.Key);
                var job = pair.Value;
                if (Time.IsPaused || (job.Chosen && job.Pause != routePause)) job.Invalid = true;
                if (!enabled || !historyDay || !HasSingleton<SLayout>() || HasSingleton<SIsNightTime>()
                    || bot == null || bot.RemoveMe || bot.Role != BotRole.Cook || bot.Brain == null
                    || bot.Me == Entity.Null || !EntityManager.Exists(bot.Me)
                    || (job.Chosen && (job.Day != routeDay
                        || !EntityManager.Exists(job.Counter) || Now - job.Started > 180f)))
                    platingJobs.Remove(pair.Key);
            }
        }
        void SavePlating()
        {
            if (platingSaved == plating.Updates) return;
            try { Directory.CreateDirectory(Dump.Dir); plating.Save(PlatingPath); platingSaved = plating.Updates; }
            catch (Exception ex) { Debug.LogWarning("[parzisfriend] plating save: " + ex.Message); }
        }
        string PlatingDump() => "PLATING updates=" + plating.Updates + " active=" + platingJobs.Count + " " + platingLast
            + " path=" + PlatingPath + "\n";
    }
}
