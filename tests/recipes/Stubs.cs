// Minimal game types: enough to run the production recipe solver on a gamedata.txt dump.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace UnityEngine
{
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x = x; this.y = y; this.z = z; }
        public float sqrMagnitude => x * x + y * y + z * z;
        public float magnitude => (float)Math.Sqrt(sqrMagnitude);
        public static Vector3 operator -(Vector3 a, Vector3 b) => new Vector3(a.x - b.x, a.y - b.y, a.z - b.z);
    }
    public struct Vector2Int { public int x, y; public Vector2Int(int x, int y) { this.x = x; this.y = y; } }
    public static class Mathf
    {
        public static int Max(int a, int b) => Math.Max(a, b);
        public static float Max(float a, float b) => Math.Max(a, b);
        public static float Abs(float a) => Math.Abs(a);
        public static float Clamp01(float a) => Math.Max(0, Math.Min(1, a));
    }
}
namespace Unity.Collections
{
    public enum Allocator { Temp, TempJob }
    public sealed class NativeArray<T> : List<T>, IDisposable { public void Dispose() { } public int Length => Count; }
}
namespace Unity.Entities
{
    using Unity.Collections;
    public struct Entity : IEquatable<Entity>
    {
        public int Index, Version;
        public static Entity Null => default;
        public bool Equals(Entity o) => Index == o.Index && Version == o.Version;
        public override bool Equals(object o) => o is Entity e && Equals(e);
        public override int GetHashCode() => Index;
        public static bool operator ==(Entity a, Entity b) => a.Equals(b);
        public static bool operator !=(Entity a, Entity b) => !a.Equals(b);
    }
    public sealed class DynamicBuffer<T> { readonly List<T> l = new List<T>(); public int Length => l.Count; public T this[int i] => l[i]; }
    public sealed class EntityQuery : IDisposable
    {
        public void Dispose() { }
        public NativeArray<T> ToComponentDataArray<T>(Allocator a) => new NativeArray<T>();
        public NativeArray<Entity> ToEntityArray(Allocator a) => new NativeArray<Entity>();
    }
    public sealed class EntityManager
    {
        readonly Dictionary<(Entity, Type), object> data = new Dictionary<(Entity, Type), object>();
        public void Set<T>(Entity e, T v) => data[(e, typeof(T))] = v;
        public bool Exists(Entity e) => e != Entity.Null;
        public bool HasComponent<T>(Entity e) => data.ContainsKey((e, typeof(T)));
        public T GetComponentData<T>(Entity e) => (T)data[(e, typeof(T))];
        public DynamicBuffer<T> GetBuffer<T>(Entity e) => new DynamicBuffer<T>();
        public EntityQuery CreateEntityQuery(params Type[] t) => new EntityQuery();
    }
}
namespace KitchenData
{
    [Flags] public enum ItemStorage { None = 0, StackableFood = 1, DirtyDish = 2 }
    public enum MenuPhase { Main, Starter, Side, Dessert }
    public enum Satisfaction { Impossible, Partial, Complete }
    public class GameDataObject { public int ID; public string name; }
    public class Process : GameDataObject { }
    public class Item : GameDataObject
    {
        public struct ItemProcess { public Process Process; public Item Result; public float Duration; public bool IsBad, RequiresWrapper; }
        public ItemStorage ItemStorageFlags;
        public List<ItemProcess> DerivedProcesses = new List<ItemProcess>();
        public Item SplitSubItem; public int SplitCount; public List<Item> SplitDepletedItems = new List<Item>();
        public bool SplitByComponents, SplitByCopying, AllowSplitMerging, PreventExplicitSplit; public Item SplitByComponentsHolder, SplitByComponentsWrapper;
        public Appliance DedicatedProvider; public Item DisposesTo, DirtiesTo;
        public List<Item> SatisfiedBy = new List<Item>(), NeedsIngredients = new List<Item>();
    }
    public class ItemGroup : Item
    {
        public struct ItemSet { public int Min, Max; public bool IsMandatory, OrderingOnly; public List<Item> Items; }
        public List<ItemSet> DerivedSets = new List<ItemSet>();
    }
    public interface IApplianceProperty { }
    public class Appliance : GameDataObject
    {
        public class ApplianceProcesses { public Process Process; public bool IsAutomatic; public float Speed; }
        public List<ApplianceProcesses> Processes = new List<ApplianceProcesses>();
        public List<IApplianceProperty> Properties = new List<IApplianceProperty>();
    }
    public class Dish : GameDataObject
    {
        public struct MenuItem { public Item Item; public MenuPhase Phase; }
        public List<MenuItem> UnlocksMenuItems = new List<MenuItem>();
        public List<Item> MinimumIngredients = new List<Item>();
    }
    public sealed class ItemList { public readonly List<int> Items; public ItemList(List<int> l) { Items = l; } public ItemList() { Items = new List<int>(); } public int Count => Items.Count; public int this[int i] => Items[i]; public bool IsNonGroup => Items.Count <= 1; }
    public sealed class ItemGroupData { public ItemGroup Group; }
    public struct ProcessPair { public bool IsBad, IsAutomatic; public int Process; }
    public sealed class ProcessesView
    {
        internal GameData D;
        public bool GetRelevantProcess(int item, int appliance, out ProcessPair pair)
        {
            pair = default;
            if (!D.TryGet<Item>(item, out var it) || !D.TryGet<Appliance>(appliance, out var ap)) return false;
            foreach (var p in it.DerivedProcesses)
                foreach (var a in ap.Processes)
                    if (a.Process == p.Process && !p.RequiresWrapper)
                    { pair = new ProcessPair { IsBad = p.IsBad, IsAutomatic = a.IsAutomatic, Process = p.Process.ID }; return true; }
            return false;
        }
    }
    public sealed class ItemSetView
    {
        internal GameData D;
        public ItemGroupData GetGroupData(int id) => new ItemGroupData { Group = D.Get<ItemGroup>().First(g => g.ID == id) };
        // Same rule the planner documents: a mandatory set under its minimum rejects the merge.
        public Satisfaction IsGroupSatisfied(ItemGroupData d, ItemList l)
        {
            var left = Enumerable.Range(0, l.Count).Select(i => l[i]).ToList();
            foreach (var s in d.Group.DerivedSets.Where(s => s.IsMandatory))
            {
                int n = 0; foreach (var m in s.Items) if (left.Remove(m.ID)) n++;
                if (n < s.Min) return Satisfaction.Impossible;
            }
            return Satisfaction.Partial;
        }
    }
    public sealed class GameData
    {
        public static GameData Main;
        public readonly ProcessesView ProcessesView = new ProcessesView();
        public readonly ItemSetView ItemSetView = new ItemSetView();
        readonly Dictionary<int, GameDataObject> all = new Dictionary<int, GameDataObject>();
        public IEnumerable<T> Get<T>() where T : GameDataObject => all.Values.OfType<T>();
        public bool TryGet<T>(int id, out T v) where T : GameDataObject { v = all.TryGetValue(id, out var o) ? o as T : null; return v != null; }
        static string Field(string line, string key)
        {
            var m = Regex.Match(line, @" " + key + @"=(.*?)(?= (?:procs|split|splitComp|satisfiedBy|needs|dirtiesTo|disposesTo|dedicated|consumed|mergeableSide|requiresCleaning|indisposable|sinkDisposable|props|applyToComps|canSide|autoCollapse|sets|depleted|byComp|copy|holder|wrapper|count|allowMerge|noExplicit|menu|minIngr|reqProc|layer|purchasable|type|diff)\b|\]?$)");
            return m.Success ? m.Groups[1].Value.Trim() : null;
        }
        static string List(string line, string key)
        {
            int i = line.IndexOf(" " + key + "=[", StringComparison.Ordinal); if (i < 0) return "";
            i += key.Length + 3; int e = line.IndexOf(']', i); return line.Substring(i, e - i);
        }
        public static GameData Load(string path)
        {
            var d = new GameData(); d.ProcessesView.D = d.ItemSetView.D = d;
            var items = new Dictionary<string, Item>(); var procs = new Dictionary<string, Process>(); var appl = new Dictionary<string, Appliance>();
            var lines = File.ReadAllLines(path); var rows = new List<(string line, GameDataObject o)>();
            foreach (var line in lines)
            {
                var m = Regex.Match(line, @"^(PROC|ITEM|APPL|DISH) (-?\d+) (.*?) +(GROUP )?(?:enabling=|cat=|layer=|type=)"); if (!m.Success) continue;
                GameDataObject o = m.Groups[1].Value == "PROC" ? new Process() : m.Groups[1].Value == "APPL" ? new Appliance() : m.Groups[1].Value == "DISH" ? (GameDataObject)new Dish() : m.Groups[4].Success ? new ItemGroup() : new Item();
                o.ID = int.Parse(m.Groups[2].Value); o.name = m.Groups[3].Value.Trim(); d.all[o.ID] = o; rows.Add((line, o));
                if (o is Item i) items[o.name] = i; else if (o is Process p) procs[o.name] = p; else if (o is Appliance a) appl[o.name] = a;
            }
            Item I(string n) => n != null && items.TryGetValue(n.Trim(), out var v) ? v : null;
            foreach (var (line, o) in rows)
            {
                if (o is Item it)
                {
                    if (line.Contains("DirtyDish")) it.ItemStorageFlags |= ItemStorage.DirtyDish;
                    foreach (var s in List(line, "procs").Split(new[] { "; " }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        var m = Regex.Match(s, @"^(.*?)->(.*?)( BAD)?( WRAP)? ([\d.]+)$"); if (!m.Success) throw new Exception(s);
                        it.DerivedProcesses.Add(new Item.ItemProcess { Process = procs[m.Groups[1].Value], Result = I(m.Groups[2].Value), IsBad = m.Groups[3].Success, RequiresWrapper = m.Groups[4].Success, Duration = float.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture) });
                    }
                    var sp = Regex.Match(line, @" split=(.*?)x(\d+) depleted=\[(.*?)\]");
                    if (sp.Success) { it.SplitSubItem = I(sp.Groups[1].Value); it.SplitCount = int.Parse(sp.Groups[2].Value); it.SplitDepletedItems = sp.Groups[3].Value.Split(',').Select(I).Where(x => x != null).ToList(); }
                    var sc = Regex.Match(line, @" splitComp=\[byComp=(\w+) copy=(\w+) holder=(.*?) wrapper=(.*?) count=(\d+) allowMerge=(\w+) noExplicit=(\w+)");
                    if (sc.Success) { it.SplitByComponents = sc.Groups[1].Value == "True"; it.SplitByCopying = sc.Groups[2].Value == "True"; it.SplitByComponentsHolder = I(sc.Groups[3].Value); it.SplitByComponentsWrapper = I(sc.Groups[4].Value); it.SplitCount = int.Parse(sc.Groups[5].Value); it.AllowSplitMerging = sc.Groups[6].Value == "True"; it.PreventExplicitSplit = sc.Groups[7].Value == "True"; }
                    it.SatisfiedBy = List(line, "satisfiedBy").Split(',').Select(I).Where(x => x != null).ToList();
                    it.NeedsIngredients = List(line, "needs").Split(',').Select(I).Where(x => x != null).ToList();
                    it.DisposesTo = I(Field(line, "disposesTo")); it.DirtiesTo = I(Field(line, "dirtiesTo"));
                    var ded = Field(line, "dedicated"); if (ded != null) it.DedicatedProvider = appl[ded];
                    if (it is ItemGroup g)
                        foreach (var s in List(line, "sets").Split(new[] { " | " }, StringSplitOptions.RemoveEmptyEntries))
                        {
                            var m = Regex.Match(s, @"^(MAND )?(\d+)-(\d+)( ORDERONLY)?: (.*)$");
                            g.DerivedSets.Add(new ItemGroup.ItemSet { IsMandatory = m.Groups[1].Success, Min = int.Parse(m.Groups[2].Value), Max = int.Parse(m.Groups[3].Value), OrderingOnly = m.Groups[4].Success, Items = m.Groups[5].Value.Split(',').Select(n => I(n) ?? throw new Exception("item " + n)).ToList() });
                        }
                }
                else if (o is Appliance a)
                {
                    foreach (var s in List(line, "procs").Split(new[] { "; " }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        var m = Regex.Match(s, @"^(.*?)(\(auto\))?x([\d.]+)/(\w+)$");
                        a.Processes.Add(new Appliance.ApplianceProcesses { Process = procs[m.Groups[1].Value], IsAutomatic = m.Groups[2].Success, Speed = float.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) });
                    }
                    if (Regex.IsMatch(line, @"[\[ ]CItemHolder[;\]]")) a.Properties.Add(new Kitchen.CItemHolder());
                    var ip = Regex.Match(line, @"CItemProvider\{Item=(-?\d+)"); if (ip.Success) a.Properties.Add(new Kitchen.CItemProvider { DefaultProvidedItem = int.Parse(ip.Groups[1].Value) });
                    var vp = Regex.Match(line, @"Provide1=(-?\d+),Provide2=(-?\d+),Provide3=(-?\d+)"); if (vp.Success) a.Properties.Add(new Kitchen.CVariableProvider { Provide1 = int.Parse(vp.Groups[1].Value), Provide2 = int.Parse(vp.Groups[2].Value), Provide3 = int.Parse(vp.Groups[3].Value) });
                }
                else if (o is Dish dish)
                {
                    foreach (Match m in Regex.Matches(List(line, "menu"), @"([^,].*?)\((\w+)\)(?:, |$)"))
                        dish.UnlocksMenuItems.Add(new Dish.MenuItem { Item = I(m.Groups[1].Value), Phase = (MenuPhase)Enum.Parse(typeof(MenuPhase), m.Groups[2].Value) });
                    dish.MinimumIngredients = List(line, "minIngr").Split(',').Select(I).Where(x => x != null).ToList();
                }
            }
            return Main = d;
        }
    }
}
namespace Kitchen
{
    using KitchenData; using Unity.Entities; using UnityEngine;
    public struct CItemHolder : IApplianceProperty { }
    public struct CItemProvider : IApplianceProperty { public int ProvidedItem, DefaultProvidedItem, Available, Maximum; public bool DirectInsertionOnly; public ItemList ProvidedComponents; public bool HasAvailableItems() => Available > 0; }
    public struct CItem { public int ID; public ItemList Items; public bool IsGroup; }
    public struct CVariableProvider : IApplianceProperty { public int Provide1, Provide2, Provide3, Provide, Current; }
    public struct CItemUndergoingProcess { public float Progress; public bool IsBad; public int Process; }
    public struct CAppliance { public int ID; }
    public struct CDynamicItemProvider { public ItemStorage StorageFlags; }
    public struct CItemStorage { public int Capacity; }
    public struct CItemStored { public Entity StoredItem; }
    public struct CApplianceExternalBin { } public struct CApplianceTable { } public struct CApplianceBin { } public struct CApplianceSinkBin { }
    public struct CConveyPushItems { } public struct CAutomatedInteractor { } public struct CRequiresActivation { }
    public struct CMenuItem { public int Item; public MenuPhase Phase; }
    public struct CDisplayedItem { public bool IsComplete, IsSide; public int ItemID, ExtraID; public Entity Item; public Vector3 SeatPosition, TablePosition; }
}
