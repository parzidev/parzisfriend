using System;
using System.Collections.Generic;

namespace ChefBot
{
    // Outcomes require an observed dish or processing of the identified reserve.
    // Disappearing stock and the eventual day result are not evidence of usefulness.
    internal sealed class RareReservePolicy
    {
        internal const int Wait = 0, Prepare = 1, Capacity = 8;
        sealed class Trial
        {
            internal float[] State;
            internal int Action;
            internal bool Made, Scored;
            internal string Cut;
            internal float At;
        }
        readonly List<Trial> trials = new List<Trial>();
        readonly HashSet<string> contexts = new HashSet<string>();
        Trial preparing;
        bool active, stocked;
        int stockRevision, updates;
        float nextChoice;
        internal int Samples => trials.Count;
        internal void Begin()
        {
            trials.Clear(); contexts.Clear(); preparing = null; updates=0;
            active = true; stocked = false; stockRevision = 0; nextChoice = float.NegativeInfinity;
        }
        internal void ObserveStock(bool present)
        {
            if (!active) return;
            if (stocked && !present) stockRevision++;
            stocked = present;
        }
        internal bool Choose(TrainingNet net, int orders, int spaces, int queue, int hobSteps,
            int sourceSteps, float now, double explore, double sample, out int selected)
        {
            selected = Wait;
            if (!active || preparing != null || trials.Count >= Capacity || now < nextChoice) return false;
            string context = Math.Min(8,orders)+":"+Math.Min(8,spaces)+":"+Math.Min(8,queue)
                +":"+Math.Min(5,hobSteps/4)+":"+Math.Min(5,sourceSteps/4)+":"+stockRevision;
            if (!contexts.Add(context)) return false;
            var state = new[] { Math.Min(1f, orders / 8f), Math.Min(1f, spaces / 8f),
                Math.Min(1f, queue / 8f), Math.Min(1f, hobSteps / 20f), Math.Min(1f, sourceSteps / 20f),
                Math.Min(1f, stockRevision / 8f) };
            selected = net.Choose(state, 3, explore, sample);
            var trial = new Trial { State = state, Action = selected, At=now };
            trials.Add(trial);
            if (selected == Prepare) preparing = trial;
            nextChoice = now + 15f;
            return true;
        }
        internal bool CompletePreparation(bool made, string cut = null)
        {
            if (preparing == null) return false;
            preparing.Made = made; preparing.Cut=cut; preparing = null;
            if (made) stocked = true;
            return true;
        }
        void Score(TrainingNet net, Trial trial, float now)
        {
            if (!LearningSwitch.On) { trial.Scored = true; return; }
            // Both alternatives use measured latency to their next real useful event.
            // Bounded evidence: unresolved/old choices remain neutral.
            float delay=now-trial.At;
            if(delay<0 || delay>60) { trial.Scored=true; return; }
            float reward=Math.Max(-.35f,Math.Min(.35f,(30f-delay)/85f));
            trial.Scored=true;
            if(Math.Abs(reward)<.001f) return;
            net.LearnChoice(0,trial.State,trial.Action,reward);
            net.ShowEvent(trial.State,trial.Action,reward>0 ? 3 : -3); updates++;
        }
        internal void ObserveUse(TrainingNet net, string cut, float now)
        {
            if(!active || cut==null) return;
            foreach(var trial in trials)
                if(!trial.Scored && trial.Action==Prepare && trial.Made && trial.Cut==cut)
                    Score(net,trial,now);
        }
        internal void ObserveDish(TrainingNet net, float now)
        {
            if(!active) return;
            // A dish is one outcome, not one reward for every earlier wait.
            for(int i=trials.Count-1;i>=0;i--)
                if(!trials[i].Scored && trials[i].Action==Wait)
                { Score(net,trials[i],now); break; }
            foreach(var trial in trials) if(trial.Action==Wait) trial.Scored=true;
        }
        internal bool Finish(TrainingNet net, bool won)
        {
            if (!active) return false;
            active=false; preparing=null;
            return updates>0;
        }
    }
}
