using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kitchen;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    // Live side of MannersPolicy: measures teammates held up by the dishwasher and charges its decisions.
    public partial class ChefBotSystem
    {
        MannersPolicy manners; string mannersRoot;
        string MannersPath => Path.Combine(TrainingRoot, "manners-v1.tsv");
        MannersPolicy Manners()
        {
            if (manners != null && mannersRoot == TrainingRoot) return manners;
            mannersRoot = TrainingRoot;
            try { manners = MannersPolicy.Load(MannersPath); }
            catch (Exception ex) { manners = new MannersPolicy(); Log("MANNERS unavailable: " + ex.Message); }
            return manners;
        }
        static string SpotKey(Vector3 p) { var c = Nav.Cell(p); return MannersPolicy.Key(c.x, c.y); }

        sealed class Motion { internal Vector3 At; internal Vector2 Want; internal float Time, Speed = 3f; }
        readonly Dictionary<int, Motion> motions = new Dictionary<int, Motion>();
        sealed class ParkedPlate { internal Entity Holder; internal string Counter, State, Action; internal float Lost, ChargedAt = -99; }
        readonly Dictionary<Entity, ParkedPlate> parkedPlates = new Dictionary<Entity, ParkedPlate>();
        readonly Dictionary<int, float> washerDebt = new Dictionary<int, float>();
        float counterUseAt, dayLost, dayDirt, dirtAt;
        readonly Dictionary<Vector2Int, bool> dirtCells = new Dictionary<Vector2Int, bool>();   // slow floor tiles, true = mop water that dries by itself
        sealed class FloorTrial { internal string Context, Way; internal float At, Seconds, Lost; internal bool Ok; internal int Owner, Spots; }
        readonly List<FloorTrial> floorTrials = new List<FloorTrial>();
        // Every mess goes away after its work is done; only mop water has no work to show, it just dries.
        bool DriesAlone(Entity mess) => !EntityManager.HasComponent<CDisplayDuration>(mess);
        void LookAtFloor()
        {
            if (Now - dirtAt < .4f) return;
            dirtAt = Now; dirtCells.Clear();
            using (var q = EntityManager.CreateEntityQuery(typeof(CMess), typeof(CPosition)))
            using (var ents = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach (var e in ents)
                {
                    var cell = Nav.Cell(PosOf(e)); bool water = DriesAlone(e);
                    dirtCells[cell] = water && (!dirtCells.TryGetValue(cell, out bool old) || old);
                }
            for (int i = floorTrials.Count - 1; i >= 0; i--)
            {
                var t = floorTrials[i]; if (Now - t.At < 15f) continue;
                // A way that leaves the floor wet under the cook's feet pays for that too.
                Methods().Observe(t.Context, t.Way, WayRules.PerSpot(t.Seconds, t.Spots) + 2 * (dayDirt - t.Lost), t.Ok);
                Log("FLOOR result " + string.Join("; ", Methods().Lines(t.Context))); floorTrials.RemoveAt(i);
            }
        }
        // A cook or waiter that walks through dirt loses time. Not cleaning that spot is what cost it.
        void WalkedOver(BotAgent a, Vector3 from, Vector3 at, Vector2 want, Vector3 moved, float time, float speed, List<BotAgent> washers)
        {
            if (want.magnitude < .5f || time <= 0 || speed <= 0) return;
            float share = (moved.x * want.x + moved.z * want.y) / want.magnitude / (speed * time);
            if (share < .15f) return;   // pushing against a counter, not walking
            var cell = Nav.Cell(at); if (!dirtCells.ContainsKey(cell)) cell = Nav.Cell(from);
            bool dirty = dirtCells.TryGetValue(cell, out bool water);
            float lost = dirty && share < .9f ? time * (1 - share) : 0;
            string tile = MannersPolicy.Key(cell.x, cell.y);
            Manners().Walked(tile, time, water ? 0 : lost);
            if (lost <= 0) return;
            dayDirt += lost;
            if (water) return;
            // Whoever is already on the way to clean is not punished for it.
            var idle = washers.Where(w => !dishwasherFloorTrips.Contains(w.Index)).OrderBy(w => FlatDistance(PosOf(w.Me), at)).FirstOrDefault();
            if (idle != null) ChargeWasher(idle.Index, lost, a.Name + " slowed by dirt at " + tile);
        }

        void ResetManners() { messTries.Clear(); messBadUntil.Clear(); motions.Clear(); wayAsks.Clear(); wayTrials.Clear(); parkedPlates.Clear(); washerDebt.Clear(); counterUseAt = 0; dayLost = 0; dayDirt = 0; dirtAt = 0; dirtCells.Clear(); floorTrials.Clear(); }
        void SaveManners()
        {
            if (!LearningSwitch.On) return;
            if (manners == null || !manners.Dirty) return;
            try { manners.Save(MannersPath); } catch (Exception ex) { Log("MANNERS save failed: " + ex.Message); }
        }
        // One bill for every seat of the dishwasher's learning: the choices it made and the job it is on.
        void ChargeWasher(int washer, float lost, string why)
        {
            if (lost <= 0) return;
            dayLost += lost;
            if (cleaningOutcomes.TryGetValue(washer, out var outcome)) outcome.Hindered += lost;
            washerDebt.TryGetValue(washer, out float debt); debt += lost;
            if (debt >= .6f)
            {
                dishPolicy.Observe(washer, MannersPolicy.Penalty(debt), Now);
                Log("MANNERS penalty washer=" + washer + " lost=" + debt.ToString("F1") + "s " + why);
                debt = 0;
            }
            washerDebt[washer] = debt;
        }
        void ObserveManners(float elapsed)
        {
            var washers = agents.Where(a => !a.RemoveMe && a.Role == BotRole.Dishwasher && !a.Spec.CleanFloorsOnly && HasInteractionPosition(a.Me)).ToList();
            if (washers.Count == 0) { motions.Clear(); return; }
            Manners().Tick(elapsed); LookAtFloor();
            foreach (var a in agents.Where(x => !x.RemoveMe && (x.Role == BotRole.Cook || x.Role == BotRole.Server) && HasInteractionPosition(x.Me)))
            {
                var at = PosOf(a.Me);
                if (!motions.TryGetValue(a.Index, out var m)) { motions[a.Index] = new Motion { At = at }; continue; }
                m.Want += a.Body.MoveWorld * elapsed; m.Time += elapsed;
                if (m.Time < .2f) continue;
                var want = m.Want / m.Time; var moved = at - m.At;
                var near = washers.OrderBy(w => FlatDistance(PosOf(w.Me), at)).First(); var to = PosOf(near.Me) - m.At;
                float distance = FlatDistance(PosOf(near.Me), at);
                // The free walking speed is measured too: shoes and cards change it.
                if (want.magnitude > .9f && distance > 4f) m.Speed = Math.Max(m.Speed * .995f, new Vector2(moved.x, moved.z).magnitude / m.Time);
                float lost = MannersPolicy.LostTime(want.x, want.y, moved.x, moved.z, to.x, to.z, m.Time, m.Speed);
                if (distance < 4f) Manners().Stood(SpotKey(PosOf(near.Me)), m.Time, lost);
                ChargeWasher(near.Index, lost, "in the way of " + a.Name + " at " + SpotKey(PosOf(near.Me)));
                if (lost <= 0) WalkedOver(a, m.At, at, want, moved, m.Time, m.Speed, washers);
                m.At = at; m.Want = Vector2.zero; m.Time = 0;
            }
            if (Now - counterUseAt < .5f) return;
            float span = Math.Min(1f, Now - counterUseAt); counterUseAt = Now;
            foreach (var c in Appls.Where(IsStash))
            {
                if (!EntityManager.Exists(c.E)) continue;
                var held = HeldBy(c.E);
                bool busy = held != Entity.Null ? !dirtyIds.Contains(ItemId(held))
                    : agents.Any(a => a.Role == BotRole.Cook && a.Reserved.Contains(c.E));
                Manners().Used(SpotKey(c.Pos), busy, span);
            }
            foreach (var plate in parkedPlates.Keys.ToList())
            {
                var p = parkedPlates[plate];
                if (EntityManager.Exists(p.Holder) && HeldBy(p.Holder) == plate) continue;
                parkedPlates.Remove(plate);
                Manners().Parked(p.Counter, p.Lost);
                if (p.Lost > 0) dishPolicy.Complete(p.State, p.Action, MannersPolicy.Penalty(p.Lost));
                Log("MANNERS parked counter=" + p.Counter + " cookLost=" + p.Lost.ToString("F1") + "s expected=" + Manners().ParkCost(p.Counter).ToString("F1") + "s");
            }
        }
        // The cook had to settle for a worse counter, or none, because of a parked dirty plate.
        void CounterMissed(IEnumerable<Vector3> points, float chosen)
        {
            if (cur == null || cur.Role != BotRole.Cook || parkedPlates.Count == 0) return;
            var list = points.ToList(); ParkedPlate worst = null; float extra = 0;
            foreach (var p in parkedPlates.Values)
            {
                if (!HasInteractionPosition(p.Holder) || Now - p.ChargedAt < 4f) continue;
                var at = PosOf(p.Holder); float d = list.Sum(q => Mathf.Abs(at.x - q.x) + Mathf.Abs(at.z - q.z));
                float lost = chosen > 1e8f ? 3f : (chosen - d) / 3f;
                if (lost > extra) { extra = lost; worst = p; }
            }
            if (worst == null || extra < .1f) return;
            worst.Lost += extra; worst.ChargedAt = Now; dayLost += extra;
        }
        // The cook stood with boiled pasta while the dishwasher used the only sink.
        void SinkWaited(float seconds)
        {
            if (seconds < .3f) return;
            var washer = agents.FirstOrDefault(a => a != cur && !a.RemoveMe && a.Role == BotRole.Dishwasher && !a.Spec.CleanFloorsOnly);
            if (washer != null) ChargeWasher(washer.Index, seconds, "cook waited for the sink");
        }
        // Tiles where this dishwasher has cost the team time before.
        HashSet<Vector2Int> CostlyTiles()
        {
            var set = new HashSet<Vector2Int>();
            foreach (var key in Manners().CostlyTiles(.12f))
            {
                var c = key.Split(',');
                if (c.Length == 2 && int.TryParse(c[0], out int x) && int.TryParse(c[1], out int z)) set.Add(new Vector2Int(x, z));
            }
            return set;
        }
        string MannersDump() => "MANNERS todayLost=" + dayLost.ToString("F1") + "s wait=" + Manners().WaitSeconds.ToString("F1") + "s " + Manners().Dump() + "\nDIRT todayLost=" + dayDirt.ToString("F1") + "s worst=" + Manners().DirtDump() + "\n";
    }
}
