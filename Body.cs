using System;
using System.Collections.Generic;
using System.Linq;
using Controllers;
using Kitchen;
using Kitchen.Layouts;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    /// <summary>The bot's "hands and feet": what inputs it wants to press this frame.</summary>
    public class Body
    {
        public Vector2 MoveWorld;   // desired world-space direction (x,z), magnitude 0..1
        public bool Grab;           // hold grab button (interact 1)
        public bool Act;            // hold act button (interact 2)
        public bool Active;
        public bool Ready;          // press 'ready up' (interact 3) once

        public void Reset()
        {
            MoveWorld = Vector2.zero;
            Grab = false;
            Act = false;
            Ready = false;
        }

        static (Vector3 up, Vector3 right) CameraVectors()
        {
            Camera main = Camera.main;
            bool has = main != null;
            Vector3 up = Vector3.ProjectOnPlane(has ? main.transform.forward : Vector3.forward, Vector3.up).normalized;
            Vector3 right = Vector3.ProjectOnPlane(has ? main.transform.right : Vector3.right, Vector3.up).normalized;
            return (up, right);
        }

        public InputState ToInputState()
        {
            InputState s = InputState.Neutral;
            if (MoveWorld.sqrMagnitude > 0.0001f)
            {
                var (up, right) = CameraVectors();
                var d = new Vector3(MoveWorld.x, 0f, MoveWorld.y);
                // Movement = up * y + right * x  (see PlayerWalkingComponent)  =>  invert with dot products
                s.Movement = new Vector2(Vector3.Dot(d, right), Vector3.Dot(d, up));
            }
            s.GrabAction = Grab ? ButtonState.Held : ButtonState.Up;
            s.InteractAction = Act ? ButtonState.Held : ButtonState.Up;
            s.SecondaryAction1 = Ready ? ButtonState.Held : ButtonState.Up;
            return s;
        }
    }

    /// <summary>Tile-grid pathfinding over the kitchen layout.</summary>
    public class Nav
    {
        struct TileInfo { public int Room; public RoomType Type; public CLayoutRoomTile Raw; }

        readonly Dictionary<Vector2Int, TileInfo> tiles = new Dictionary<Vector2Int, TileInfo>();
        readonly HashSet<Vector2Int> kitchenCells = new HashSet<Vector2Int>();
        readonly Dictionary<(Vector2Int, Vector2Int), bool> crossings = new Dictionary<(Vector2Int, Vector2Int), bool>();
        Func<Vector3, bool> isBlocked;
        public Func<Vector3, Vector3, bool> CanReach;   // the game's own 'can this tile interact with that tile' rule

        public static Vector2Int Cell(Vector3 p) => new Vector2Int(Mathf.RoundToInt(p.x), Mathf.RoundToInt(p.z));
        public static Vector3 Center(Vector2Int c) => new Vector3(c.x, 0f, c.y);

        // Stable navigation topology; never consult dynamic appliance/customer blockers.
        public string RouteTopology()
        {
            var text = new System.Text.StringBuilder();
            foreach (var pair in tiles.OrderBy(p => p.Key.x).ThenBy(p => p.Key.y))
            {
                var c = pair.Key; var t = pair.Value;
                text.Append(c.x).Append(',').Append(c.y).Append(':').Append((int)t.Type).Append(':').Append(t.Room).Append(':');
                foreach (var d in Dirs) text.Append(t.Raw.Reachability[d.x, d.y] ? '1' : '0');
                text.Append(';');
            }
            foreach (var pair in crossings.OrderBy(p => p.Key.Item1.x).ThenBy(p => p.Key.Item1.y)
                .ThenBy(p => p.Key.Item2.x).ThenBy(p => p.Key.Item2.y))
                text.Append(pair.Key.Item1).Append('>').Append(pair.Key.Item2).Append(pair.Value ? 'd' : 'w').Append(';');
            return text.ToString();
        }
        public int TileCount => tiles.Count;
        public bool IsKitchen(Vector3 position) => kitchenCells.Contains(Cell(position));
        // An Unassigned room is an ordinary room inside the building that has no use yet; its doors are often the short way.
        bool OutsideCell(Vector2Int c) => !tiles.TryGetValue(c, out var t)
            || t.Type == RoomType.NoRoom || t.Type == RoomType.FrontEntrance || t.Type == RoomType.Garden;
        public bool IsOutside(Vector3 position) => OutsideCell(Cell(position));
        public bool IsDining(Vector3 position) => tiles.TryGetValue(Cell(position), out var t) && t.Type == RoomType.Dining;
        public List<Vector2Int> RoomCells() => tiles.Where(kv => kv.Value.Type != RoomType.NoRoom).Select(kv => kv.Key).ToList();

        public Vector2 SafeMotion(Vector3 me, Vector2 move, IReadOnlyList<Vector3> customers, bool service, bool allowKitchen = false)
        {
            if (service && !IsOutside(me))
            {
                var next = new Vector3(me.x + move.x * 0.15f, 0, me.z + move.y * 0.15f);
                if (IsOutside(next) || (!allowKitchen && !IsKitchen(me) && IsKitchen(next) && Walkable(Cell(next)))) return Vector2.zero;
            }
            // Never lean into a guest, but slide past: stopping dead between two seated
            // guests left a bot standing there for the rest of the day.
            float full = move.magnitude;
            for (int pass = 0; pass < 2; pass++)
                foreach (var customer in customers)
                {
                    var toward = new Vector2(customer.x - me.x, customer.z - me.z);
                    float distance = toward.magnitude;
                    if (distance >= 0.9f || distance < 0.001f || Vector2.Dot(toward, move) <= 0.04f) continue;
                    toward /= distance;
                    move -= toward * Vector2.Dot(toward, move);
                }
            if (move.magnitude < full * 0.2f) return Vector2.zero;
            foreach (var customer in customers)
            {
                var toward = new Vector2(customer.x - me.x, customer.z - me.z);
                if (toward.sqrMagnitude < 0.81f && Vector2.Dot(toward, move) > 0.04f) return Vector2.zero;
            }
            return move.normalized * full;
        }

        public void Rebuild(DynamicBuffer<CLayoutRoomTile> buf, Func<Vector3, bool> blocked,
            DynamicBuffer<CLayoutFeature> features)
        {
            tiles.Clear();
            kitchenCells.Clear();
            crossings.Clear();
            for (int i = 0; features.IsCreated && i < features.Length; i++)
            {
                var feature = features[i];
                var a = Cell(feature.Tile1);
                var b = Cell(feature.Tile2);
                // A serving hatch allows interaction through the wall, never walking.
                crossings[(a, b)] = crossings[(b, a)] = feature.Type.IsDoor();
            }
            isBlocked = blocked;
            for (int i = 0; i < buf.Length; i++)
            {
                var t = buf[i];
                tiles[Cell(t.Position)] = new TileInfo { Room = t.RoomID, Type = t.Type, Raw = t };
                if (t.Type == RoomType.Kitchen) kitchenCells.Add(Cell(t.Position));
            }
        }

        readonly Dictionary<Vector2Int, float> tempBlocked = new Dictionary<Vector2Int, float>();
        public void BlockTemp(Vector2Int c, float seconds) { tempBlocked[c] = Time.realtimeSinceStartup + seconds; }
        public void ClearTempBlocks() { tempBlocked.Clear(); }

        public bool Walkable(Vector2Int c)
        {
            if (tempBlocked.TryGetValue(c, out float until) && until > Time.realtimeSinceStartup) return false;
            if (!tiles.TryGetValue(c, out var t)) return false;
            if (t.Type == RoomType.NoRoom) return false;
            if (isBlocked != null && isBlocked(Center(c))) return false;
            return true;
        }

        internal bool CanStep(Vector2Int from, Vector2Int to)
        {
            if (!tiles.TryGetValue(to, out var b) || !Walkable(to)) return false;
            // A bot nudged one cell off the recorded layout can step back in.
            if (!tiles.TryGetValue(from, out var a)) return !OutsideCell(to);
            if (crossings.TryGetValue((from, to), out bool door)) return door;
            if (a.Room == b.Room) return true;
            int dx = to.x - from.x, dz = to.y - from.y;
            return a.Raw.Reachability[dx, dz];
        }

        static readonly Vector2Int[] Dirs = { new Vector2Int(1, 0), new Vector2Int(-1, 0), new Vector2Int(0, 1), new Vector2Int(0, -1) };

        /// <summary>BFS from start to any goal cell. Returns list of cell centres (excluding the start). Null when unreachable.</summary>
        public List<Vector3> Path(Vector3 from, HashSet<Vector2Int> goals, HashSet<Vector2Int> extraBlocked = null, bool leaveKitchenOnly = false)
        {
            var start = Cell(from);
            if (goals.Contains(start) && (extraBlocked == null || !extraBlocked.Contains(start))) return new List<Vector3>();
            // Only an explicit exterior task (such as the outside bin) may leave the building.
            bool outdoorTask = !leaveKitchenOnly && goals.Count > 0 && goals.All(OutsideCell);
            var prev = new Dictionary<Vector2Int, Vector2Int>();
            var q = new Queue<Vector2Int>();
            q.Enqueue(start);
            prev[start] = start;
            Vector2Int found = default;
            bool ok = false;
            int guard = 0;
            while (q.Count > 0 && guard++ < 6000)
            {
                var cur = q.Dequeue();
                foreach (var d in Dirs)
                {
                    var n = cur + d;
                    if (prev.ContainsKey(n)) continue;
                    if (extraBlocked != null && extraBlocked.Contains(n)) continue;
                    if (!outdoorTask && OutsideCell(n) && !OutsideCell(cur)) continue;
                    if (leaveKitchenOnly && kitchenCells.Contains(n) && !kitchenCells.Contains(cur)) continue;
                    if (!CanStep(cur, n)) continue;
                    prev[n] = cur;
                    if (goals.Contains(n)) { found = n; ok = true; break; }
                    q.Enqueue(n);
                }
                if (ok) break;
            }
            if (!ok) return null;
            var path = new List<Vector3>();
            var c = found;
            while (c != start) { path.Add(Center(c)); c = prev[c]; }
            path.Reverse();
            return path;
        }

        // Service traffic stays outside the kitchen. A misplaced server may leave,
        // but cannot cross back into it after reaching the dining room.
        public List<Vector3> ServicePath(Vector3 from, HashSet<Vector2Int> goals, bool allowKitchen = false,
            HashSet<Vector2Int> extraBlocked = null)
        {
            var outside = new HashSet<Vector2Int>(goals);
            outside.ExceptWith(kitchenCells);
            outside.RemoveWhere(OutsideCell);
            if (extraBlocked != null) outside.ExceptWith(extraBlocked);
            var blocked = extraBlocked == null ? new HashSet<Vector2Int>() : new HashSet<Vector2Int>(extraBlocked);
            if (!kitchenCells.Contains(Cell(from))) blocked.UnionWith(kitchenCells);
            var path = outside.Count == 0 ? null : Path(from, outside, blocked, leaveKitchenOnly: true);
            if (path != null || !allowKitchen) return path;
            var fallback = new HashSet<Vector2Int>(goals);
            fallback.RemoveWhere(OutsideCell);
            if (extraBlocked != null) fallback.ExceptWith(extraBlocked);
            return fallback.Count == 0 ? null : Path(from, fallback, extraBlocked);
        }

        /// <summary>Walkable cells orthogonally adjacent to a target position (where the bot may stand to use it).</summary>
        public string Describe(Vector2Int c)
        {
            if (!tiles.TryGetValue(c, out var t)) return $"{c}:notile";
            return $"{c}:{t.Type}/room{t.Room}/feat{t.Raw.HasFeature}/blocked{(isBlocked != null && isBlocked(Center(c)))}";
        }

        public List<Vector2Int> StandingCells(Vector3 target, bool filtered = true)
        {
            var res = new List<Vector2Int>();
            var t = Cell(target);
            foreach (var d in Dirs)
            {
                var c = t + d;
                if (!Walkable(c)) continue;
                // only tiles from which the game lets us reach the target (counters can act as walls between rooms)
                if (filtered && CanReach != null && !CanReach(Center(c), Center(t))) continue;
                res.Add(c);
            }
            return res;
        }
    }
}
