using System.Linq;
using Kitchen;
using Unity.Entities;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        bool HasOpenTacoDemand(bool cheese)
        {
            var em = EntityManager;
            using (var query = em.CreateEntityQuery(typeof(CAssignedTable), typeof(CWaitingForItem)))
            using (var groups = query.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach (var group in groups)
                    if (!em.HasComponent<CGroupReadyToOrder>(group) && !em.HasComponent<CGroupChoosingOrder>(group)
                        && !em.HasComponent<CGroupGoingToTable>(group) && HasWaitingTaco(group, cheese)) return true;
            return false;
        }

        bool StaleBuffetTray(Appl a)
        {
            if (a == null || !ServerBuffet(a) || !EntityManager.Exists(a.E)) return false;
            var tray = HeldBy(a.E);
            return (ServerReadyTray(tray, false) && !HasOpenTacoDemand(false))
                || (ServerReadyTray(tray, true) && !HasOpenTacoDemand(true));
        }

        bool OnDuty(BotRole role) => (cur != null && !cur.RemoveMe && cur.Role == role)
            || agents.Any(a => !a.RemoveMe && a.Role == role && a.Me != Entity.Null && EntityManager.Exists(a.Me));
        bool CookOnDuty() => OnDuty(BotRole.Cook) || OnDuty(BotRole.All);
        bool ServerOnDuty() => OnDuty(BotRole.Server);

        bool IsServiceCounter(Appl a) => IsStash(a) && !ServerBuffet(a)
            && nav.StandingCells(a.Pos).Any(c => !nav.IsKitchen(Nav.Center(c)));

        bool WaiterReturningEmpty() => agents.Any(a => !a.RemoveMe && a.Role == BotRole.Server
            && a.Me != Entity.Null && IsEmptyTacoTray(HeldBy(a.Me)));

        // A single pass is for service except during the actual empty-tray return.
        bool returnCounterKnown;
        Entity returnCounter;
        bool IsReturnCounter(Appl a)
        {
            if (!ServerOnDuty()) return false;
            if (!returnCounterKnown)
            {
                returnCounter = FindReturnCounter();
                returnCounterKnown = true;
            }
            return a.E == returnCounter;
        }

        Entity FindReturnCounter()
        {
            var buffets = Appls.Where(ServerBuffet).ToList();
            if (buffets.Count == 0 && !Appls.Any(p => p.IsProvider && p.Prov.ProvidedItem == TacoPrep.EmptyTray
                || p.HeldId == TacoPrep.Tray || p.HeldId == TacoPrep.EmptyTray)) return Entity.Null;
            var counters = Appls.Where(IsServiceCounter).ToList();
            if (counters.Count < 2)
                return counters.Count == 1 && WaiterReturningEmpty() ? counters[0].E : Entity.Null;
            return counters.OrderBy(p => cfg.AllOutputCells.Contains(Nav.Cell(p.Pos)))
                .ThenBy(p => buffets.Count == 0 ? 0f : buffets.Min(b => (b.Pos - p.Pos).sqrMagnitude))
                .ThenBy(p => p.Pos.x).ThenBy(p => p.Pos.z).First().E;
        }
    }
}
