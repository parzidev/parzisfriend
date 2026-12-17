using System.Collections.Generic;

namespace ChefBot
{
    // PlateUp item identities are stable game-data IDs, not translated display names.
    public static class TacoPrep
    {
        public const int PortionsPerTray = 4;

        public static int TraysNeeded(int demand, int portions) =>
            PortionPlan<bool>.BatchCount(demand, portions, PortionsPerTray);

        public const int Individual = 244927287;
        public const int Tray = -319704939;
        public const int EmptyTray = -1190642520;
        public const int Tortilla = 111245472;
        public const int Meat = 177461183;
        public const int Cheese = 263830100;
        public const int Buffet = -773196462;

        public static bool PreferBuffet(int waitingGroups, bool buffetFree) => buffetFree && waitingGroups != 1;

        public static bool WantsCheese(IEnumerable<int> components, int extraId)
        {
            if (extraId == Cheese || extraId == -755280170) return true;
            foreach (int component in components)
                if (component == Cheese || component == -755280170) return true;
            return false;
        }

        public static bool IsComplete(int item, IEnumerable<int> components)
        {
            var set = new HashSet<int>(components);
            return item == Tray && set.Contains(EmptyTray) && set.Contains(Tortilla) && set.Contains(Meat);
        }

        public static bool MatchesVariant(int item, IEnumerable<int> components, bool cheese)
        {
            var set = new HashSet<int>(components);
            if (item != Tray || !set.Contains(EmptyTray) || !set.Contains(Tortilla) || !set.Contains(Meat) || set.Contains(Cheese) != cheese) return false;
            foreach (int component in set)
                if (component != 0 && component != EmptyTray && component != Tortilla && component != Meat && !(cheese && component == Cheese)) return false;
            return true;
        }
    }
}
