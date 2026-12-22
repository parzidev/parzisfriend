using System.Collections.Generic;
using System.Linq;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        bool PotOverlapFree(Appl a) => a != null && !Reserved.Contains(a.E)
            && !agents.Any(b => b != cur && b.Reserved.Contains(a.E))
            && !ClaimedByOther(MealStockClaim(a.E)) && !OnFire(a.E) && Reachable(a);

        bool PotOverlapUrgent() => PendingOrders().Any(o => ServerCritical(o.Group) || ServerSeconds(o.Group) < 25f);

        // Only fetch leaves are admitted: no nested cooking, planning retries or workstation waits.
        IEnumerable<int> WaitBrothWithBroccoli(Appl broth, int target)
        {
            Snapshot();
            Appl hob = null, counter = null;
            bool started = false;
            var claimed = new List<Entity>();
            try
            {
                var prep = BuildPrepList();
                bool enabled = prep.Any(p => p.Item == BroccoliPolicy.CookedPot && p.Want > 0)
                    && prep.Any(p => p.Item == MushroomPolicy.CookedPot && p.Want > 0);
                bool stocked = Appls.Any(a => a.HeldId == BroccoliPolicy.CookedPot
                    || a.HeldId == BroccoliPolicy.RawPot || a.HeldId == BroccoliPolicy.Serving);
                var recipe = enabled && !stocked && MyHeld() == Entity.Null && !PotOverlapUrgent()
                    ? Plan(BroccoliPolicy.RawPot, new HashSet<int>(), 0, noLoose: true) : null;
                var parts = recipe != null && recipe.Kind == NK.Compose ? recipe.Parts : new List<Node>();
                var pot = parts.FirstOrDefault(p => p.Item == BroccoliPolicy.Pot);
                var water = parts.FirstOrDefault(p => p.Item == BroccoliPolicy.Water);
                var raw = parts.FirstOrDefault(p => p.Item == BroccoliPolicy.Raw);
                bool simple = parts.Count == 3 && pot != null && water != null && raw != null
                    && parts.All(p => p.Kind == NK.Fetch && PotOverlapFree(AppOf(p.Provider))
                        && AppOf(p.Provider).IsProvider && AppOf(p.Provider).Prov.ProvidedItem == p.Item
                        && AppOf(p.Provider).Prov.HasAvailableItems()) && DirectIngredient(water) && !DirectIngredient(raw);
                if (simple)
                {
                    hob = FindWorkstation(BroccoliPolicy.RawPot, MeatDecision.CookProcess, out bool automatic,
                        requireFree: true, requireAutomatic: true);
                    counter = AppOf(BestStash(new[] { MyPos, broth.Pos }));
                    if (!automatic || !PotOverlapFree(hob) || hob.NeedsActivation || HobSpeed(hob) <= 0
                        || !PotOverlapFree(counter)) { hob = null; counter = null; }
                }
                if (hob != null && counter != null)
                {
                    var from = MyPos;
                    float trip = HobLeg(ref from, AppOf(pot.Provider)) + HobLeg(ref from, AppOf(water.Provider))
                        + HobLeg(ref from, counter) + HobLeg(ref from, AppOf(raw.Provider))
                        + HobLeg(ref from, counter) + HobLeg(ref from, hob) + HobLeg(ref from, broth) + 5f;
                    if (!float.IsInfinity(trip) && trip < HobRemaining(broth, target))
                    {
                        foreach (var e in parts.Select(p => p.Provider).Concat(new[] { hob.E, counter.E }).Distinct())
                            if (Reserved.Add(e)) claimed.Add(e);
                        Log("POT_OVERLAP broccoli start during onion broth");
                        foreach (var x in TakeFrom(pot.Provider, pot.Item)) yield return x;
                        if (R)
                        {
                            foreach (var x in AddDirectIngredient(water)) yield return x;
                            if (R && !PotOverlapUrgent() && HeldBy(counter.E) == Entity.Null)
                            {
                                foreach (var x in PutOn(counter.E)) yield return x;
                                if (R && !PotOverlapUrgent() && HeldIdOf(broth.E) != target)
                                {
                                    foreach (var x in TakeFrom(raw.Provider, raw.Item)) yield return x;
                                    if (R && HeldIdOf(counter.E) == BroccoliPolicy.RawPot)
                                    {
                                        foreach (var x in PutOn(counter.E)) yield return x;
                                        if (R && BroccoliPolicy.Complete(HeldIdOf(counter.E), FrozenComponents(HeldBy(counter.E))))
                                        {
                                            foreach (var x in TakeFrom(counter.E, BroccoliPolicy.RawPot)) yield return x;
                                            if (R && HeldBy(hob.E) == Entity.Null)
                                            {
                                                foreach (var x in PutOn(hob.E)) yield return x;
                                                started = R;
                                            }
                                        }
                                    }
                                }
                            }
                        }
                        // Preserve partial preparation on its own counter if an interaction fails.
                        if (MyHeld() != Entity.Null && (HeldBy(counter.E) == Entity.Null
                            || (ItemId(MyHeld()) == BroccoliPolicy.Raw && HeldIdOf(counter.E) == BroccoliPolicy.RawPot)))
                            foreach (var x in PutOn(counter.E)) yield return x;
                        Log("POT_OVERLAP broccoli started=" + started + " hand=" + ItemId(MyHeld()));
                    }
                }
                float wait = Now;
                while (HeldIdOf(broth.E) != target && Now - wait < 120f && MyHeld() == Entity.Null)
                {
                    if (started && HeldIdOf(hob.E) == BroccoliPolicy.CookedPot && HeldBy(counter.E) == Entity.Null
                        && !PotOverlapUrgent())
                    {
                        foreach (var x in TakeFrom(hob.E, BroccoliPolicy.CookedPot)) yield return x;
                        if (R && HeldBy(counter.E) == Entity.Null)
                            foreach (var x in PutOn(counter.E)) yield return x;
                        started = false;
                        Log("POT_OVERLAP broccoli stored; hob free=" + (HeldBy(hob.E) == Entity.Null));
                    }
                    yield return 0;
                }
                R = MyHeld() == Entity.Null && HeldIdOf(broth.E) == target;
            }
            finally { foreach (var e in claimed) Reserved.Remove(e); }
        }
    }
}
