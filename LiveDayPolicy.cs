using System;
using System.Collections.Generic;
using System.Linq;

namespace ChefBot
{
    // Only confirmed live choices are eligible. Progress consumes the current trace,
    // so a later failure cannot reverse credit earned by earlier successful work.
    internal sealed class LiveDayPolicy
    {
        internal sealed class Trial
        {
            internal int Role, Action;
            internal float[] State;
            internal float At;
        }
        readonly List<Trial> samples = new List<Trial>();
        readonly HashSet<string> portions = new HashSet<string>(), groups = new HashSet<string>(), expired = new HashSet<string>();
        internal readonly int[] Executed = new int[8], Updates = new int[8];
        internal bool Started, Closed;
        internal int Served, Completed, Expired, Stalls, LocalUpdates, TerminalUpdates;
        internal float LocalReward, TerminalReward;
        float now, progressAt, stallAt;
        internal void SetTime(float time) { now = time; }
        // Production progress delays the stall timer without inventing served work.
        internal void WorkProgress() { progressAt=now; }
        // Directly measured outcomes must never re-enter the general service trace.
        internal void Local(int role, float[] state, int action, int mask, float reward, Action<Trial,float> train)
        {
            if (!Started || Closed || action < 0 || action >= 4 || (mask & (1 << action)) == 0
                || float.IsNaN(reward) || float.IsInfinity(reward)) return;
            Executed[role]++;
            if ((mask & (mask-1)) == 0) return;
            reward=Math.Max(-1f,Math.Min(1f,reward));
            train(new Trial {Role=role,State=state,Action=action,At=now},reward);
            Updates[role]++; LocalUpdates++; LocalReward+=reward;
        }
        internal void Record(int role, float[] state, int action, bool alternative)
        {
            if (Closed || (!Started && role != 7)) return;
            Executed[role]++;
            if (!alternative) return;
            samples.RemoveAll(t => now - t.At > 20);
            foreach (var old in samples)
                if (old.Role == role && old.Action == action && old.State.Length == state.Length
                    && !old.State.Where((v,i) => Math.Abs(v - state[i]) > .08f).Any()) return;
            if (samples.Count < 512) samples.Add(new Trial { Role=role, Action=action, State=(float[])state.Clone(), At=now });
        }
        void Credit(float reward, bool terminal, Action<Trial,float> train)
        {
            var recent = samples.Where(t => now - t.At <= 20).ToList();
            foreach (var role in recent.GroupBy(t => t.Role))
                foreach (var t in role)
                {
                    float r = reward / role.Count();
                    train(t,r); Updates[t.Role]++;
                    if (terminal) { TerminalUpdates++; TerminalReward += r; }
                    else { LocalUpdates++; LocalReward += r; }
                }
            samples.Clear();
        }
        internal void Observe(IEnumerable<string> satisfied, IEnumerable<string> completed,
            IEnumerable<string> patienceExpired, bool waiting, Action<Trial,float> train)
        {
            if (!Started || Closed) return;
            int served=0, done=0, failed=0;
            foreach(var key in satisfied) if(portions.Add(key)) { Served++; served++; }
            foreach(var key in completed) if(groups.Add(key)) { Completed++; done++; }
            foreach(var key in patienceExpired) if(expired.Add(key)) { Expired++; failed++; }
            // Positive observations settle first; an unrelated expiry in the same frame
            // cannot turn those decisions into unsuccessful ones.
            if(served+done>0) { Credit(Math.Min(1f,served*.35f+done*.5f),false,train); progressAt=now; }
            if(failed>0) Credit(-.5f,false,train);
            else if(waiting && now-progressAt>=20 && now-stallAt>=20)
            { Stalls++; stallAt=now; Credit(-.15f,false,train); }
        }
        internal bool Finish(bool win, bool loss, bool practice, Action<Trial,float> train)
        {
            if (Closed || !Started || practice || win == loss) return false;
            Closed = true;
            Credit(win ? .2f : -.2f,true,train);
            return true;
        }
        internal string Telemetry => "served="+Served+" completed="+Completed+" expired="+Expired+" stalls="+Stalls
            +" local="+LocalUpdates+"/"+LocalReward.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture)
            +" terminal="+TerminalUpdates+"/"+TerminalReward.ToString("0.###",System.Globalization.CultureInfo.InvariantCulture);
    }
}
