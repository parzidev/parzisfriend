namespace ChefBot
{
    // Kitchen stock and confirmed deliveries are different observations.
    internal readonly struct MealSignal
    {
        internal enum Phase { None, Hold, Send, Clear, Delivered }
        internal readonly Phase Step;
        internal readonly int Ready, Needed, Served;
        internal readonly float Since;
        internal MealSignal(Phase step, int ready, int needed, int served, float since)
        {
            Step = step; Ready = ready; Needed = needed; Served = served; Since = since;
        }
        internal bool Live(float now) => Needed > 1 && Step != Phase.None && now >= Since && now - Since < 2.4f;
        internal string Kitchen(bool tr)
        {
            if (Step == Phase.Clear) return tr ? "Masada yer yok" : "Table is blocked";
            if (Step == Phase.Delivered) return tr ? "Masa tamam" : "Table complete";
            return Ready + "/" + Needed + (tr ? " tabak hazır" : " plates ready");
        }
        internal string Waiter(bool tr)
        {
            switch (Step)
            {
                case Phase.Hold: return tr ? "Kalanı bekliyorum" : "Waiting for the rest";
                case Phase.Clear: return tr ? "Önce kirli tabak" : "Clear the plate first";
                case Phase.Delivered: return tr ? "Hepsini verdim" : "All served";
                default:
                    if (Served > 0) return Served + "/" + Needed + (tr ? " teslim edildi" : " served");
                    return tr ? "Servise geçiyorum" : "Starting service";
            }
        }
    }
}
