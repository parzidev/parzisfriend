namespace ChefBot
{
    public static class WastePolicy
    {
        public static bool Bag(int id) => id == -1660145659 || id == 895813906;
        public static bool Remains(int id) => id == 348289471 || id == -1527669626;
        public static bool Burnt(int id) => id == -1960690485 || id == -263299406;
        // Only disposable items. Burned pans, tins and trays have a recovery recipe.
        public static bool Scrap(int id)
        {
            switch (id)
            {
                case 1075166571: // corn husk
                case -1724190260: // fish bones
                case -1955934157: // steak bone
                case -777417645: // turkey bones
                case -1931641307: // disposable rubbish
                case -263299406: // burned bread
                case -1960690485: // burned food
                case 936242560: case 9768533: case -1063655063: case 320607572:
                case 958173724: case 469714996: case -1755371377:
                    return true;
                default: return false;
            }
        }

        public static bool CanDiscard(int item, bool outside, bool room)
            => room && (outside ? Bag(item) : Scrap(item) || Remains(item));
    }
}
