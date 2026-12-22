namespace ChefBot
{
    public static class PlatePolicy
    {
        public static bool StartDishwasher(int loaded, int capacity, int ready, int unplated)
            => loaded > 0 && capacity > 0 && (loaded >= capacity || ready == 0 || ready < unplated);

        // Fill while another dirty dish can be collected; otherwise waiting cannot improve this load.
        public static bool StartDishwasher(int loaded, int capacity, int ready, int unplated, bool moreDirty)
            => loaded > 0 && capacity > 0
                && (StartDishwasher(loaded, capacity, ready, unplated) || !moreDirty);

        public static bool Urgent(int ready, bool pendingMeals) => ready == 0 || (pendingMeals && ready <= 2);
        public static bool CanReturn(int held, int provided, int available, int maximum, bool preventsReturns)
            => held != 0 && held == provided && !preventsReturns && maximum > 0 && available < maximum;
        public static bool MayCollect(bool dirty, bool clean, bool occupiedWithFood) => !occupiedWithFood && (dirty || clean);
        // A failed deposit can mean a busy machine, not a blocked walking lane.
        public static bool ShouldStepAsideWithDish(float nearestObstacleSquared)
            => nearestObstacleSquared < 1.2f * 1.2f;
    }
}
