using System;
using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        readonly HashSet<int> requiredPrepIngredients = new HashSet<int>();
        IEnumerator<int> ingredientTask;
        bool ingredientAttempted;
        int ingredientAttempts;
        int ingredientDay = -1, ingredientEpisode = -1;

        void ResetLiveIngredientPrep()
        {
            ingredientTask?.Dispose(); ingredientTask = null;
            ingredientAttempted = false; ingredientDay = ingredientEpisode = -1;
            requiredPrepIngredients.Clear(); ingredientAttempts = 0;
        }

        List<Entity> IngredientParcels()
        {
            using (var q = EntityManager.CreateEntityQuery(typeof(CLetterIngredient), typeof(CPosition)))
            using (var es = q.ToEntityArray(Allocator.TempJob)) return es.ToArray().ToList();
        }

        List<Entity> IngredientSources() => AllAppliances().Where(e =>
            EntityManager.HasComponent<CItemProvider>(e)
            && (ApplianceName(e).StartsWith("Source - ", StringComparison.OrdinalIgnoreCase)
                || requiredPrepIngredients.Contains(LiveProviderItem(e)))).ToList();

        bool IngredientAccessible(Entity e)
        {
            if (EntityManager.HasComponent<CHeldAppliance>(e) || !nav.IsKitchen(PosOf(e))) return false;
            // Judge the kitchen as it will be during service: a blueprint that landed in
            // front of a provider overnight does not make it unreachable.
            morningLayout = true;
            try
            {
                var faces = new HashSet<Vector2Int>(nav.StandingCells(PosOf(e)).Where(c => nav.IsKitchen(Nav.Center(c))));
                return agents.Any(a => !a.RemoveMe && a.Me != Entity.Null && EntityManager.Exists(a.Me)
                    && EntityManager.HasComponent<CPosition>(a.Me) && nav.Path(PosOf(a.Me), faces) != null);
            }
            finally { morningLayout = false; }
        }

        bool IngredientPreview(Vector2Int target)
        {
            if (!EntityManager.HasComponent<CHasApplianceGhost>(Me)) return false;
            var preview = EntityManager.GetComponentData<CHasApplianceGhost>(Me).Ghost;
            return EntityManager.Exists(preview) && EntityManager.HasComponent<CPosition>(preview)
                && Nav.Cell(PosOf(preview)) == target;
        }

        float IngredientSiteCost(Vector2Int cell)
        {
            // Keep the cook's work faces free, especially the strip in front of a row of hobs.
            int walls = EquipmentSteps.Count(d => !nav.IsKitchen(Nav.Center(cell + d)));
            int heat = EquipmentSteps.Count(d => {
                var e = TileManager.GetOccupant(Nav.Center(cell + d));
                return e != Entity.Null && EntityManager.Exists(e) && LiveEquipmentCategory(ApplianceName(e)) == 0;
            });
            return EquipmentSiteScore(cell, 0) + 50 * heat - 18 * Math.Min(1, walls)
                + (nav.StandingCells(Nav.Center(cell)).Count < 2 ? 20 : 0);
        }

        bool LiveIngredientsReady(out string reason)
        {
            if (nav.TileCount == 0) { reason = "ingredient navigation unavailable"; return false; }
            if (IngredientParcels().Count > 0) { reason = "unopened ingredient parcel"; return false; }
            var sources = IngredientSources();
            foreach (int item in requiredPrepIngredients)
                if (!sources.Any(e => LiveProviderItem(e) == item && IngredientAccessible(e)))
                { reason = "required ingredient provider missing or inaccessible: " + item; return false; }
            foreach (var e in sources)
                if (!IngredientAccessible(e)) { reason = "ingredient not placed in reachable kitchen: " + ApplianceName(e); return false; }
            reason = ""; return true;
        }

        bool LiveIngredientPrep()
        {
            if (!LiveLearningActive || !HasSingleton<SIsNightTime>() || !HasSingleton<SDay>()) return false;
            int day = GetSingleton<SDay>().Day;
            if (ingredientDay != day || ingredientEpisode != LiveEpisode)
            {
                ResetLiveIngredientPrep(); ingredientDay = day; ingredientEpisode = LiveEpisode;
            }
            var primary = agents.Where(a => !a.RemoveMe).OrderBy(a => a.Index).FirstOrDefault();
            if (primary == null) return true;
            if (Me != primary.Me) return !ingredientAttempted || ingredientTask != null || !LiveIngredientsReady(out _);
            if (!ingredientAttempted)
            {
                ingredientAttempted = true;
                ingredientAttempts++;
                LiveLog("ingredient prep attempt=" + ingredientAttempts + " held=" + MyHeld());
                ingredientTask = PlaceLiveIngredients().GetEnumerator();
            }
            if (ingredientTask != null)
            {
                if (ingredientTask.MoveNext()) return true;
                ingredientTask.Dispose(); ingredientTask = null; body.Reset();
                if (!LiveIngredientsReady(out string failure))
                {
                    LiveLog("ingredient prep incomplete attempt=" + ingredientAttempts + " reason=" + failure + " held=" + MyHeld());
                    if (ingredientAttempts < 3) ingredientAttempted = false;
                    else
                    {
                        // The existing private-world reload/stop path discards an aborted
                        // carry safely; never drop a held appliance into an unchecked tile.
                        LiveEquipmentPlacementFailed = true;
                        LiveLog("ingredient prep exhausted; reload/stop required held=" + MyHeld());
                    }
                }
                else LiveLog("ingredient prep ready");
            }
            return !LiveIngredientsReady(out _);
        }

        IEnumerable<int> PlaceLiveIngredients()
        {
            // Open with the native interaction: it selects dedicated/weak/default providers,
            // creates their real components and removes the parcel through the game's ECB.
            // Deliveries spawn over several simulation ticks after loading a world.
            if (ingredientAttempts == 1)
                for (int i = 0; i < 30; i++) yield return 0;
            var parcels = IngredientParcels();
            foreach (var parcel in parcels)
                requiredPrepIngredients.Add(EntityManager.GetComponentData<CLetterIngredient>(parcel).IngredientID);
            foreach (var parcel in parcels)
            {
                LiveLog("ingredient opening parcel=" + parcel + " at=" + PosOf(parcel));
                bool reached = false;
                foreach (var tick in Approach(parcel, ok => reached = ok, 25f)) yield return tick;
                if (!reached || MyHeld() != Entity.Null) { LiveLog("ingredient parcel approach failed held=" + MyHeld()); yield break; }
                float until = Now + 4f;
                while (EntityManager.Exists(parcel) && EntityManager.HasComponent<CLetterIngredient>(parcel) && Now < until)
                {
                    body.MoveWorld = TowardsDir(parcel); body.Act = true; yield return 0;
                }
                body.Reset();
                for (int i = 0; i < 12; i++) yield return 0;
                if (EntityManager.Exists(parcel) && EntityManager.HasComponent<CLetterIngredient>(parcel)) { LiveLog("ingredient parcel opening timed out"); yield break; }
                LiveLog("ingredient parcel opened=" + parcel);
            }
            RebuildNavigation();
            // Delivery boxes can trap the entire team on the entrance tile.
            // Open a path by picking up the closest misplaced provider first.
            var pending = IngredientSources().OrderBy(e => e == MyHeld() ? 0 : nav.IsKitchen(PosOf(e)) ? 2 : 1)
                .ThenBy(e => (PosOf(e)-MyPos).sqrMagnitude).ToList();
            foreach (var source in pending)
            {
                if (nav.IsKitchen(PosOf(source)) && source != MyHeld()) continue;
                equipmentOrigin = MyPos;
                if (MyHeld() != Entity.Null && MyHeld() != source) { LiveLog("ingredient unexpected held=" + MyHeld()); yield break; }
                LiveLog("ingredient pickup=" + ApplianceName(source) + " at=" + PosOf(source));
                if (MyHeld() != source)
                {
                    bool reached = false;
                    foreach (var tick in Approach(source, ok => reached = ok, 8f)) yield return tick;
                    if (!reached) { LiveLog("ingredient source approach failed"); yield break; }
                    body.MoveWorld = TowardsDir(source); body.Grab = true; yield return 0;
                    body.Reset();
                    for (int i = 0; i < 12 && MyHeld() != source; i++) yield return 0;
                    if (MyHeld() != source) { LiveLog("ingredient pickup failed held=" + MyHeld()); yield break; }
                }
                RebuildNavigation();
                var sites = nav.RoomCells().Where(c => EquipmentPlaceSafe(c, 0, true)
                    && nav.Path(MyPos, new HashSet<Vector2Int>(nav.StandingCells(Nav.Center(c))), new HashSet<Vector2Int> { c }) != null)
                    .OrderBy(IngredientSiteCost).ThenBy(c => c.x).ThenBy(c => c.y).ToList();
                if (sites.Count == 0) { LiveLog("ingredient site unavailable source=" + ApplianceName(source) + " held=" + MyHeld()); yield break; }
                var destination = sites[0];
                LiveLog("ingredient relocating=" + ApplianceName(source) + " destination=" + destination + " held=" + MyHeld());
                var goals = new HashSet<Vector2Int>(nav.StandingCells(Nav.Center(destination)));
                goals.Remove(destination);
                float until = Now + 12f;
                while (Now < until)
                {
                    var path = nav.Path(MyPos, goals, new HashSet<Vector2Int> { destination });
                    if (path == null) { LiveLog("ingredient carry path unavailable held=" + MyHeld()); yield break; }
                    while (path.Count > 0 && (MyPos - path[0]).sqrMagnitude <= .06f) path.RemoveAt(0);
                    if (path.Count == 0) break;
                    var point = path[0];
                    body.MoveWorld = new Vector2(point.x - MyPos.x, point.z - MyPos.z).normalized;
                    yield return 0;
                }
                body.Reset();
                if (!goals.Contains(Nav.Cell(MyPos)) || !EquipmentPlaceSafe(destination, 0, true)) { LiveLog("ingredient drop approach or site invalid held=" + MyHeld()); yield break; }
                // The game updates facing and its placement preview after movement.
                // Never drop on the old tile just because the carrier entered a neighbouring cell.
                var stand = Nav.Center(Nav.Cell(MyPos));
                for (int i = 0; i < 25 && (MyPos-stand).sqrMagnitude > .015f; i++)
                {
                    body.MoveWorld = new Vector2(stand.x-MyPos.x,stand.z-MyPos.z).normalized * .65f;
                    yield return 0;
                }
                body.Reset();
                for (int i = 0; i < 12 && !IngredientPreview(destination); i++)
                {
                    body.MoveWorld = new Vector2(destination.x - MyPos.x, destination.y - MyPos.z).normalized * .45f;
                    yield return 0;
                }
                if (!IngredientPreview(destination))
                {
                    LiveLog("ingredient preview mismatch pos="+MyPos+" expected="+destination);
                    body.Reset(); yield break;
                }
                body.Reset();
                for (int i = 0; i < 3; i++) yield return 0;
                if (!IngredientPreview(destination)) { LiveLog("ingredient preview shifted before release"); yield break; }
                body.Grab = true; yield return 0;
                body.Reset();
                for (int i = 0; i < 12; i++) yield return 0;
                RebuildNavigation();
                if (MyHeld() != Entity.Null || !EntityManager.Exists(source) || !IngredientAccessible(source)) { LiveLog("ingredient drop verification failed held=" + MyHeld()); yield break; }
                LiveLog("ingredient placed: " + ApplianceName(source) + " at=" + Nav.Cell(PosOf(source)) + " planned=" + destination);
            }
        }
    }
}
