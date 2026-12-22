using System;

namespace ChefBot
{
    // One sample per completed process. A missing item, a failed walk or an
    // interrupted placement is not evidence for or against a cooking method.
    internal sealed class MeatDecision
    {
        internal const int Raw = 1306214641, Chopped = 1005005768;
        internal const int CookProcess = 1972879238, ChopProcess = 2087693779;
        internal const int Cook = 0, Chop = 1;
        internal readonly int Action, Target;
        internal readonly float[] State;
        internal bool Scored { get; private set; }

        internal static bool Steak(int id) => id == 1936140106 || id == 744193417 || id == -1631681807;
        // Doneness variants share one ingredient. A standing quota for each
        // stage consumes the previous stage and continuously refills it.
        internal static bool AllowPrep(int item, bool manual)
            => manual || (item != Raw && !Steak(item));
        internal const int Rare = 1936140106;
        internal static bool CanReserveRare(int needed, int ready, bool looseCut, int kitchenSpaces)
            => ready >= needed && !looseCut && kitchenSpaces >= 2;

        internal static bool CanChoose(int source, int target, int process, bool preparingStock,
            bool orders, bool queue, bool disposal, int freeCounters) =>
            source == Raw && process == CookProcess && Steak(target) && preparingStock && !orders
            && !queue && disposal && freeCounters >= 2;

        internal MeatDecision(TrainingNet net, int target, float hobDistance, float counterDistance,
            float freeFraction, bool allowAlternative)
        {
            Target = target;
            State = new[] { Steak(target) ? 1f : 0f, target == Chopped ? 1f : 0f,
                1f/(1f+hobDistance), 1f/(1f+counterDistance), Math.Max(0,Math.Min(1,freeFraction)) };
            // No random action inserted for footage. In service the recipe
            // constrains the action. During safe stock prep both scores compete.
            int mask = allowAlternative ? 3 : 1 << (target == Chopped ? Chop : Cook);
            Action = net.Choose(State, mask, .999, 0);
        }

        internal bool Observe(TrainingNet net, int bot, int actual, out int points)
        {
            points = 0;
            if (Scored || (Action == Chop ? actual != Chopped : !Steak(actual))) return false;
            if (actual != Target && !(Steak(Target) && actual == Chopped)) return false;
            Scored = true;
            points = actual == Target ? 10 : -10;
            net.LearnChoice(bot, State, Action, points / 10f);
            net.ShowEvent(State, Action, points);
            return true;
        }
    }
}
