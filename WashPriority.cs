using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        // The dedicated washer learns separately so adding a bot cannot
        // overwrite the waiter's experience or change its overlay.
        readonly TrainingNet washPriority = new TrainingNet();
        static string WashPriorityPath => Path.Combine(Dump.Dir, "rookie-washer-v1.bin");

        int DishesOnTable(Appl table)
        {
            int n = dirtyIds.Contains(HeldIdOf(table.E)) ? 1 : 0;
            if (table.HasStorage && EntityManager.HasComponent<CItemStored>(table.E))
            {
                var items = EntityManager.GetBuffer<CItemStored>(table.E);
                for (int i = 0; i < items.Length; i++)
                    if (dirtyIds.Contains(ItemId(items[i].StoredItem))) n++;
            }
            return n;
        }

        // Compare the closest table with a table that can be freed in fewer pickups.
        IEnumerable<int> WashFromTable(List<Appl> tables)
        {
            var table = tables[0];
            float[] state = null;
            int choice = 0;
            if (historyDay && cur.Role == BotRole.Dishwasher && !IsFloorCleaner)
            {
                var quick = tables.OrderBy(DishesOnTable).First();
                state = DutyState(out _, out _);
                state[3] = Math.Min(1f, DishesOnTable(table)/4f);
                state[4] = Math.Min(1f, (quick.Pos - MyPos).sqrMagnitude/100f);
                choice = washPriority.Choose(state, quick.E == table.E ? 1 : 3,
                    dutyRandom.NextDouble(), dutyRandom.NextDouble());
                if (choice == 1) table = quick;
            }
            float started = Now;
            int before = DishesOnTable(table);
            int afterPickup = before;
            float pickupElapsed = 0;
            void OnPickup()
            {
                afterPickup = DishesOnTable(table);
                pickupElapsed = Now - started;
            }
            string key = "wash:" + table.E.Index;
            Claim(key);
            try { foreach (var step in DoWash(table.E, false, true, OnPickup)) yield return step; }
            finally { Release(key); }
            // A blocked approach is not a failed choice between tables.
            if (afterPickup == before && MyHeld() == Entity.Null)
            {
                foreach (var step in Pause(.35f)) yield return step;
                yield break;
            }
            if (state == null || !historyDay) yield break;
            // Rank the table by the actual pickup. Deposit and machine timing
            // have separate outcomes and may deliberately defer washing.
            bool success = afterPickup < before;
            float benefit = success ? .5f + (afterPickup == 0 ? .2f + .3f * state[0] : 0f) : -.4f;
            washPriority.LearnChoice(cur.Index, state, choice, benefit - Math.Min(.45f, (success ? pickupElapsed : Now - started)*.025f));
            washPriority.ShowEvent(state, choice, success ? 1 : 0);
            if (washPriority.Events % 20 == 0) SaveTraining(false);
        }
    }
}
