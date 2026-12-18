using System.Collections.Generic;
using System.Linq;
using Kitchen;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    public partial class ChefBotSystem
    {
        bool WaiterCanReach(Appl appliance) => agents.Any(a => !a.RemoveMe && a.Role == BotRole.Server
            && a.Me != Entity.Null && EntityManager.Exists(a.Me) && EntityManager.HasComponent<CPosition>(a.Me)
            && nav.ServicePath(PosOf(a.Me), new HashSet<Vector2Int>(nav.StandingCells(appliance.Pos)), false) != null);

        bool WaiterCarriesTaco(bool cheese) => agents.Any(a => !a.RemoveMe && a.Role == BotRole.Server
            && ServerReadyTray(HeldBy(a.Me), cheese));

        Dictionary<Entity, int[]> OpenTacoDemand()
        {
            foreach (var group in tacoObservedCapacity.Keys.Where(g => !EntityManager.Exists(g)
                || !EntityManager.HasComponent<CAssignedTable>(g)).ToList())
                tacoObservedCapacity.Remove(group);
            var result = new Dictionary<Entity, int[]>();
            using (var q = EntityManager.CreateEntityQuery(typeof(CAssignedTable), typeof(CWaitingForItem)))
            using (var groups = q.ToEntityArray(Unity.Collections.Allocator.TempJob))
                foreach (var group in groups)
                {
                    if (EntityManager.HasComponent<CGroupReadyToOrder>(group) || EntityManager.HasComponent<CGroupChoosingOrder>(group)
                        || EntityManager.HasComponent<CGroupGoingToTable>(group)) continue;
                    var counts = new int[2];
                    var waiting = EntityManager.GetBuffer<CWaitingForItem>(group);
                    for (int i = 0; i < waiting.Length; i++)
                        if (!waiting[i].Satisfied && !waiting[i].IsSide && waiting[i].ItemID == TacoPrep.Individual)
                            counts[TacoPrep.WantsCheese(TacoComponents(waiting[i].Item), waiting[i].Extra) ? 1 : 0]++;
                    if (counts.Sum() > 0) result[group] = counts;
                }
            return result;
        }

        // Taking an order and starting the shorter eating timer are separate.
        // After the first serving, never stop a delivery for missing back stock.
        bool TacoBatchReady(Entity group)
        {
            if (ServerCritical(group)) return true;
            var items = EntityManager.GetBuffer<CWaitingForItem>(group);
            int plain = 0, cheese = 0;
            for (int i = 0; i < items.Length; i++)
            {
                var item = items[i];
                if (item.IsSide || item.ItemID != TacoPrep.Individual) continue;
                if (item.Satisfied) return true;
                if (TacoPrep.WantsCheese(TacoComponents(item.Item), item.Extra)) cheese++;
                else plain++;
            }
            var plan = new PortionPlan<bool>();
            plan.Demand(false, plain);
            plan.Demand(true, cheese);
            var trays = ReadyTacoBatchTrays(group);
            foreach (var tray in trays)
            {
                bool variant = ServerReadyTray(tray, true);
                plan.Supply(variant, TacoPortions(tray));
            }
            return plan.Covered || TacoRollingBatch(group, plan, trays);
        }

        HashSet<Entity> ReadyTacoBatchTrays(Entity group)
        {
            var trays = new HashSet<Entity>();
            foreach (var a in Appls)
            {
                if (!a.HasHolder || !(IsStash(a) || ServerBuffet(a) || a.IsTable)) continue;
                var tray = HeldBy(a.E);
                if (!ServerReadyTray(tray, true) && !ServerReadyTray(tray, false)) continue;
                if (a.IsTable)
                {
                    if (!TacoTableFor(a, group) && ServerTableNeedsTray(a, tray)) continue;
                    if (ServerPath(a, false) == null) continue;
                }
                else if (!Reachable(a) || (!CookOnDuty() && ServerPath(a, false) == null)) continue;
                trays.Add(tray);
            }
            foreach (var agent in agents.Where(a => !a.RemoveMe && a.Role != BotRole.Dishwasher))
            {
                var tray = HeldBy(agent.Me);
                if (ServerReadyTray(tray, true) || ServerReadyTray(tray, false)) trays.Add(tray);
            }
            if (ServerReadyTray(MyHeld(), true) || ServerReadyTray(MyHeld(), false)) trays.Add(MyHeld());
            return trays;
        }

        int TacoTrayCapacity()
        {
            var trays = new HashSet<Entity>();
            int rackStock = 0;
            foreach (var a in Appls)
            {
                var tray = HeldBy(a.E);
                bool physicalTray = IsEmptyTacoTray(tray) || TacoComponents(tray).Contains(TacoPrep.EmptyTray);
                int available = 0;
                if (EntityManager.HasComponent<CItemProvider>(a.E))
                {
                    var provider = EntityManager.GetComponentData<CItemProvider>(a.E);
                    if (provider.ProvidedItem == TacoPrep.EmptyTray
                        || (provider.ProvidedItem == 0 && provider.DefaultProvidedItem == TacoPrep.EmptyTray))
                        available = System.Math.Max(0, provider.Available);
                }
                if (!physicalTray && available == 0) continue;
                if (!Reachable(a) && !WaiterCanReach(a)) continue;
                if (physicalTray) trays.Add(tray);
                rackStock += available;
            }
            foreach (var agent in agents.Where(a => !a.RemoveMe))
            {
                var tray = HeldBy(agent.Me);
                if (IsEmptyTacoTray(tray) || TacoComponents(tray).Contains(TacoPrep.EmptyTray)) trays.Add(tray);
            }
            var held = MyHeld();
            if (IsEmptyTacoTray(held) || TacoComponents(held).Contains(TacoPrep.EmptyTray)) trays.Add(held);
            int staging = Appls.Where(a => a.HasHolder
                && ((IsStash(a) && !ServerBuffet(a) && !a.IsProvider && !a.IsTable)
                    || (ServerBuffet(a) && HeldBy(a.E) != Entity.Null)))
                .Where(a => HeldBy(a.E) == Entity.Null || IsEmptyTacoTray(HeldBy(a.E))
                    || TacoComponents(HeldBy(a.E)).Contains(TacoPrep.EmptyTray))
                .Where(a => Reachable(a) || WaiterCanReach(a))
                .Select(a => a.E).Distinct().Count();
            return System.Math.Min(trays.Count + rackStock, staging);
        }

        readonly Dictionary<Entity, int> tacoObservedCapacity = new Dictionary<Entity, int>();

        bool TacoRollingBatch(Entity group, PortionPlan<bool> plan, HashSet<Entity> trays)
        {
            int capacity = TacoTrayCapacity();
            // Losing access to an in-flight tray or temporarily using a worktop
            // is not evidence that capacity shrank. Retain capacity already seen
            // for this group until its service is complete.
            if (tacoObservedCapacity.TryGetValue(group, out int observed)) capacity = System.Math.Max(capacity, observed);
            tacoObservedCapacity[group] = capacity;
            // Cheese cannot become plain. Surplus finished cheese stock occupies
            // real trays until service makes those trays reusable.
            if (plan.Needed(true) == 0)
                capacity -= trays.Count(t => ServerReadyTray(t, true));
            int staged = trays.Count(t => plan.Needed(ServerReadyTray(t, true)) > 0);
            int occupied = 0;
            foreach (bool cheese in new[] { false, true })
            {
                int remaining = plan.Needed(cheese);
                foreach (var tray in trays.Where(t => ServerReadyTray(t, cheese)).OrderByDescending(TacoPortions))
                {
                    if (remaining <= 0) break;
                    remaining -= TacoPortions(tray);
                    occupied++;
                }
            }
            // Count only stock needed for the order; spare plain trays can still
            // be upgraded before service. Partial leftovers retain their own slot.
            return capacity > 0 && staged >= capacity
                && occupied + plan.BatchesNeeded(TacoPrep.PortionsPerTray) > capacity;
        }

        bool RollingTacoOrder(Entity group)
        {
            var demand = OpenTacoDemand();
            if (!demand.TryGetValue(group, out var counts)) return false;
            var plan = new PortionPlan<bool>();
            plan.Demand(false, counts[0]);
            plan.Demand(true, counts[1]);
            var trays = ReadyTacoBatchTrays(group);
            foreach (var tray in trays) plan.Supply(ServerReadyTray(tray, true), TacoPortions(tray));
            return TacoRollingBatch(group, plan, trays)
                || (TacoServiceStarted(group) && !plan.Covered && FreeTacoCounter() == Entity.Null);
        }

        bool TacoServiceStarted(Entity group)
        {
            var items = EntityManager.GetBuffer<CWaitingForItem>(group);
            for (int i = 0; i < items.Length; i++)
                if (items[i].ItemID == TacoPrep.Individual && !items[i].IsSide && items[i].Satisfied) return true;
            return false;
        }

        static string TacoPickupKey(Entity group, Entity source, Entity tray)
            => "taco-pickup:" + group.Index + ":" + group.Version + ":" + source.Index + ":" + tray.Index + ":" + tray.Version;

        // A waiter en route is a reason to walk, never proof of a delivery.
        bool CanApproachSecondTray(Entity tray, bool cheese, Dictionary<Entity, int[]> demand)
        {
            if (demand.Count != 1 || ManualTacoService() || !ServerReadyTray(tray, cheese)) return false;
            var order = demand.First();
            int variant = cheese ? 1 : 0;
            int missing = order.Value[variant] - TacoPortions(tray);
            if (missing <= 0 || missing > TacoPrep.PortionsPerTray || order.Value[1 - variant] != 0) return false;
            foreach (var a in Appls.Where(a => IsServiceCounter(a) && Reserved.Contains(a.E)))
            {
                var other = HeldBy(a.E);
                if (other != tray && ServerReadyTray(other, cheese) && TacoPortions(other) >= missing
                    && ClaimedByOther(TacoPickupKey(order.Key, a.E, other))) return true;
            }
            return false;
        }

        // Count a physical delivery once, even if its holder changes during a handoff.
        int CommittedTacoPortions(Entity group, bool cheese, Entity except)
        {
            var committed = new HashSet<Entity>();
            foreach (var a in Appls.Where(a => TacoTableFor(a, group)))
            {
                var tray = HeldBy(a.E);
                if (tray != except && ServerReadyTray(tray, cheese)) committed.Add(tray);
            }
            foreach (var agent in agents.Where(a => !a.RemoveMe && a.Role == BotRole.Server && a.Me != Entity.Null))
            {
                var tray = HeldBy(agent.Me);
                if (tray != except && ServerReadyTray(tray, cheese)) committed.Add(tray);
            }
            return committed.Select(TacoPortions).DefaultIfEmpty(0).Max();
        }

        // A return trip (including an empty tray) must not hold up two full
        // trays. Below half patience, do not wait for another pass pickup either.
        bool CanRefillTacoBuffet(Entity group, Entity target, Entity tray, bool cheese)
        {
            if (target == Entity.Null || cur == null || cur.Role != BotRole.Cook
                || TacoPortions(tray) != TacoPrep.PortionsPerTray) return false;
            var buffet = Appls.FirstOrDefault(a => a.E == target && ServerBuffet(a) && a.HasHolder
                && HeldBy(a.E) == Entity.Null && Reachable(a));
            if (buffet == null) return false;
            bool Returning(Entity item) => IsEmptyTacoTray(item) || ServerReadyTray(item, !cheese);
            bool expedite = PatienceBelow(group, 0.5f)
                || agents.Any(a => !a.RemoveMe && a.Role == BotRole.Server && Returning(HeldBy(a.Me)))
                || Appls.Any(a => (IsServiceCounter(a) && Returning(HeldBy(a.E)))
                    || (TacoTableFor(a, group) && IsEmptyTacoTray(HeldBy(a.E))));
            return Appls.Any(a => a.HasHolder && !a.IsTable && IsStash(a) && !ServerBuffet(a)
                && (a.Pos - buffet.Pos).sqrMagnitude <= 1.01f && !Reserved.Contains(a.E)
                && HeldBy(a.E) != tray && ServerReadyTray(HeldBy(a.E), cheese)
                && TacoPortions(HeldBy(a.E)) == TacoPrep.PortionsPerTray && Reachable(a)
                && (expedite || !WaiterCanReach(a))
                && GoPath(new HashSet<Vector2Int>(nav.StandingCells(a.Pos))) != null);
        }

        // When clearing the only pass, use the buffet for one variant only
        // if a single reachable tray covers the rest of this same table.
        Entity MixedTacoRefill(Entity group, Entity tray, Entity reservedCounter = default)
        {
            if (group == Entity.Null || ManualTacoService() || cur == null || cur.Role != BotRole.Cook)
                return Entity.Null;
            var demand = OpenTacoDemand();
            if (demand.Count != 1 || !demand.TryGetValue(group, out var counts)
                || counts[0] == 0 || counts[1] == 0 || Appls.Any(a => ServerBuffet(a) && HeldBy(a.E) != Entity.Null))
                return Entity.Null;
            bool cheese = ServerReadyTray(tray, true);
            if (!ServerReadyTray(tray, cheese) || TacoPortions(tray) < counts[cheese ? 1 : 0]) return Entity.Null;
            foreach (var a in Appls)
            {
                if (reservedCounter != Entity.Null ? a.E != reservedCounter : Reserved.Contains(a.E)) continue;
                if (!IsStash(a) || ServerBuffet(a) || a.IsTable || !Reachable(a)) continue;
                var other = HeldBy(a.E);
                if (other != tray && ServerReadyTray(other, !cheese) && TacoPortions(other) >= counts[cheese ? 0 : 1]
                    && GoPath(new HashSet<Vector2Int>(nav.StandingCells(a.Pos))) != null) return a.E;
            }
            return Entity.Null;
        }

        // While the first tray is being served, its last portions can go
        // to the buffet if the entire other flavour is staged beside it.
        bool MixedTacoStaged(Entity group, Entity target, bool cheese, int needed, int committed)
        {
            if (target == Entity.Null || !ServerOnDuty()) return false;
            var buffet = Appls.FirstOrDefault(a => a.E == target && ServerBuffet(a) && HeldBy(a.E) == Entity.Null);
            if (buffet == null || Appls.Any(a => ServerBuffet(a) && HeldBy(a.E) != Entity.Null)) return false;
            if (committed == 0)
            {
                var items = EntityManager.GetBuffer<CWaitingForItem>(group);
                bool started = false;
                for (int i = 0; i < items.Length; i++)
                    if (items[i].Satisfied && !items[i].IsSide && items[i].ItemID == TacoPrep.Individual)
                    { started = true; break; }
                if (!started) return false;
            }
            // A free or returning pass must exist for the second handoff.
            if (!Appls.Any(a => IsServiceCounter(a) && WaiterCanReach(a)
                && (HeldBy(a.E) == Entity.Null || IsEmptyTacoTray(HeldBy(a.E))
                    || ServerReadyTray(HeldBy(a.E), !cheese)))) return false;
            return Appls.Any(a => !a.IsTable && !ServerBuffet(a) && IsStash(a) && !Reserved.Contains(a.E)
                && (a.Pos - buffet.Pos).sqrMagnitude <= 1.01f && Reachable(a)
                && ServerReadyTray(HeldBy(a.E), !cheese) && TacoPortions(HeldBy(a.E)) >= needed
                && GoPath(new HashSet<Vector2Int>(nav.StandingCells(a.Pos))) != null);
        }

        // A full manual delivery can overlap a full buffet tray and one
        // adjacent refill. Never count remote or scattered partial reserves.
        bool TacoBuffetTailReady(Entity group, Entity target, Entity tray, bool cheese, int remaining)
        {
            if (cur == null || cur.Role != BotRole.Cook || target == Entity.Null
                || TacoPortions(tray) != TacoPrep.PortionsPerTray || !TacoBatchReady(group)) return false;
            var buffet = Appls.FirstOrDefault(a => a.E == target && ServerBuffet(a)
                && HeldBy(a.E) == Entity.Null && Reachable(a));
            int tail = remaining - TacoPortions(tray);
            if (buffet == null || tail <= 0 || tail > TacoPrep.PortionsPerTray) return false;
            return Appls.Any(a => IsStash(a) && !ServerBuffet(a) && !a.IsTable
                && !Reserved.Contains(a.E) && !WaiterCanReach(a) && Reachable(a)
                && (a.Pos - buffet.Pos).sqrMagnitude <= 1.01f
                && HeldBy(a.E) != tray && ServerReadyTray(HeldBy(a.E), cheese)
                && TacoPortions(HeldBy(a.E)) >= tail
                && GoPath(new HashSet<Vector2Int>(nav.StandingCells(a.Pos))) != null);
        }

        bool SmallTacoFirst(Entity tray, bool cheese)
        {
            if (!ServerReadyTray(tray, cheese) || TacoPortions(tray) != 1) return false;
            var demand = OpenTacoDemand();
            if (demand.Count != 1) return false;
            var order = demand.First();
            if (order.Value[cheese ? 1 : 0] <= 1 || ServerCritical(order.Key)) return false;
            var waiting = EntityManager.GetBuffer<CWaitingForItem>(order.Key);
            for (int i = 0; i < waiting.Length; i++)
                if (waiting[i].Satisfied && !waiting[i].IsSide && waiting[i].ItemID == TacoPrep.Individual) return false;
            if (CommittedTacoPortions(order.Key, cheese, tray) > 0) return false;
            if (Appls.Any(a => IsServiceCounter(a) && HeldBy(a.E) == tray)
                && !Appls.Any(a => IsStash(a) && !IsServiceCounter(a) && !ServerBuffet(a)
                    && HeldBy(a.E) == Entity.Null && !Reserved.Contains(a.E) && Reachable(a))) return false;
            if (Appls.Any(a => !a.IsTable && !Reserved.Contains(a.E) && Reachable(a)
                && ServerReadyTray(HeldBy(a.E), cheese) && TacoPortions(HeldBy(a.E)) > 1)) return true;
            // Singles remain usable if they are the complete physical supply.
            return !TacoBatchReady(order.Key) && FreeTacoCounter() != Entity.Null && PlainTacoRecipe() != null;
        }

        readonly Dictionary<Entity, float> tacoLargerTrayWaitStarted = new Dictionary<Entity, float>();

        bool WaitForLargerTacoTray(Appl source, bool cheese)
        {
            if (source == null || !IsServiceCounter(source) || !ServerReadyTray(HeldBy(source.E), cheese)
                || TacoPortions(HeldBy(source.E)) != 1) return false;
            var demand = OpenTacoDemand();
            if (demand.Count != 1) return false;
            var order = demand.First();
            if (order.Value[cheese ? 1 : 0] <= 1 || ServerCritical(order.Key)
                || CommittedTacoPortions(order.Key, cheese, HeldBy(source.E)) > 0) return false;
            var waiting = EntityManager.GetBuffer<CWaitingForItem>(order.Key);
            for (int i = 0; i < waiting.Length; i++)
                if (waiting[i].Satisfied && !waiting[i].IsSide && waiting[i].ItemID == TacoPrep.Individual) return false;
            foreach (var cook in agents.Where(a => !a.RemoveMe && a.Role == BotRole.Cook
                && a.Me != Entity.Null && EntityManager.Exists(a.Me) && EntityManager.HasComponent<CPosition>(a.Me)))
            {
                var pos = PosOf(cook.Me);
                if (!nav.IsKitchen(pos)) continue;
                var blocked = new HashSet<Vector2Int>(nav.RoomCells().Where(c => !nav.IsKitchen(Nav.Center(c))));
                bool Access(Appl a) => nav.Path(pos,
                    new HashSet<Vector2Int>(nav.StandingCells(a.Pos).Where(c => nav.IsKitchen(Nav.Center(c)))), blocked) != null;
                if (!Access(source)) continue;
                bool freePass = Appls.Any(a => IsServiceCounter(a) && !IsReturnCounter(a)
                    && HeldBy(a.E) == Entity.Null && !Reserved.Contains(a.E) && !NeedsEmptyReturn(a.E)
                    && WaiterCanReach(a) && Access(a));
                if (!freePass && !Appls.Any(a => IsStash(a) && !IsServiceCounter(a) && !ServerBuffet(a)
                    && HeldBy(a.E) == Entity.Null && !Reserved.Contains(a.E) && Access(a))) continue;
                if (!Appls.Any(a => IsStash(a) && !a.IsTable && !IsServiceCounter(a)
                    && !ServerBuffet(a) && !Reserved.Contains(a.E)
                    && ServerReadyTray(HeldBy(a.E), cheese) && TacoPortions(HeldBy(a.E)) > 1 && Access(a))) continue;
                foreach (var stale in tacoLargerTrayWaitStarted.Keys.Where(t => !EntityManager.Exists(t)).ToList())
                    tacoLargerTrayWaitStarted.Remove(stale);
                var tray = HeldBy(source.E);
                if (!tacoLargerTrayWaitStarted.TryGetValue(tray, out float started))
                    tacoLargerTrayWaitStarted[tray] = started = Now;
                // Keep the batch gate at the caller, but never wait forever
                // on a cook whose planned handoff cannot complete.
                return Now - started < 6f;
            }
            return false;
        }

        bool FinishesTacoOrder(Entity tray, bool cheese, Dictionary<Entity, int[]> demand = null, Entity buffet = default)
        {
            if (!ServerReadyTray(tray, cheese) || ManualTacoService() || SmallTacoFirst(tray, cheese)) return false;
            demand = demand ?? OpenTacoDemand();
            if (demand.Count != 1) return false;
            var order = demand.First();
            int variant = cheese ? 1 : 0;
            if (Appls.Any(a => ServerBuffet(a) && ServerReadyTray(HeldBy(a.E), cheese))) return false;
            int committed = CommittedTacoPortions(order.Key, cheese, tray);
            int remaining = order.Value[variant] - committed;
            if (remaining <= 0) return false;
            if (cur != null && cur.Role == BotRole.Cook && TacoPortions(tray) == TacoPrep.PortionsPerTray
                && RollingTacoOrder(order.Key)) return true;
            int other = order.Value[1 - variant];
            if (other > 0)
            {
                if (cur == null || cur.Role != BotRole.Cook) return false;
                if (remaining > TacoPortions(tray))
                    return other <= CommittedTacoPortions(order.Key, !cheese, tray)
                        && TacoBuffetTailReady(order.Key, buffet, tray, cheese, remaining);
                int otherCommitted = CommittedTacoPortions(order.Key, !cheese, tray);
                if (other > otherCommitted
                    && !MixedTacoStaged(order.Key, buffet, cheese, other - otherCommitted,
                        System.Math.Max(committed, otherCommitted))) return false;
            }
            if (remaining <= TacoPortions(tray)) return true;
            if (other == 0 && committed >= TacoPrep.PortionsPerTray
                && TacoBuffetTailReady(order.Key, buffet, tray, cheese, remaining)) return true;
            return committed == 0 && remaining <= 2 * TacoPrep.PortionsPerTray
                && CanRefillTacoBuffet(order.Key, buffet, tray, cheese);
        }

        // Keep the next tray on the pass during a long delivery, unless the
        // waiter already has enough to finish this variant.
        bool WaiterCoversTacos(bool cheese)
        {
            if (!WaiterCarriesTaco(cheese)) return false;
            var demand = OpenTacoDemand();
            return demand.Count == 1 && demand.First().Value[cheese ? 1 : 0]
                <= CommittedTacoPortions(demand.First().Key, cheese, Entity.Null);
        }

        readonly Dictionary<bool, (Entity tray, float until)> tacoDispatchWindow =
            new Dictionary<bool, (Entity tray, float until)>();

        bool AwaitTacoPickup(bool cheese, int need, int ready, List<Order> orders)
        {
            if (!ServerOnDuty() || orders.Count == 0 || ready < TacoPrep.PortionsPerTray || need <= ready
                || need - ready >= TacoPrep.PortionsPerTray || WaiterCarriesTaco(cheese)
                || orders.Any(o => ServerCritical(o.Group))) return false;
            // The waiter is deliberately waiting for this batch. Do not make
            // the cook wait for a pickup that cannot happen yet.
            if (orders.Select(o => o.Group).Distinct().Any(g => !TacoBatchReady(g))) return false;
            var pass = Appls.FirstOrDefault(a => IsServiceCounter(a) && !IsReturnCounter(a)
                && ServerReadyTray(HeldBy(a.E), cheese) && WaiterCanReach(a));
            if (pass == null) return false;
            var tray = HeldBy(pass.E);
            if (!tacoDispatchWindow.TryGetValue(cheese, out var window) || window.tray != tray)
            {
                window = (tray, Now + 1.5f);
                tacoDispatchWindow[cheese] = window;
            }
            return Now < window.until;
        }

        Entity finishingBuffetTray;
        float buffetDroppedAt;
        Entity finishingBuffetGroup;

        void RecordBuffetDrop(Entity tray, Entity target)
        {
            if (MyHeld() != Entity.Null || HeldBy(target) != tray) return;
            finishingBuffetTray = tray;
            buffetDroppedAt = Now;
            finishingBuffetGroup = OpenTacoDemand().Keys.FirstOrDefault();
            Log("TACO buffet served portions=" + TacoPortions(tray));
        }

        bool WaitingForBuffetCustomers(Appl buffet)
        {
            if (!ServerBuffet(buffet)) return false;
            // An assigned customer always owns the tray, regardless of its timer.
            if (ServerBuffetNeeded(buffet)) return true;
            if (HeldBy(buffet.E) != finishingBuffetTray || finishingBuffetTray == Entity.Null) return false;
            var group = finishingBuffetGroup;
            if (!EntityManager.Exists(group) || !EntityManager.HasComponent<CAssignedTable>(group)) return false;
            float ratio = 1f;
            if (EntityManager.HasComponent<CPatience>(group))
            {
                var p = EntityManager.GetComponentData<CPatience>(group);
                if (p.Active && p.StartTime > 0) ratio = Mathf.Clamp01(p.RemainingTime / p.StartTime);
            }
            // AssignedTable can name a table set without a position component.
            float distance = Appls.Where(a => TacoTableFor(a, group))
                .Select(a => (a.Pos - buffet.Pos).magnitude).DefaultIfEmpty(0f).Min();
            float wait = Mathf.Clamp((1f + distance * 0.6f) * (0.25f + ratio * 0.75f), 0.5f, 12f);
            if (EntityManager.HasComponent<CPatience>(group)
                && EntityManager.GetComponentData<CPatience>(group).StartTime > 1f)
                wait = Mathf.Min(wait, ServerSeconds(group) * 0.2f);
            return Now - buffetDroppedAt < wait;
        }

        bool CanOpenTacoBuffet(Entity carrying = default, Entity target = default)
        {
            if (ManualTacoService()) return false;
            var demand = OpenTacoDemand();
            if (demand.Count == 0) return false;
            if (ServerOnDuty() && demand.Count == 1)
                return carrying != Entity.Null && carrying == MyHeld()
                    && FinishesTacoOrder(carrying, ServerReadyTray(carrying, true), demand, target);
            for (int variant = 0; variant < 2; variant++)
            {
                bool cheese = variant == 1;
                int needed = demand.Sum(g => System.Math.Max(0, g.Value[variant] - Appls
                    .Where(a => TacoTableFor(a, g.Key) && ServerReadyTray(HeldBy(a.E), cheese))
                    .Select(a => HeldBy(a.E)).Distinct().Sum(TacoPortions)));
                if (needed == 0) continue;
                var available = Appls.Where(a => !a.IsTable && a.HasHolder
                    && (ServerBuffet(a) || (!ServerOnDuty() && IsServiceCounter(a)))
                    && HasInteractionPosition(a.E) && ServerPath(a, false) != null
                    && ServerReadyTray(HeldBy(a.E), cheese)).Select(a => HeldBy(a.E)).Distinct().ToList();
                if (carrying != Entity.Null && carrying == MyHeld() && ServerReadyTray(carrying, cheese)
                    && !available.Contains(carrying)) available.Add(carrying);
                // The cook must not promise back stock or a collection of partial trays.
                int capacity = ServerOnDuty() ? available.Select(TacoPortions).DefaultIfEmpty(0).Max()
                    : available.Sum(TacoPortions);
                if (capacity < needed) return false;
            }
            return true;
        }

        IEnumerable<int> ClearTacoHandoff(bool cheese)
        {
            R = false;
            if (MyHeld() != Entity.Null || !HasOpenTacoDemand(cheese) || WaiterCoversTacos(cheese)
                || Appls.Any(a => IsServiceCounter(a) && !IsReturnCounter(a)
                    && ServerReadyTray(HeldBy(a.E), cheese) && !SmallTacoFirst(HeldBy(a.E), cheese)
                    && WaiterCanReach(a))) yield break;
            var front = Appls.Where(a => IsServiceCounter(a) && !IsReturnCounter(a) && Reachable(a)
                && WaiterCanReach(a) && !Reserved.Contains(a.E)).ToList();
            if (front.Any(a => HeldBy(a.E) == Entity.Null)) yield break;
            var source = front.FirstOrDefault(a => IsEmptyTacoTray(HeldBy(a.E))
                || SmallTacoFirst(HeldBy(a.E), cheese)
                || (ServerReadyTray(HeldBy(a.E), !cheese) && !HasOpenTacoDemand(!cheese)));
            if (source != null && IsEmptyTacoTray(HeldBy(source.E)))
            {
                foreach (var step in ReturnEmptyTacoTray(source)) yield return step;
                if (R || MyHeld() != Entity.Null || !IsEmptyTacoTray(HeldBy(source.E))) yield break;
            }
            var park = Appls.Where(a => IsStash(a) && !ServerBuffet(a) && !IsServiceCounter(a)
                && !IsReturnCounter(a) && HeldBy(a.E) == Entity.Null && Reachable(a) && !Reserved.Contains(a.E))
                .OrderBy(a => (a.Pos - MyPos).sqrMagnitude).FirstOrDefault();
            if (source == null || park == null) yield break;
            var tray = HeldBy(source.E);
            Reserved.Add(source.E);
            Reserved.Add(park.E);
            try
            {
                foreach (var step in Go(source.E)) yield return step;
                if (!R || HeldBy(source.E) != tray || HeldBy(park.E) != Entity.Null) { R = false; yield break; }
                foreach (var step in Grab(source.E)) yield return step;
                if (MyHeld() != tray) { R = false; yield break; }
                foreach (var step in PutOn(park.E)) yield return step;
                R = MyHeld() == Entity.Null;
            }
            finally { Reserved.Remove(source.E); Reserved.Remove(park.E); }
        }
    }
}
