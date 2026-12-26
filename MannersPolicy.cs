using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace ChefBot
{
    // What the dishwasher costs its teammates, learned per restaurant from measured seconds:
    // which tiles make them lose time when it stands there, and which counters the cook misses
    // while a dirty plate is parked on them. Nothing here names a tile or a counter.
    internal sealed class MannersPolicy
    {
        sealed class Tally { internal float Weight, Lost; }
        readonly Dictionary<string, Tally> tiles = new Dictionary<string, Tally>();
        readonly Dictionary<string, Tally> parks = new Dictionary<string, Tally>();
        readonly Dictionary<string, float> use = new Dictionary<string, float>();
        const float TilePrior = 4f, ParkPrior = 1f, ParkMemory = .85f, UseMemory = 120f;
        internal float WaitSeconds { get; private set; } = 4f;
        internal float LostSeconds { get; private set; }
        internal bool Dirty { get; private set; }
        internal static string Key(int x, int z) => x + "," + z;
        static Tally Of(Dictionary<string, Tally> d, string key) => d.TryGetValue(key, out var t) ? t : d[key] = new Tally();

        // Seconds a teammate lost although it wanted to move, given how far it really got.
        internal static float LostTime(float wantX, float wantZ, float movedX, float movedZ, float toX, float toZ, float elapsed, float speed)
        {
            float want = (float)Math.Sqrt(wantX * wantX + wantZ * wantZ), away = (float)Math.Sqrt(toX * toX + toZ * toZ);
            if (elapsed <= 0 || want < .5f || speed <= 0 || away > 1.1f) return 0;
            // Only somebody ahead can be in the way.
            if (away > .05f && (wantX * toX + wantZ * toZ) / (want * away) < .3f) return 0;
            float share = (movedX * wantX + movedZ * wantZ) / want / (speed * elapsed);
            return share >= .6f ? 0 : elapsed * (1 - Math.Max(0, share) / .6f);
        }
        internal void Stood(string tile, float seconds, float lost)
        {
            if (seconds <= 0) return;
            var t = Of(tiles, tile); float keep = Math.Max(0, 1 - seconds / 240f);
            t.Weight = t.Weight * keep + seconds; t.Lost = t.Lost * keep + Math.Max(0, lost);
            LostSeconds += Math.Max(0, lost); Dirty = true;
        }
        // Expected share of teammate time lost per second spent on this tile, 0..1.
        internal float TileCost(string tile) => tiles.TryGetValue(tile, out var t) ? Math.Min(1, t.Lost / (t.Weight + TilePrior)) : 0;
        internal IEnumerable<string> CostlyTiles(float atLeast) => tiles.Where(p => TileCost(p.Key) >= atLeast).Select(p => p.Key);

        // ---------- dirt ----------
        // Seconds teammates spend on a tile and lose there to dirt. Both fade within minutes, so the picture follows
        // the current service; a tile nobody walks on is worth almost nothing.
        sealed class Traffic { internal double At, Walk, Lost; }
        readonly Dictionary<string, Traffic> traffic = new Dictionary<string, Traffic>();
        const double TrafficMemory = 150; double clock;
        internal void Tick(float seconds) { if (seconds > 0) clock += seconds; }
        void Fade(Traffic t) { double keep = Math.Exp(-(clock - t.At) / TrafficMemory); t.Walk *= keep; t.Lost *= keep; t.At = clock; }
        internal void Walked(string tile, float seconds, float lost)
        {
            if (seconds <= 0) return;
            if (!traffic.TryGetValue(tile, out var t)) traffic[tile] = t = new Traffic { At = clock };
            Fade(t); t.Walk += seconds; t.Lost += Math.Max(0, lost); Dirty = true;
        }
        // Seconds per minute the team is expected to lose while this tile stays dirty.
        internal float DirtCost(string tile)
        {
            if (!traffic.TryGetValue(tile, out var t)) return 0;
            Fade(t); return (float)(Math.Max(t.Lost, .3 * t.Walk) * 60 / TrafficMemory);
        }
        internal string DirtDump() => string.Join(" ", traffic.Keys.ToList().OrderByDescending(DirtCost).Take(5).Select(k => "(" + k + ")=" + Text2(DirtCost(k)) + "s/min"));

        // How much the kitchen uses a counter, watched all the time; it seeds counters never tried.
        internal void Used(string counter, bool busy, float seconds)
        {
            use.TryGetValue(counter, out float old);
            use[counter] = old + ((busy ? 1 : 0) - old) * Math.Min(1, Math.Max(0, seconds) / UseMemory); Dirty = true;
        }
        internal float Use(string counter) => use.TryGetValue(counter, out float u) ? u : 0;
        internal void Parked(string counter, float lost)
        {
            var t = Of(parks, counter); t.Weight = t.Weight * ParkMemory + 1; t.Lost = t.Lost * ParkMemory + Math.Max(0, lost);
            LostSeconds += Math.Max(0, lost); Dirty = true;
        }
        // Seconds the cook is expected to lose when a dirty plate waits here.
        internal float ParkCost(string counter)
        {
            float seed = 6f * Use(counter);
            return parks.TryGetValue(counter, out var t) ? (ParkPrior * seed + t.Lost) / (ParkPrior + t.Weight) : seed;
        }
        // Cheapest counter for the team: own walk plus what the cook is expected to lose.
        internal string Choose(IDictionary<string, float> walk, double explore, double sample)
        {
            if (walk.Count == 0) return null;
            var keys = walk.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
            if (LearningSwitch.On && explore < .08) return keys[Math.Min(keys.Count - 1, (int)(sample * keys.Count))];
            return keys.OrderBy(k => walk[k] + 2f * ParkCost(k)).First();
        }
        internal void Waited(float seconds) { WaitSeconds += .2f * (Math.Max(0, Math.Min(30, seconds)) - WaitSeconds); Dirty = true; }
        internal static float Penalty(float lost) => -Math.Min(1f, .35f * Math.Max(0, lost));

        internal void Save(string path)
        {
            var lines = new List<string> { "manners1\t" + Text(WaitSeconds) + "\t0" };
            lines.AddRange(tiles.Select(p => "tile\t" + p.Key + "\t" + Text(p.Value.Weight) + "\t" + Text(p.Value.Lost)));
            lines.AddRange(parks.Select(p => "park\t" + p.Key + "\t" + Text(p.Value.Weight) + "\t" + Text(p.Value.Lost)));
            lines.AddRange(use.Select(p => "use\t" + p.Key + "\t" + Text(p.Value) + "\t0"));
            foreach (var p in traffic) { Fade(p.Value); if (p.Value.Walk > .05) lines.Add("walk\t" + p.Key + "\t" + Text((float)p.Value.Walk) + "\t" + Text((float)p.Value.Lost)); }
            string temp = path + ".tmp"; File.WriteAllLines(temp, lines);
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            Dirty = false;
        }
        internal static MannersPolicy Load(string path)
        {
            var m = new MannersPolicy(); if (!File.Exists(path)) return m;
            var lines = File.ReadAllLines(path); var head = lines.Length == 0 ? new string[0] : lines[0].Split('\t');
            if (head.Length != 3 || head[0] != "manners1" || !Number(head[1], out float wait)) return m;
            foreach (var line in lines.Skip(1))
            {
                var c = line.Split('\t');
                if (c.Length != 4 || !Number(c[2], out float a) || !Number(c[3], out float b)) return new MannersPolicy();
                if (c[0] == "use") m.use[c[1]] = Math.Min(1, a);
                else if (c[0] == "tile") m.tiles[c[1]] = new Tally { Weight = a, Lost = b };
                else if (c[0] == "park") m.parks[c[1]] = new Tally { Weight = a, Lost = b };
                else if (c[0] == "walk") m.traffic[c[1]] = new Traffic { Walk = a, Lost = b };
                else return new MannersPolicy();
            }
            m.WaitSeconds = Math.Min(30, wait);
            return m;
        }
        internal string Dump() => "tiles=" + string.Join(" ", tiles.Keys.OrderByDescending(TileCost).Take(4).Select(k => "(" + k + ")=" + Text2(TileCost(k))))
            + " counters=" + string.Join(" ", parks.Keys.Union(use.Keys).OrderByDescending(ParkCost).Take(8).Select(k => "(" + k + ")=" + Text2(ParkCost(k)) + "s"));
        static string Text2(float v) => v.ToString("F2", CultureInfo.InvariantCulture);
        static string Text(float v) => v.ToString("R", CultureInfo.InvariantCulture);
        static bool Number(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= 0 && !float.IsInfinity(v);
    }
}
