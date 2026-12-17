namespace ChefBot
{
    public static class PlatePolicy
    {
        public static bool Urgent(int ready, bool pendingMeals) => ready == 0 || (pendingMeals && ready <= 2);
        public static bool CanReturn(int held, int provided, int available, int maximum, bool preventsReturns)
            => held != 0 && held == provided && !preventsReturns && maximum > 0 && available < maximum;
        public static bool MayCollect(bool dirty, bool clean, bool occupiedWithFood) => !occupiedWithFood && (dirty || clean);
    }
}
