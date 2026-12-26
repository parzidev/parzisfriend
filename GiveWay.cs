using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    // Two bots in one aisle. The code only knows how to leave, wait or turn to something else and how long each
    // took. Who gives way in which situation is learned from that time (MethodMemory "aisle:...").
    public partial class ChefBotSystem
    {
        sealed class WayAsk { internal int From; internal float Until, At, Paused; internal HashSet<(int x, int z)> Route; internal Vector2Int? Goal; internal List<Vector3> Path;
            internal HashSet<(int x, int z)> Through; }   // the only way out leads over the tiles of the one who asks
        readonly Dictionary<int, WayAsk> wayAsks = new Dictionary<int, WayAsk>();
        sealed class WayTrial { internal string Context, Way; internal BotAgent Other; internal float At, Paused, Displaced; internal int Owner; }
        readonly Dictionary<int, WayTrial> wayTrials = new Dictionary<int, WayTrial>();
        static (int x, int z) Spot(Vector3 p) { var c = Nav.Cell(p); return (c.x, c.y); }

        BotAgent BotOn(Vector3 point) => agents.FirstOrDefault(a => a != cur && !a.RemoveMe && HasInteractionPosition(a.Me) && FlatDistance(PosOf(a.Me), point) < .49f);
        BotAgent NextInTheWay(List<Vector3> path, int from, int look, out int at)
        {
            for (at = from; at < path.Count && at < from + look; at++) { var other = BotOn(path[at]); if (other != null) return other; }
            return null;
        }
        // A cook in the middle of a dish is not pushed away from it: that would spoil the dish, not just cost time.
        bool CanLeave(BotAgent a, BotAgent asker) => a.Role == BotRole.Dishwasher ? HelpRules.HelperLeaves(CarriesHelp(a), asker != null && HeldBy(asker.Me) != Entity.Null) : (HeldBy(a.Me) == Entity.Null && !a.Body.Act && !a.Body.Grab
            && !aheadJobs.Any(j => j.Owner == a.Index && !j.Parked && j.Burn > 0 && j.BurnsIn(Now) < 8));   // on the way to food that would burn
        WayTrial BeginWay(BotAgent other, string who, bool elsewhere)
        {
            string context = WayRules.Context(who, MyHeld() != Entity.Null, other.Body.Act || HeldBy(other.Me) != Entity.Null);
            var ways = WayRules.Ways(CanLeave(other, cur), elsewhere); var guess = ways.Select(WayRules.Guess).ToList();
            string way = ways[Methods().ChooseMeasured(context, ways, guess, .5)];
            Log("WAY " + cur.Name + " meets " + other.Name + " at " + Nav.Cell(PosOf(other.Me)) + ": " + way + " " + string.Join("; ", Methods().Lines(context)));
            return new WayTrial { Context = context, Way = way, Other = other, At = Now, Paused = pausedTotal, Owner = cur.Index };
        }
        void EndWay(WayTrial t, bool ok)
        {
            float mine = Now - t.At - (pausedTotal - t.Paused);
            if (cur != null && cur.Role == BotRole.Cook && helpFor.ContainsKey(t.Other.Index)) AddStanding(mine);   // the helper pays for being in the way
            Methods().Observe(t.Context, t.Way, WayRules.Cost(mine, t.Displaced), ok); SaveMethods();
            Log("WAY result " + t.Way + " seconds=" + mine.ToString("F1") + " ok=" + ok + " " + string.Join("; ", Methods().Lines(t.Context)));
        }
        void Ask(BotAgent other, IEnumerable<Vector3> route, WayTrial trial)
        {
            if (!wayAsks.TryGetValue(other.Index, out var ask) || Now > ask.Until || ask.From != cur.Index)
                wayAsks[other.Index] = ask = new WayAsk { From = cur.Index, At = Now, Paused = pausedTotal };
            ask.Until = Now + 1f; ask.Route = new HashSet<(int x, int z)>(route.Select(Spot)) { Spot(MyPos) };
            trial.Displaced = Now - ask.At - (pausedTotal - ask.Paused);
        }
        // Stand clear of a tile so that whoever is on it can get out.
        void StandClear(Vector3 clear)
        {
            var d = new Vector2(clear.x - MyPos.x, clear.z - MyPos.z);
            body.MoveWorld = d.magnitude < .12f ? Vector2.zero : d.normalized;
        }
        // Part of every step the cook walks. True = this frame is spent on letting the other one out.
        bool CookMeets(List<Vector3> path, int wp, bool stalled)
        {
            if (cur == null || cur.Role != BotRole.Cook) return false;
            var other = NextInTheWay(path, wp, 4, out int at); wayTrials.TryGetValue(cur.Index, out var trial);
            if (other == null) { if (trial != null) { wayTrials.Remove(cur.Index); EndWay(trial, true); } return false; }
            if (trial != null && trial.Other != other) { wayTrials.Remove(cur.Index); EndWay(trial, true); trial = null; }
            if (trial == null) wayTrials[cur.Index] = trial = BeginWay(other, "cook", false);
            float spent = Now - trial.At - (pausedTotal - trial.Paused);
            if (spent > 8f) return false;
            // Nothing moved: the other way gets its turn, the first one is remembered as slow.
            if (trial.Way == "wait" && spent > 4f && CanLeave(other, cur))
            {
                EndWay(trial, false);
                wayTrials[cur.Index] = trial = new WayTrial { Context = trial.Context, Way = "yield", Other = other, At = Now, Paused = pausedTotal, Owner = cur.Index };
            }
            if (trial.Way == "yield") Ask(other, path.Skip(wp), trial);
            // The other one can only get out past us: step back first, or both stand there for good.
            if (trial.Way == "yield" && wayAsks.TryGetValue(other.Index, out var ask) && ask.From == cur.Index && ask.Through != null)
            {
                var others = MovementTraffic(); others.UnionWith(ServerTraffic());
                var back = WayRules.Exit(Spot(MyPos), ask.Through, (from, to) => nav.CanStep(new Vector2Int(from.x, from.z), new Vector2Int(to.x, to.z)),
                    c => others.Contains(new Vector2Int(c.x, c.z)) || nav.IsOutside(Nav.Center(new Vector2Int(c.x, c.z))));
                if (!ask.Through.Contains(Spot(MyPos))) { StandClear(Nav.Center(Nav.Cell(MyPos))); return true; }
                if (back != null) { StandClear(Nav.Center(new Vector2Int(back[0].x, back[0].z))); return true; }
            }
            if (at != wp || !stalled) return false;
            StandClear(wp > 0 ? path[wp - 1] : Nav.Center(Nav.Cell(MyPos)));
            return true;
        }
        void CookWalkEnds(bool arrived)
        {
            if (cur == null || !wayTrials.TryGetValue(cur.Index, out var trial)) return;
            wayTrials.Remove(cur.Index); EndWay(trial, arrived);
        }

        // A plate trip that got stuck behind somebody. R = the way is free, go on; false = take another station.
        List<Vector3> WayTo(Appl target) => nav.Path(MyPos, new HashSet<Vector2Int>(nav.StandingCells(target.Pos)), occupiedSeats);
        BotAgent InTheWay(Appl target, out List<Vector3> path) { path = WayTo(target); return path == null ? null : NextInTheWay(path, 0, 8, out _); }
        IEnumerable<int> SettleAisle(Appl target, WayTrial trial)
        {
            string previous = Status; Status = "Waiting for " + trial.Other.Name; float since = Now, paused = pausedTotal, limit = trial.Way == "yield" ? 4f : 8f;
            var clear = Nav.Center(Nav.Cell(MyPos)); R = false;
            while (Now - since - (pausedTotal - paused) < limit)
            {
                if (InTheWay(target, out var path) == null) { R = path != null; break; }
                if (trial.Way == "yield" && CanLeave(trial.Other, cur)) Ask(trial.Other, path, trial);
                StandClear(clear); yield return 0;
            }
            body.MoveWorld = Vector2.zero; Status = previous;
        }

        // Applied after the bot's own decision for this frame.
        bool GiveWay(BotAgent a, out Vector2 move)
        {
            move = Vector2.zero;
            if (!wayAsks.TryGetValue(a.Index, out var ask)) return false;
            var asker = agents.FirstOrDefault(x => x.Index == ask.From && HasInteractionPosition(x.Me));
            if (Now > ask.Until || !CanLeave(a, asker)) { wayAsks.Remove(a.Index); return false; }
            var here = Spot(MyPos);
            // Whoever asked has walked into the way out in the meantime: look again.
            bool shut = ask.Through == null && asker != null && ask.Path != null && ask.Path.Take(2).Any(p => FlatDistance(p, PosOf(asker.Me)) < .64f);
            if (ask.Goal == null || shut || (ask.Through == null && ask.Route.Contains((ask.Goal.Value.x, ask.Goal.Value.y))))
            {
                var taken = MovementTraffic(); taken.UnionWith(ServerTraffic()); bool through = false;
                if (asker != null && ask.Path != null) foreach (var p in ask.Path.Take(2)) if (FlatDistance(p, PosOf(asker.Me)) < .64f) taken.Add(Nav.Cell(p));
                var steps = WayRules.Exit(here, ask.Route, (from, to) => nav.CanStep(new Vector2Int(from.x, from.z), new Vector2Int(to.x, to.z)),
                    c => taken.Contains(new Vector2Int(c.x, c.z)) || nav.IsOutside(Nav.Center(new Vector2Int(c.x, c.z))));
                if (steps == null && asker != null)
                {
                    // Nothing on this side: out past the one who asks, who steps back meanwhile.
                    taken = MovementTraffic(); taken.UnionWith(ServerTraffic()); taken.Remove(Nav.Cell(PosOf(asker.Me))); through = true;
                    steps = WayRules.Exit(here, ask.Route, (from, to) => nav.CanStep(new Vector2Int(from.x, from.z), new Vector2Int(to.x, to.z)),
                        c => taken.Contains(new Vector2Int(c.x, c.z)) || nav.IsOutside(Nav.Center(new Vector2Int(c.x, c.z))));
                }
                if (steps == null) return false;
                ask.Through = through ? new HashSet<(int x, int z)>(steps) { here } : null;
                ask.Path = steps.Select(c => Nav.Center(new Vector2Int(c.x, c.z))).ToList();
                var end = steps[steps.Count - 1]; ask.Goal = new Vector2Int(end.x, end.z);
                Log("WAY " + a.Name + " leaves " + here + " for " + ask.Goal.Value + (through ? ", past " + asker.Name + " who steps back" : ""));
            }
            while (ask.Path.Count > 0 && FlatDistance(ask.Path[0], MyPos) < .03f) ask.Path.RemoveAt(0);
            if (ask.Path.Count == 0) return true;   // stay clear until the other one is through
            if (ask.Through != null && asker != null && FlatDistance(ask.Path[0], PosOf(asker.Me)) < .64f) return true;   // not free yet
            move = new Vector2(ask.Path[0].x - MyPos.x, ask.Path[0].z - MyPos.z).normalized;
            return true;
        }
    }
}
