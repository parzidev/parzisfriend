using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Kitchen;
using KitchenData;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace ChefBot
{
    /// <summary>Writes human-readable dumps of the static game data and of the live kitchen. Used for diagnosing.</summary>
    public static class Dump
    {
        public static string Dir
        {
            get
            {
                string d = Path.Combine(Application.persistentDataPath, "ChefBot");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        public static string Name(int id)
        {
            if (id == 0) return "-";
            try
            {
                if (GameData.Main != null && GameData.Main.TryGet<GameDataObject>(id, out var o)) return o.name + "#" + id;
            }
            catch { }
            return "#" + id;
        }

        static string Obj(object o)
        {
            if (o == null) return "null";
            if (o is GameDataObject g) return g.name;
            if (o is UnityEngine.Object u) return u.name;
            return o.ToString();
        }

        public static string Fields(object o)
        {
            if (o == null) return "";
            var sb = new StringBuilder();
            sb.Append(o.GetType().Name);
            var parts = new List<string>();
            foreach (var f in o.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                try
                {
                    var v = f.GetValue(o);
                    if (v == null) continue;
                    var t = f.FieldType;
                    if (t.IsPrimitive || t.IsEnum || t == typeof(string)) parts.Add(f.Name + "=" + v);
                    else if (v is GameDataObject gdo) parts.Add(f.Name + "=" + gdo.name);
                }
                catch { }
            }
            if (parts.Count > 0) sb.Append("{").Append(string.Join(",", parts)).Append("}");
            return sb.ToString();
        }

        public static void GameDataDump()
        {
            var gd = GameData.Main;
            if (gd == null) return;
            var sb = new StringBuilder();
            sb.AppendLine("=== PROCESSES");
            foreach (var p in gd.Get<Process>())
                sb.AppendLine($"PROC {p.ID} {p.name} enabling={Obj(p.BasicEnablingAppliance)} count={p.EnablingApplianceCount} pseudoFor={Obj(p.IsPseudoprocessFor)} counteractedBy={Obj(p.IsCounteractedBy)}");

            sb.AppendLine("=== APPLIANCES");
            foreach (var a in gd.Get<Appliance>().OrderBy(x => x.name))
            {
                sb.Append($"APPL {a.ID} {a.name} layer={a.Layer} purchasable={a.IsPurchasable}");
                sb.Append(" procs=[" + string.Join("; ", (a.Processes ?? new List<Appliance.ApplianceProcesses>()).Select(p => $"{Obj(p.Process)}{(p.IsAutomatic ? "(auto)" : "")}x{p.Speed}/{p.Validity}")) + "]");
                sb.Append(" props=[" + string.Join("; ", (a.Properties ?? new List<IApplianceProperty>()).Select(Fields)) + "]");
                sb.AppendLine();
            }

            sb.AppendLine("=== ITEMS");
            foreach (var i in gd.Get<Item>().OrderBy(x => x.name))
            {
                sb.Append($"ITEM {i.ID} {i.name} {(i is ItemGroup ? "GROUP" : "")} cat={i.ItemCategory} storage={i.ItemStorageFlags}");
                if (i.DerivedProcesses != null && i.DerivedProcesses.Count > 0)
                    sb.Append(" procs=[" + string.Join("; ", i.DerivedProcesses.Select(p => $"{Obj(p.Process)}->{Obj(p.Result)}{(p.IsBad ? " BAD" : "")}{(p.RequiresWrapper ? " WRAP" : "")} {p.Duration}")) + "]");
                if (i.SplitSubItem != null) sb.Append($" split={Obj(i.SplitSubItem)}x{i.SplitCount} depleted=[{string.Join(",", (i.SplitDepletedItems ?? new List<Item>()).Select(Obj))}] byComp={i.SplitByComponents}");
                if (i.SplitByComponents || i.SplitByCopying || i.SplitByComponentsHolder != null || i.SplitByComponentsWrapper != null)
                    sb.Append($" splitComp=[byComp={i.SplitByComponents} copy={i.SplitByCopying} holder={Obj(i.SplitByComponentsHolder)} wrapper={Obj(i.SplitByComponentsWrapper)} count={i.SplitCount} allowMerge={i.AllowSplitMerging} noExplicit={i.PreventExplicitSplit}]");
                if (i.SatisfiedBy != null && i.SatisfiedBy.Count > 0) sb.Append(" satisfiedBy=[" + string.Join(",", i.SatisfiedBy.Select(Obj)) + "]");
                if (i.NeedsIngredients != null && i.NeedsIngredients.Count > 0) sb.Append(" needs=[" + string.Join(",", i.NeedsIngredients.Select(Obj)) + "]");
                if (i.DirtiesTo != null) sb.Append(" dirtiesTo=" + Obj(i.DirtiesTo));
                if (i.DisposesTo != null) sb.Append(" disposesTo=" + Obj(i.DisposesTo));
                if (i.DedicatedProvider != null) sb.Append(" dedicated=" + Obj(i.DedicatedProvider));
                if (i.IsConsumedByCustomer) sb.Append(" consumed");
                if (i.IsMergeableSide) sb.Append(" mergeableSide");
                if (i.RequiresCleaning) sb.Append(" requiresCleaning");
                if (i.IsIndisposable) sb.Append(" indisposable");
                if (i.IsSinkDisposable) sb.Append(" sinkDisposable");
                if (i.Properties != null && i.Properties.Count > 0) sb.Append(" props=[" + string.Join("; ", i.Properties.Select(Fields)) + "]");
                if (i is ItemGroup g)
                {
                    sb.Append($" applyToComps={g.ApplyProcessesToComponents} canSide={g.CanContainSide} autoCollapse={g.AutoCollapsing}");
                    if (g.DerivedSets != null)
                        sb.Append(" sets=[" + string.Join(" | ", g.DerivedSets.Select(s => $"{(s.IsMandatory ? "MAND " : "")}{s.Min}-{s.Max}{(s.OrderingOnly ? " ORDERONLY" : "")}: " + string.Join(",", s.Items.Select(Obj)))) + "]");
                }
                sb.AppendLine();
            }

            sb.AppendLine("=== DISHES");
            foreach (var d in gd.Get<Dish>().OrderBy(x => x.name))
            {
                sb.Append($"DISH {d.ID} {d.name} type={d.Type} diff={d.Difficulty}");
                sb.Append(" menu=[" + string.Join(", ", d.UnlocksMenuItems.Select(m => $"{Obj(m.Item)}({m.Phase})")) + "]");
                sb.Append(" minIngr=[" + string.Join(",", d.MinimumIngredients.Select(Obj)) + "]");
                sb.Append(" reqProc=[" + string.Join(",", d.RequiredProcesses.Select(Obj)) + "]");
                sb.AppendLine();
            }
            File.WriteAllText(Path.Combine(Dir, "gamedata.txt"), sb.ToString());
            Debug.Log("[parzisfriend] wrote gamedata.txt (" + sb.Length + " chars) to " + Dir);
        }

        public static void KitchenDump(EntityManager em, string botHistory = null)
        {
            var sb = new StringBuilder();
            sb.AppendLine("=== PLAYERS");
            var pq = em.CreateEntityQuery(typeof(CPlayer));
            using (var ents = pq.ToEntityArray(Allocator.TempJob))
                foreach (var e in ents)
                {
                    var p = em.GetComponentData<CPlayer>(e);
                    string pos = em.HasComponent<CPosition>(e) ? em.GetComponentData<CPosition>(e).Position.ToString("F2") : "nopos";
                    string held = "";
                    if (em.HasComponent<CItemHolder>(e))
                    {
                        var h = em.GetComponentData<CItemHolder>(e).HeldItem;
                        if (h != Entity.Null && em.Exists(h) && em.HasComponent<CItem>(h)) held = DescribeItem(em, h);
                    }
                    sb.AppendLine($"PLAYER e={e.Index} id={p.ID} idx={p.Index} src={p.InputSource} pos={pos} holding={held} comps=[{Comps(em, e)}]");
                }
            pq.Dispose();

            sb.AppendLine("=== CUSTOMER TRAFFIC");
            int queued = 0;
            using (var customers = em.CreateEntityQuery(typeof(CCustomer), typeof(CPosition)))
            using (var people = customers.ToEntityArray(Allocator.TempJob))
                foreach (var e in people)
                {
                    var pos = em.GetComponentData<CPosition>(e).Position;
                    var state = em.HasComponent<CCustomerState>(e) ? em.GetComponentData<CCustomerState>(e).CurrentState.ToString() : "?";
                    if (state == "Queue" && !em.HasComponent<CCustomerLeaving>(e)) queued++;
                    sb.AppendLine($"CUSTOMER e={e.Index} pos={pos.ToString("F2")} state={state} buffet={em.HasComponent<CGoingToBuffet>(e)} leaving={em.HasComponent<CCustomerLeaving>(e)}");
                }
            using (var q = em.CreateEntityQuery(typeof(SQueueMarker), typeof(CPatience)))
            using (var markers = q.ToEntityArray(Allocator.TempJob))
                foreach (var marker in markers)
                {
                    var p = em.GetComponentData<CPatience>(marker);
                    sb.AppendLine($"DOOR people={queued} patience={p.RemainingTime}/{p.StartTime} rate={p.LastUpdateRate} active={p.Active}");
                }
            sb.AppendLine("=== APPLIANCES");
            var aq = em.CreateEntityQuery(typeof(CAppliance), typeof(CPosition));
            using (var ents = aq.ToEntityArray(Allocator.TempJob))
                foreach (var e in ents)
                {
                    var a = em.GetComponentData<CAppliance>(e);
                    var pos = em.GetComponentData<CPosition>(e).Position;
                    string held = "";
                    if (em.HasComponent<CItemHolder>(e))
                    {
                        var h = em.GetComponentData<CItemHolder>(e).HeldItem;
                        if (h != Entity.Null && em.Exists(h) && em.HasComponent<CItem>(h)) held = DescribeItem(em, h);
                    }
                    sb.AppendLine($"APPL e={e.Index} {Name(a.ID)} pos={pos.ToString("F1")} holds={held} comps=[{Comps(em, e)}]");
                    if (em.HasComponent<CItemProvider>(e))
                    {
                        var provider = em.GetComponentData<CItemProvider>(e);
                        if (a.ID == -823922901)
                            sb.AppendLine($"DISHWASHER e={e.Index} count={provider.Available}/{provider.Maximum} item={provider.ProvidedItem} inactive={em.HasComponent<CIsInactive>(e)}");
                        if (a.ID == 1313469794)
                            sb.AppendLine($"PLATE_RACK e={e.Index} count={provider.Available}/{provider.Maximum} item={provider.ProvidedItem}");
                        if (provider.DefaultProvidedItem == TacoPrep.EmptyTray || provider.ProvidedItem == TacoPrep.EmptyTray)
                            sb.AppendLine($"TACO_RACK e={e.Index} count={provider.Available}/{provider.Maximum} preventReturns={provider.PreventReturns}");
                    }
                }
            aq.Dispose();

            sb.AppendLine("=== ENTITIES WITH CItemHolder (non-appliance)");
            var hq = em.CreateEntityQuery(new EntityQueryDesc { All = new ComponentType[] { typeof(CItemHolder), typeof(CPosition) }, None = new ComponentType[] { typeof(CAppliance), typeof(CPlayer) } });
            using (var ents = hq.ToEntityArray(Allocator.TempJob))
                foreach (var e in ents)
                {
                    var pos = em.GetComponentData<CPosition>(e).Position;
                    var h = em.GetComponentData<CItemHolder>(e).HeldItem;
                    string held = (h != Entity.Null && em.Exists(h) && em.HasComponent<CItem>(h)) ? DescribeItem(em, h) : "";
                    sb.AppendLine($"HOLDER e={e.Index} pos={pos.ToString("F1")} holds={held} comps=[{Comps(em, e)}]");
                }
            hq.Dispose();

            sb.AppendLine("=== TACO SERVICE TABLE LINKS / VISIBLE ORDERS");
            using (var sq = em.CreateEntityQuery(typeof(CAssignedTable)))
            using (var seated = sq.ToEntityArray(Allocator.TempJob))
                foreach (var group in seated)
                {
                    var patience = em.HasComponent<CPatience>(group) ? em.GetComponentData<CPatience>(group) : default;
                    int party = em.HasComponent<CGroupMember>(group) ? em.GetBuffer<CGroupMember>(group).Length : 0;
                    sb.AppendLine($"SERVICE group={group.Index} table={em.GetComponentData<CAssignedTable>(group).Table.Index} ready={em.HasComponent<CGroupReadyToOrder>(group)} awaiting={em.HasComponent<CGroupAwaitingOrder>(group)} patience={patience.RemainingTime}/{patience.StartTime} rate={patience.LastUpdateRate} active={patience.Active} party={party}");
                }
            using (var tq = em.CreateEntityQuery(typeof(CPartOfTableSet)))
            using (var tables = tq.ToEntityArray(Allocator.TempJob))
                foreach (var table in tables)
                    sb.AppendLine($"TABLE e={table.Index} set={em.GetComponentData<CPartOfTableSet>(table).TableSet.Index}");
            using (var dq = em.CreateEntityQuery(typeof(CDisplayedItem)))
            using (var groups = dq.ToEntityArray(Allocator.TempJob))
                foreach (var group in groups)
                {
                    var display = em.GetBuffer<CDisplayedItem>(group);
                    var table = em.HasComponent<CAssignedTable>(group) ? em.GetComponentData<CAssignedTable>(group).Table.Index : -1;
                    var start = em.HasComponent<CPatience>(group) ? em.GetComponentData<CPatience>(group).StartTime : -1;
                    sb.AppendLine($"VISIBLE group={group.Index} table={table} start={start} awaiting={em.HasComponent<CGroupAwaitingOrder>(group)}");
                    for (int i = 0; i < display.Length; i++)
                        sb.AppendLine($"DISPLAY item={display[i].ItemID} complete={display[i].IsComplete} extra={display[i].ExtraID} showExtra={display[i].ShowExtra} tablePos={display[i].TablePosition}");
                }

            sb.AppendLine("=== GROUPS WITH ORDERS");
            var gq = em.CreateEntityQuery(typeof(CWaitingForItem));
            using (var ents = gq.ToEntityArray(Allocator.TempJob))
                foreach (var e in ents)
                {
                    var buf = em.GetBuffer<CWaitingForItem>(e);
                    var parts = new List<string>();
                    if (em.HasComponent<CHasItemCollectionIndicator>(e)) sb.AppendLine($"INDICATOR group={e.Index} entity={em.GetComponentData<CHasItemCollectionIndicator>(e).Indicator.Index}");
                    if (em.HasComponent<CAssignedTable>(e)) sb.AppendLine($"ASSIGNED group={e.Index} table={em.GetComponentData<CAssignedTable>(e).Table.Index}");
                    for (int i = 0; i < buf.Length; i++)
                        parts.Add($"{Name(buf[i].ItemID)} sat={buf[i].Satisfied} member={buf[i].MemberIndex} side={buf[i].IsSide} extra={Name(buf[i].Extra)} item={DescribeItem(em, buf[i].Item)}");
                    sb.AppendLine($"GROUP e={e.Index} orders=[{string.Join("; ", parts)}] comps=[{Comps(em, e)}]");
                }
            gq.Dispose();

            if (!string.IsNullOrEmpty(botHistory)) sb.AppendLine(botHistory);

            // Keep a short history so repeated F9 presses capture both sides of a handoff.
            var latest = Path.Combine(Dir, "kitchen.txt");
            try
            {
                for (int i = 15; i >= 1; i--)
                {
                    var previous = i == 1 ? latest : Path.Combine(Dir, $"kitchen-prev-{i - 1}.txt");
                    if (File.Exists(previous)) File.Copy(previous, Path.Combine(Dir, $"kitchen-prev-{i}.txt"), true);
                }
            }
            catch (IOException ex) { Debug.LogWarning("[parzisfriend] dump history: " + ex.Message); }
            catch (UnauthorizedAccessException ex) { Debug.LogWarning("[parzisfriend] dump history: " + ex.Message); }
            File.WriteAllText(latest, sb.ToString());
            Debug.Log("[parzisfriend] wrote kitchen.txt to " + Dir);
        }

        public static string DescribeItem(EntityManager em, Entity item)
        {
            if (item == Entity.Null || !em.Exists(item) || !em.HasComponent<CItem>(item)) return "";
            var c = em.GetComponentData<CItem>(item);
            string s = Name(c.ID);
            if (c.Items.Count > 1 || c.IsGroup)
            {
                var l = new List<string>();
                for (int i = 0; i < c.Items.Count; i++) l.Add(Name(c.Items[i]));
                s += "{" + string.Join(",", l) + "}";
            }
            if (c.ID == TacoPrep.Tray && em.HasComponent<CSplittableItem>(item))
            {
                var split = em.GetComponentData<CSplittableItem>(item);
                s += $"[portions={split.RemainingCount}/{split.TotalCount}]";
            }
            if (em.HasComponent<CItemUndergoingProcess>(item))
            {
                var p = em.GetComponentData<CItemUndergoingProcess>(item);
                s += $"[proc {Name(p.Process)} {p.Progress:F2}{(p.IsBad ? " BAD" : "")}]";
            }
            return s;
        }

        static string Comps(EntityManager em, Entity e)
        {
            try
            {
                using (var types = em.GetComponentTypes(e, Allocator.Temp))
                    return string.Join(",", types.ToArray().Select(t => { try { return t.GetManagedType()?.Name ?? "?"; } catch { return "?"; } }));
            }
            catch { return "?"; }
        }
    }
}
