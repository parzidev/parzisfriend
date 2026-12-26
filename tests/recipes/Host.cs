// The part of the mod the solver talks to, without a running game.
using System;
using System.Collections.Generic;
using System.Linq;
using Kitchen;
using KitchenData;
using Unity.Entities;
using UnityEngine;
namespace ChefBot
{
    public enum BotRole { All, Cook, Server, Dishwasher }
    sealed class HostAgent { public BotRole Role; public int Index; }
    sealed class HostConfig { public readonly List<Vector2Int> Stash = new List<Vector2Int>(), AllOutputCells = new List<Vector2Int>(); public bool ServeSides = true; }
    sealed class Nav { public static Vector2Int Cell(Vector3 p) => new Vector2Int((int)p.x, (int)p.z); public List<Vector2Int> StandingCells(Vector3 p) => new List<Vector2Int> { Cell(p) }; }
    static class Dump
    {
        public static string Dir = ".";
        public static string Name(int id) => id == 0 ? "-" : GameData.Main.TryGet<GameDataObject>(id, out var o) ? o.name + "#" + id : "#" + id;
    }
    public partial class ChefBotSystem
    {
        internal readonly EntityManager EntityManager = new EntityManager();
        internal GameData Data => GameData.Main;
        HostAgent cur = null; readonly HostConfig cfg = new HostConfig(); readonly Nav nav = new Nav();
        readonly HashSet<Entity> Reserved = new HashSet<Entity>();
        readonly MachinePolicy machines = new MachinePolicy();
        internal static string LastLog = ""; internal static readonly SortedSet<string> Warnings = new SortedSet<string>(); internal float Now = 0; Vector3 MyPos => default; bool returnCounterKnown;
        static void Log(string s) { LastLog = s; if (s.StartsWith("warning")) Warnings.Add(s); }
        bool OnFire(Entity e) => false; bool CookStockClaimed(Appl a) => false; bool ServerBuffet(Appl a) => false; bool IsReturnCounter(Appl a) => false;
        bool ClaimedByOther(string s) => false; string MealStockClaim(Entity e) => ""; bool IsRackAppl(Appl a) => false;
        Entity HeldBy(Entity e) => default; Vector3 PosOf(Entity e) => default; List<Entity> AllAppliances() => new List<Entity>();
        int ItemId(Entity e) => e != Entity.Null && EntityManager.HasComponent<CItem>(e) ? EntityManager.GetComponentData<CItem>(e).ID : 0;
        float CookPickupCost(Appl a) => a.Pos.magnitude; bool Helping => false; int CookWalkSteps(Appl a) => (int)a.Pos.magnitude; float RouteCost(Appl a, int s, int o) => s;
        List<int> TacoComponents(Entity e) => new List<int>(); bool TryPartialSteakOrder(Order o, out Node n) { n = null; return false; }
        IEnumerable<int> TakeFrom(Entity e, int i) { yield break; } IEnumerable<int> PutOn(Entity e) { yield break; } IEnumerable<int> ExecHand(Node n, int d) { yield break; }
        IEnumerable<int> Go(Entity e) { yield break; } IEnumerable<int> Work(Entity e, Func<bool> f, float t, Action a = null) { yield break; } IEnumerable<int> Pause(float t) { yield break; }
        Entity MyHeld() => default; bool R; bool CanEmptyVessel() => true; internal int TestOpen; bool OrdersWant(int portion) => portion == TestOpen; int OrdersFor(int portion) => portion == TestOpen ? 1 : 0;
        float StepTrouble(NK kind, int item) => 0;
        readonly Dictionary<Entity, float> parkedPlates = new Dictionary<Entity, float>(); void CounterMissed(List<Vector3> pts, float best) { }
    }
}
