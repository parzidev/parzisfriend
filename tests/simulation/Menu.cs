namespace ChefBot
{
    // 19 Base entries with non-empty menus in the local 1.6.1 dish dump,
    // plus Beef Wellington. These are synthetic workload profiles, not a recipe
    // engine. Prep includes handling. Cook and burn are representative stages
    // in seconds, not measured end-to-end service times. Batch is portion yield.
    internal sealed class Menu
    {
        internal readonly string Name;
        internal readonly bool UsesPlates;
        internal readonly int DishId, Stations, PrepTicks, CookTicks, BurnTicks, Batch, Variants;

        Menu(int id, string name, bool plates, int stations, int prep, int cook, int burn, int batch, int variants)
        {
            DishId = id; Name = name; UsesPlates = plates; Stations = stations;
            PrepTicks = prep; CookTicks = cook; BurnTicks = burn; Batch = batch; Variants = variants;
        }

        static readonly Menu[] Profiles = {
            new Menu(16318784,    "coffee",         false, 3, 1,  3,  0, 1, 3),
            new Menu(-959076098,  "steak",          true,  3, 1,  5,  5, 1, 3),
            new Menu(506626805,   "tacos",          false, 3, 3,  2,  2, 4, 2),
            new Menu(550743424,   "pizza",          true,  2, 6,  8,  8, 4, 2),
            new Menu(-1778969928, "burger",         true,  3, 2,  2,  3, 1, 2),
            new Menu(1356267749,  "salad",          true,  3, 4,  0,  0, 1, 2),
            new Menu(1743900205,  "fish",           true,  3, 1,  4,  5, 1, 2),
            new Menu(1626323920,  "hotdog",         true,  3, 2,  3,  3, 1, 2),
            new Menu(-2075899,    "breakfast",      true,  3, 2,  3,  4, 1, 3),
            new Menu(-133939790,  "pie",            true,  2, 4,  5, 20, 1, 3),
            new Menu(1551533879,  "turkey",         true,  2, 1, 20, 10, 4, 1),
            new Menu(367917843,   "dumplings",      true,  3, 5,  3,  6, 1, 1),
            new Menu(-1653221873, "stir_fry",       true,  3, 6,  2, 10, 1, 3),
            new Menu(1764920765,  "pomodoro",       true,  3, 5,  7,  5, 1, 2),
            new Menu(544487102,   "fajitas",        false, 3, 4,  3,  3, 1, 2),
            new Menu(-1272159363, "sandwich",       false, 3, 5,  0,  0, 1, 3),
            new Menu(934171642,   "sundae",         false, 2, 4,  0,  0, 1, 3),
            new Menu(1113735761,  "cakes",          false, 2, 6,  5,  8, 4, 3),
            new Menu(-1528287489, "birthday_cake",  false, 2, 5,  8,  8, 4, 1),
            new Menu(330865089,   "wellington",     true,  2, 7,  9,  7, 1, 1)
        };
        internal static int Count => Profiles.Length;
        internal static Menu ForSeed(int seed) => Profiles[(seed % Count + Count) % Count];
    }
}
