using System;
using System.Collections.Generic;
using System.Linq;
using Kitchen;
using KitchenData;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        int equipmentEpisode = -1, equipmentDay = -1;
        bool equipmentAttempted;
        Vector3 equipmentOrigin;
        readonly HashSet<Vector2Int> equipmentSpawnCells = new HashSet<Vector2Int>();
        static readonly Vector2Int[] EquipmentSteps = { Vector2Int.right, Vector2Int.left, Vector2Int.up, Vector2Int.down };
        IEnumerator<int> equipmentTask;
        readonly int[] equipmentLevels = new int[3];
        bool LiveEquipmentPlacementFailed { get; set; }

        // Called after resetting the current bot's body, before any bot presses Ready.
        // LiveLearningActive is owned by the isolated, explicitly opted-in session controller.
        bool LiveEquipmentPrep()
        {
            if (!LiveLearningActive || !HasSingleton<SIsNightTime>() || !HasSingleton<SDay>())
            {
                equipmentTask?.Dispose(); equipmentTask = null;
                return false;
            }
            int day = GetSingleton<SDay>().Day;
            if (equipmentEpisode != LiveEpisode || equipmentDay != day)
            {
                equipmentTask?.Dispose(); equipmentTask = null;
                if (equipmentEpisode != LiveEpisode)
                {
                    Array.Clear(equipmentLevels, 0, 3);
                    equipmentSpawnCells.Clear();
                    using (var players = playerQ.ToEntityArray(Allocator.TempJob))
                        foreach (var player in players)
                            if (EntityManager.HasComponent<CPosition>(player))
                            {
                                var spawn = Nav.Cell(PosOf(player));
                                equipmentSpawnCells.Add(spawn);
                                foreach (var step in EquipmentSteps) equipmentSpawnCells.Add(spawn + step);
                            }
                }
                equipmentEpisode = LiveEpisode; equipmentDay = day; equipmentAttempted = false;
                LiveEquipmentPlacementFailed = false;
            }
            var primary = agents.Where(a => !a.RemoveMe).OrderBy(a => a.Index).FirstOrDefault();
            if (primary == null) return false;
            // All bots defer consent until the primary has finished its single bounded attempt.
            if (Me != primary.Me) return !equipmentAttempted || equipmentTask != null;
            if (!equipmentAttempted)
            {
                equipmentAttempted = true;
                if (MyHeld() == Entity.Null) equipmentTask = BuyLiveEquipment().GetEnumerator();
            }
            if (equipmentTask == null) return false;
            if (equipmentTask.MoveNext()) return true;
            equipmentTask.Dispose(); equipmentTask = null;
            body.Reset();
            return false;
        }

        // Names are the internal GameData asset names, independent of UI language.
        internal static int LiveEquipmentCategory(string name)
        {
            string n = (name ?? "").ToLowerInvariant();
            if (n.Contains("sink") || n.Contains("dishwasher") || n.Contains("dish washer") || n.Contains("wash basin")) return 2;
            if (n.Contains("dining table") || (n.StartsWith("table - ") && !n.Contains("consumables") && !n.Contains("cauldron"))) return 1;
            if (n.Contains("hob") || n.Contains("oven") || n.Contains("microwave") || n.Contains("mixer")
                || n.Contains("workstation")) return 0;
            return -1;
        }

        bool EquipmentPlaceSafe(Vector2Int cell, int category, bool requiredSource = false)
        {
            Vector3 pos = Nav.Center(cell);
            if (equipmentSpawnCells.Contains(cell)) return false;
            if (!nav.Walkable(cell) || TileManager.GetOccupant(pos) != Entity.Null
                || (category == 1 ? !nav.IsDining(pos) : !nav.IsKitchen(pos))) return false;
            if (agents.Any(a => a.Me != Entity.Null && EntityManager.Exists(a.Me)
                && EntityManager.HasComponent<CPosition>(a.Me) && Nav.Cell(PosOf(a.Me)) == cell)) return false;
            // Tables need free seating space. Other appliances need at least one working side.
            var adjacent = nav.StandingCells(pos);
            if (adjacent.Count < (category == 1 ? 4 : 1)) return false;
            // A connected map can still acquire a one-tile choke or a dead-end working bay.
            // Keep existing two-way local circulation and avoid placing into through-corridors.
            var floorNeighbours = EquipmentSteps.Where(d => nav.CanStep(cell, cell + d)).Select(d => cell + d).ToList();
            // Mandatory sources may use wall bays. The connectivity and work-face
            // checks below still protect every table, pass and appliance.
            if (floorNeighbours.Count < (requiredSource ? 1 : 3)) return false;
            if (!requiredSource) foreach (var neighbour in floorNeighbours)
            {
                int exits = EquipmentSteps.Count(d => nav.CanStep(neighbour, neighbour + d));
                if (exits <= 2) return false;
            }
            var blocked = new HashSet<Vector2Int> { cell };
            // Compare the same routes before purchase and at drop. The moving
            // carrier is often one tile from the site, giving a different detour.
            var from = equipmentOrigin;
            // Removing the candidate must preserve reachability to every previously accessible floor cell.
            foreach (var c in nav.RoomCells())
            {
                if (c == cell || !nav.Walkable(c)) continue;
                var goal = new HashSet<Vector2Int> { c };
                if (nav.Path(from, goal) != null && nav.Path(from, goal, blocked) == null) return false;
            }
            // Preserve at least one accessible interaction face of every existing appliance.
            foreach (var appliance in AllAppliances())
            {
                if (EntityManager.HasComponent<CHeldAppliance>(appliance)) continue;
                var faces = new HashSet<Vector2Int>(nav.StandingCells(PosOf(appliance)));
                if (faces.Count == 0 || nav.Path(from, faces) == null) continue;
                // Never consume an existing table seat or service approach, even when another side survives.
                bool table = EntityManager.HasComponent<CApplianceTable>(appliance);
                bool pass = faces.Any(f => nav.IsDining(Nav.Center(f))) && faces.Any(f => nav.IsKitchen(Nav.Center(f)));
                if ((table || pass) && faces.Contains(cell)) return false;
                var before = nav.Path(from, faces);
                faces.Remove(cell);
                var after = faces.Count == 0 ? null : nav.Path(from, faces, blocked);
                if (after == null || after.Count > before.Count + 2) return false;
            }
            return true;
        }

        // Rank by the work the appliance supports, never by proximity to the purchasing chef.
        float EquipmentSiteScore(Vector2Int cell, int category)
        {
            var faces = new HashSet<Vector2Int>(nav.StandingCells(Nav.Center(cell)));
            float primary = 30f, secondary = 30f;
            foreach (var e in AllAppliances())
            {
                if (EntityManager.HasComponent<CHeldAppliance>(e) || EntityManager.HasComponent<CApplianceBlueprint>(e)) continue;
                string name = ApplianceName(e).ToLowerInvariant();
                bool anchor = category == 2 ? LiveEquipmentCategory(name) == 2
                    : category == 1 ? EntityManager.HasComponent<CApplianceTable>(e)
                    : LiveEquipmentCategory(name) == 0;
                bool support = category == 2 ? name.Contains("plate") || name.Contains("dish rack")
                    : category == 1 ? name.Contains("plate") || name.Contains("counter")
                    : name.Contains("source") || name.Contains("counter") || name.Contains("plate");
                if (!anchor && !support) continue;
                var path = nav.Path(Nav.Center(cell), new HashSet<Vector2Int>(nav.StandingCells(PosOf(e))));
                if (path == null) continue;
                if (anchor) primary = Math.Min(primary, path.Count);
                if (support) secondary = Math.Min(secondary, path.Count);
            }
            // Washers should be reachable from dining without a long trip through cooking stations.
            float interfaceDistance = 30f;
            if (category == 2)
                foreach (var dining in nav.RoomCells().Where(c => nav.IsDining(Nav.Center(c)) && nav.Walkable(c)))
                {
                    var path = nav.Path(Nav.Center(dining), faces, new HashSet<Vector2Int> { cell });
                    if (path != null) interfaceDistance = Math.Min(interfaceDistance, path.Count);
                }
            else interfaceDistance = 0f;
            int open = EquipmentSteps.Count(d => nav.CanStep(cell, cell + d));
            // Prefer perimeter sites, retaining open central floor for circulation.
            return primary * 3f + secondary * 2f + interfaceDistance * 2f + (open == 4 ? 8f : 0f);
        }

        IEnumerable<int> BuyLiveEquipment()
        {
            if (!HasSingleton<SMoney>() || nav.TileCount == 0) yield break;
            equipmentOrigin = MyPos;
            var offers = new Entity[3];
            var placements = new Vector2Int[3];
            var prices = new[] { int.MaxValue, int.MaxValue, int.MaxValue };
            int budget = GetSingleton<SMoney>().Amount, mask = 0;
            using (var query = EntityManager.CreateEntityQuery(typeof(CApplianceBlueprint), typeof(CForSale), typeof(CPosition), typeof(CPurchaseAfterDuration)))
            using (var entities = query.ToEntityArray(Allocator.TempJob))
                foreach (var e in entities)
                {
                    int price = EntityManager.GetComponentData<CForSale>(e).Price;
                    int id = EntityManager.GetComponentData<CApplianceBlueprint>(e).Appliance;
                    if (price <= 0 || price > budget || !Data.TryGet<Appliance>(id, out var data)) continue;
                    int category = LiveEquipmentCategory(data.name);
                    if (category < 0 || equipmentLevels[category] >= 3 || price >= prices[category]) continue;
                    if (nav.Path(MyPos, new HashSet<Vector2Int>(nav.StandingCells(PosOf(e)))) == null) continue;
                    foreach (var c in nav.RoomCells().Where(c => category == 1 ? nav.IsDining(Nav.Center(c)) : nav.IsKitchen(Nav.Center(c)))
                        .OrderBy(c => EquipmentSiteScore(c, category)).ThenBy(c => c.x).ThenBy(c => c.y))
                    {
                        if (!EquipmentPlaceSafe(c, category)) continue;
                        offers[category] = e; placements[category] = c; prices[category] = price; mask |= 1 << category;
                        break;
                    }
                }
            if (mask == 0) yield break;
            // Campaign network 7: kitchen/service/wash upgrades, prep load, prior wait, shortage.
            // Unknown prior-demand values remain neutral; never manufacture simulated purchases.
            float[] state = { equipmentLevels[0] / 3f, equipmentLevels[1] / 3f, equipmentLevels[2] / 3f, .5f, 0f, 0f };
            int action = LiveChoose(7, state, mask);
            if (action < 0 || action > 2 || (mask & (1 << action)) == 0) yield break;
            Entity target = offers[action];
            Vector2Int destination = placements[action];
            int wanted = EntityManager.GetComponentData<CApplianceBlueprint>(target).Appliance;
            LiveLog("placing " + ApplianceName(target) + " from="+Nav.Cell(PosOf(target))+" at="+destination);
            bool approached = false;
            foreach (var tick in Approach(target, ok => approached = ok, 7f)) yield return tick;
            if (!approached || !LiveLearningActive || !EquipmentPlaceSafe(destination, action)) yield break;
            float start = Now;
            while (Now - start < 5f && EntityManager.Exists(target)
                && EntityManager.HasComponent<CApplianceBlueprint>(target) && MyHeld() == Entity.Null)
            {
                if (!LiveLearningActive || GetSingleton<SMoney>().Amount < prices[action]) yield break;
                body.MoveWorld = TowardsDir(target); body.Act = true;
                yield return 0;
            }
            body.Act = false;
            // PurchaseAfterDuration converts the blueprint to a held appliance via the game's own ECB.
            for (int i = 0; i < 8 && MyHeld() == Entity.Null; i++) yield return 0;
            if (MyHeld() != target || !EntityManager.Exists(target)
                || EntityManager.HasComponent<CApplianceBlueprint>(target)) yield break;
            float moveStart = Now;
            var goals = new HashSet<Vector2Int>(nav.StandingCells(Nav.Center(destination)));
            goals.Remove(destination);
            var path = nav.Path(MyPos, goals, new HashSet<Vector2Int> { destination });
            LiveLog("carrying " + ApplianceName(target) + " from="+MyPos+" path="+(path?.Count ?? -1));
            float repathAt = Now;
            while (path != null && path.Count > 0 && Now - moveStart < 10f)
            {
                Vector3 point = path[0];
                if ((MyPos - point).sqrMagnitude <= .06f) { path.RemoveAt(0); continue; }
                body.MoveWorld = new Vector2(point.x - MyPos.x, point.z - MyPos.z).normalized;
                yield return 0;
                if (Now - repathAt > 1f)
                {
                    var blocked = new HashSet<Vector2Int> { destination };
                    foreach (var agent in agents)
                        if (agent.Me != Me && agent.Me != Entity.Null && EntityManager.Exists(agent.Me)
                            && EntityManager.HasComponent<CPosition>(agent.Me)) blocked.Add(Nav.Cell(PosOf(agent.Me)));
                    path = nav.Path(MyPos, goals, blocked);
                    repathAt = Now;
                }
            }
            // Drop only into the preflighted free tile; never write money, appliances or duration components.
            bool safe = EquipmentPlaceSafe(destination, action);
            LiveLog("placement approach="+MyPos+" destination="+destination+" safe="+safe);
            if ((MyPos - Nav.Center(destination)).sqrMagnitude < 2.1f && safe)
            {
                // Face the destination without stepping through its centre.
                for (int i = 0; i < 2; i++)
                {
                    body.MoveWorld = new Vector2(destination.x - MyPos.x, destination.y - MyPos.z).normalized * .45f;
                    yield return 0;
                }
                for (int i = 0; i < 3 && MyHeld() == target; i++)
                {
                    body.MoveWorld = new Vector2(destination.x - MyPos.x, destination.y - MyPos.z).normalized;
                    body.Grab = true; yield return 0;
                }
                for (int i = 0; i < 12 && MyHeld() == target; i++) yield return 0;
            }
            if (MyHeld() == Entity.Null && EntityManager.Exists(target)
                && EntityManager.HasComponent<CAppliance>(target)
                && EntityManager.GetComponentData<CAppliance>(target).ID == wanted
                && Nav.Cell(PosOf(target)) == destination)
            {
                equipmentLevels[action]++;
                LiveCredit(7, state, action);
                Log("live equipment purchased and placed: " + ApplianceName(target));
            }
            else
            {
                LiveEquipmentPlacementFailed = true;
                LiveLog("placement incomplete held="+MyHeld()+" actual="+(HasInteractionPosition(target)?PosOf(target).ToString():"none"));
            }
        }
    }
}
