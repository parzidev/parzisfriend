using System;
using System.Collections.Generic;
using System.Linq;
using Controllers;
using Kitchen;
using KitchenData;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;
using UnityEngine.InputSystem;

namespace ChefBot
{
    /// <summary>Player-facing controls: config, hotkeys for marking counters, the on-screen overlay and the stock list.</summary>
    public partial class ChefBotSystem
    {
        ChefConfig cfg = new ChefConfig();
        public ChefConfig Cfg => cfg;
        /// <summary>The stock list the map window is editing: one bot's own recipes, or the shared list.</summary>
        public List<MakeEntry> EditList { get { return (MapData.SelectedBot >= 0 && MapData.SelectedBot < agents.Count) ? agents[MapData.SelectedBot].Spec.Make : cfg.Make; } }
        public int MarkIndex => markIndex;
        float mapAt;
        bool cfgLoaded;
        int markIndex;
        public string Status = "";
        float hudAt, hudVisibleUntil;
        GameObject hudGo;

        void EnsureHud()
        {
            if (hudGo != null) return;
            hudGo = new GameObject("parzisfriendHud");
            UnityEngine.Object.DontDestroyOnLoad(hudGo);
            hudGo.AddComponent<ChefBotHud>();
            hudGo.AddComponent<ChefBotMapUi>();
        }

        void LoadConfig()
        {
            BuildIndexes();
            cfg = ChefConfig.Load(allItems);
            BuildAgentsFromConfig();
            cfgLoaded = true;
            Log($"config loaded from {ChefConfig.FilePath}: {cfg.Make.Count} shared make lines, {cfg.Bots.Count} bot(s), {cfg.AllOutputCells.Count()} output cells, {cfg.Stash.Count} stash cells");
            foreach (var p in cfg.Problems) Log("config problem: " + p);
        }

        static string RawName(int id) => GameData.Main != null && GameData.Main.TryGet<Item>(id, out var it) ? it.name : "#" + id;

        List<string> MarkTargets()
        {
            var l = new List<string> { "*" };
            foreach (var m in cfg.Make.Concat(agents.SelectMany(ag2 => ag2.Spec.Make))) if (!l.Contains(m.ItemName)) l.Add(m.ItemName);
            try
            {
                Snapshot();
                foreach (int mi in MenuItems()) foreach (var t in PrepTargets(mi)) { string n = RawName(t.item); if (!l.Contains(n)) l.Add(n); }
            }
            catch (Exception e) { Log("mark targets: " + e.Message); }
            return l;
        }

        string CurrentMarkTarget()
        {
            var t = MarkTargets();
            if (markIndex >= t.Count) markIndex = 0;
            return t[markIndex];
        }

        /// <summary>The appliance a human (not the bot) is currently facing / aiming at.</summary>
        Entity HumanFaced()
        {
            var em = EntityManager;
            using (var q = em.CreateEntityQuery(typeof(CPlayer), typeof(CPosition)))
            using (var ents = q.ToEntityArray(Allocator.TempJob))
            using (var ps = q.ToComponentDataArray<CPlayer>(Allocator.TempJob))
                for (int i = 0; i < ps.Length; i++)
                {
                    if (IsBotUser(ps[i].ID) || ps[i].InputSource != InputSourceIdentifier.Identifier) continue;
                    if (!em.HasComponent<CAttemptingInteraction>(ents[i])) continue;
                    var t = em.GetComponentData<CAttemptingInteraction>(ents[i]).Target;
                    if (t != Entity.Null && em.Exists(t) && em.HasComponent<CAppliance>(t)) return t;
                }
            return Entity.Null;
        }

        void MarkFaced(bool output)
        {
            Snapshot();
            var t = HumanFaced();
            if (t == Entity.Null) { Status = "Stand next to a counter and look at it, then press the key again."; Log(Status); return; }
            var a = AppOf(t);
            if (a == null || !IsStash(a)) { Status = "That is not a plain counter (" + (a != null ? a.Name : "?") + ")."; Log(Status); return; }
            var cell = Nav.Cell(a.Pos);
            string key = CurrentMarkTarget();
            if (output)
            {
                bool had = cfg.Outputs.TryGetValue(key, out var mine) && mine.Contains(cell);
                foreach (var s in cfg.Outputs.Values) s.Remove(cell);
                cfg.Stash.Remove(cell);
                if (!had)
                {
                    if (!cfg.Outputs.TryGetValue(key, out mine)) cfg.Outputs[key] = mine = new HashSet<Vector2Int>();
                    mine.Add(cell);
                }
                Status = (had ? "Unmarked " : "Marked ") + "counter " + cell.x + "," + cell.y + (had ? "" : " as OUTPUT for " + (key == "*" ? "any product" : key));
            }
            else
            {
                bool had = cfg.Stash.Contains(cell);
                foreach (var s in cfg.Outputs.Values) s.Remove(cell);
                if (had) cfg.Stash.Remove(cell); else cfg.Stash.Add(cell);
                Status = (had ? "Unmarked " : "Marked ") + "counter " + cell.x + "," + cell.y + (had ? "" : " as STASH (working counter)");
            }
            cfg.Save();
            Log(Status);
        }

        void HandleControlKeys(Keyboard kb)
        {
            bool used = false;
            if (kb.f1Key.wasPressedThisFrame) { MapData.Open = !MapData.Open; mapAt = 0; used = true; }
            if (kb.f2Key.wasPressedThisFrame) { LoadConfig(); Status = "Config reloaded" + (cfg.Problems.Count > 0 ? " - " + cfg.Problems.Count + " problem(s), see below" : ""); used = true; }
            if (kb.f3Key.wasPressedThisFrame) { var t = MarkTargets(); markIndex = (markIndex + 1) % t.Count; Status = "Marking counters for: " + (t[markIndex] == "*" ? "any product" : t[markIndex]); used = true; }
            if (kb.f4Key.wasPressedThisFrame) { cfg.Outputs.Clear(); cfg.Stash.Clear(); cfg.Save(); Status = "All counter marks cleared"; used = true; }
            if (kb.f5Key.wasPressedThisFrame) { MarkFaced(true); used = true; }
            if (kb.f6Key.wasPressedThisFrame) { MarkFaced(false); used = true; }
            if (kb.f7Key.wasPressedThisFrame) { UiAddBot(new[] { BotRole.Cook, BotRole.Server, BotRole.Dishwasher }[agents.Count % 3]); used = true; }
            if (used) hudVisibleUntil = Now + 25f;
        }

        void UpdateMap()
        {
            if (!MapData.Open || Now - mapAt < 0.5f) return;
            mapAt = Now;
            if (!HasSingleton<SLayout>()) return;
            try { RefreshMapData(); } catch (Exception e) { Log("map refresh: " + e.Message); }
        }

        void RefreshMapData()
        {
            RebuildNavigation();
            Snapshot();
            var cells = new List<MapCell>();
            foreach (var a in Appls)
            {
                string kind = null;
                if (IsStash(a)) kind = "counter";
                else if (a.IsTable) kind = "table";
                else if (a.IsBin) kind = "bin";
                else if (a.IsProvider && !a.IsSink) kind = "source";
                else if (a.IsSink || (a.HasHolder && a.Def != null && a.Def.Processes != null && a.Def.Processes.Count > 0)) kind = "station";
                if (kind == null) continue;
                cells.Add(new MapCell { C = Nav.Cell(a.Pos), Name = a.Name, Kind = kind, Held = a.HeldId != 0 ? RawName(a.HeldId) : "" });
            }
            MapData.Cells = cells;
            MapData.Floor = nav.RoomCells();

            var botMarks = new List<KeyValuePair<Vector3, string>>();
            foreach (var ag in agents)
            {
                var pe = FindPlayer(ag.UserId);
                if (pe != Entity.Null && EntityManager.HasComponent<CPosition>(pe))
                    botMarks.Add(new KeyValuePair<Vector3, string>(EntityManager.GetComponentData<CPosition>(pe).Position, (ag.Index + 1) + (ag.Role == BotRole.Cook ? "C" : ag.Role == BotRole.Server ? "S" : ag.Role == BotRole.Dishwasher ? "W" : "A")));
            }
            MapData.Bots = botMarks;
            var humans = new List<Vector3>();
            using (var q = EntityManager.CreateEntityQuery(typeof(CPlayer), typeof(CPosition)))
            using (var ps = q.ToComponentDataArray<CPlayer>(Allocator.TempJob))
            using (var pos = q.ToComponentDataArray<CPosition>(Allocator.TempJob))
                for (int i = 0; i < ps.Length; i++) if (!IsBotUser(ps[i].ID)) humans.Add(pos[i].Position);
            MapData.Humans = humans;

            if (MapData.SelectedBot >= agents.Count) MapData.SelectedBot = -1;
            MapData.Products = MarkTargets();
            if (markIndex >= MapData.Products.Count) markIndex = 0;

            // things that can be added to the stock list
            var cand = new List<AddCand>();
            foreach (int mi in MenuItems())
                foreach (var t in PrepTargets(mi, all: true))
                {
                    var ex = t.extras ?? new List<int>();
                    bool dup = EditList.Any(m => m.Item == t.item && m.Extras.Count == ex.Count && !m.Extras.Except(ex).Any())
                               || cand.Any(c => c.Item == t.item && c.Extras.Count == ex.Count && !c.Extras.Except(ex).Any());
                    if (dup) continue;
                    cand.Add(new AddCand { Item = t.item, Extras = ex, Label = RawName(t.item) + (ex.Count > 0 ? "  +  " + string.Join(", ", ex.Select(RawName)) : "") });
                }
            // side dishes on the menu (corn on the cob ...) - listed even when something is still missing in the kitchen
            foreach (int side in SideItems())
            {
                if (EditList.Any(m => m.Item == side) || cand.Any(c => c.Item == side)) continue;
                bool ok = Plan(side, new HashSet<int>(), 0, noLoose: true) != null;
                cand.Add(new AddCand { Item = side, Extras = new List<int>(), Label = RawName(side) + (ok ? "  (side dish)" : "  (side dish - needs more in the kitchen)") });
            }
            MapData.AddCandidates = cand;

            // toppings for the selected line
            var tops = new List<KeyValuePair<int, string>>();
            if (MapData.SelectedEntry >= 0 && MapData.SelectedEntry < EditList.Count)
            {
                banToppings.Clear();
                var canon = Plan(EditList[MapData.SelectedEntry].Item, new HashSet<int>(), 0, noLoose: true);
                if (canon != null)
                {
                    var seen = new HashSet<int>();
                    void Walk(Node k)
                    {
                        if (k.Kind == NK.Compose && Data.TryGet<ItemGroup>(k.Item, out var g))
                            foreach (var set in g.DerivedSets ?? new List<ItemGroup.ItemSet>())
                            {
                                if (set.OrderingOnly || set.IsMandatory || set.Min > 0) continue;
                                foreach (var m in set.Items) if (C(m.ID) < INF && seen.Add(m.ID)) tops.Add(new KeyValuePair<int, string>(m.ID, m.name));
                            }
                        if (k.Child != null) Walk(k.Child);
                        foreach (var p in k.Parts) Walk(p);
                    }
                    Walk(canon);
                }
            }
            MapData.ToppingChoices = tops;
        }

        // ---------- actions from the map window ----------
        public void UiClickCell(Vector2Int cell, bool left)
        {
            bool isOut = cfg.Outputs.Values.Any(s => s.Contains(cell));
            bool isStash = cfg.Stash.Contains(cell);
            foreach (var s in cfg.Outputs.Values) s.Remove(cell);
            cfg.Stash.Remove(cell);
            string key = markIndex < MapData.Products.Count ? MapData.Products[markIndex] : "*";
            if (left)
            {
                if (isOut) { cfg.Stash.Add(cell); Status = $"Counter {cell.x},{cell.y}: STASH"; }
                else if (!isStash)
                {
                    if (!cfg.Outputs.TryGetValue(key, out var set)) cfg.Outputs[key] = set = new HashSet<Vector2Int>();
                    set.Add(cell);
                    Status = $"Counter {cell.x},{cell.y}: OUTPUT for " + (key == "*" ? "any product" : key);
                }
                else Status = $"Counter {cell.x},{cell.y}: unmarked";
            }
            else Status = $"Counter {cell.x},{cell.y}: unmarked";
            cfg.Save();
        }

        public void UiSetProduct(int i) { markIndex = i; }

        /// <summary>Find items by name (any item in the game) and say whether this kitchen can make them.</summary>
        public void UiSearch(string text)
        {
            uiQueue.Enqueue(() =>
            {
                var res = new List<ItemOption>();
                text = (text ?? "").Trim();
                if (text.Length >= 1 && GameData.Main != null && HasSingleton<SLayout>())
                {
                    BuildIndexes();
                    Snapshot();
                    banToppings.Clear();
                    foreach (var it in allItems.Where(i => (i.name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 || UiLanguage.Item(i.name).IndexOf(text, StringComparison.CurrentCultureIgnoreCase) >= 0)).OrderBy(i => UiLanguage.Item(i.name)).Take(14))
                    {
                        bool ok = Plan(it.ID, new HashSet<int>(), 0, noLoose: true) != null;
                        string note = ok ? "" : (it.DedicatedProvider != null ? "needs a " + it.DedicatedProvider.name : "cannot be made in this kitchen yet");
                        res.Add(new ItemOption { Item = it.ID, Name = it.name, Feasible = ok, Note = note });
                    }
                }
                MapData.SearchResults = res;
            });
        }
        public void UiClearMarks() { cfg.Outputs.Clear(); cfg.Stash.Clear(); cfg.Save(); Status = "All counter marks cleared"; }
        public void UiSetLearning(bool on)
        {
            if (cfg.Learning == on) return;
            // Keep what was learned up to this moment.
            if (!on && LearningSwitch.On && historyDay) { SaveTraining(false); SaveDemand(); }
            cfg.Learning = on; cfg.Save(); LearningSwitch.On = liveAuto || on;
            Log("LEARN switched " + (on ? "on" : "off"));
        }
        public void UiToggleFallback() { cfg.OutputFallback = !cfg.OutputFallback; cfg.Save(); }
        public void UiSelectEntry(int i) { MapData.SelectedEntry = i; mapAt = 0; }
        public void UiCount(int i, int d) { if (i < 0 || i >= EditList.Count) return; EditList[i].Count = Mathf.Clamp(EditList[i].Count + d, 1, 20); cfg.Save(); }
        public void UiMove(int i, int d)
        {
            int j = i + d;
            if (i < 0 || j < 0 || i >= EditList.Count || j >= EditList.Count) return;
            var t = EditList[i]; EditList[i] = EditList[j]; EditList[j] = t;
            if (MapData.SelectedEntry == i) MapData.SelectedEntry = j; else if (MapData.SelectedEntry == j) MapData.SelectedEntry = i;
            cfg.Save();
        }
        public void UiRemove(int i)
        {
            if (i < 0 || i >= EditList.Count) return;
            EditList.RemoveAt(i);
            if (MapData.SelectedEntry >= EditList.Count) MapData.SelectedEntry = -1;
            cfg.Save(); mapAt = 0;
        }
        public void UiAdd(int itemId, List<int> extras)
        {
            var me = new MakeEntry { Item = itemId, ItemName = RawName(itemId), Count = (extras != null && extras.Count > 0) ? 1 : 2, Raw = RawName(itemId) };
            if (extras != null) foreach (int x in extras) { me.Extras.Add(x); me.ExtraNames.Add(RawName(x)); }
            EditList.Add(me);
            MapData.SelectedEntry = EditList.Count - 1;
            cfg.Save(); mapAt = 0;
            Status = "Added " + RawName(itemId) + " - the bot now follows your list";
        }
        public void UiToggleTopping(int entry, int toppingId)
        {
            if (entry < 0 || entry >= EditList.Count) return;
            var m = EditList[entry];
            int idx = m.Extras.IndexOf(toppingId);
            if (idx >= 0) { m.Extras.RemoveAt(idx); m.ExtraNames.RemoveAt(idx); }
            else { m.Extras.Add(toppingId); m.ExtraNames.Add(RawName(toppingId)); }
            cfg.Save();
        }

        void UpdateHud()
        {
            UpdateMap();
            if (Now - hudAt < 0.2f) return;
            hudAt = Now;
            EnsureHud();
            ChefBotHud.Show = (enabled || Now < hudVisibleUntil) && !MapData.Open && !TrainingVisible;
            if (!ChefBotHud.Show) return;
            var lines = new List<string>
            {
                "parzisfriend  ·  " + (enabled ? UiText.T("Çalışıyor") : UiText.T("Durdu")) + "  ·  " + agents.Count + " bot",
                "F1 " + UiText.T("Ekip") + "   ·   F8 ▶/■   ·   F7 +",
            };
            if (!string.IsNullOrEmpty(Status) && !agents.Any(ag => ag.Status == Status)) lines.Add(ChefBotMapUi.StatusText(Status));
            foreach (var p in cfg.Problems.Take(3)) lines.Add(UiText.T("Ayar: ") + p);
            foreach (var ag in agents)
            {
                lines.Add(ChefBotMapUi.BotName(ag) + " · " + ChefBotMapUi.StatusText(ag.Status));
            }
            ChefBotHud.Lines = lines;

            var marks = new List<ChefBotHud.Marker>();
            foreach (var kv in cfg.Outputs)
                foreach (var c in kv.Value)
                    marks.Add(new ChefBotHud.Marker { World = new Vector3(c.x, 1.1f, c.y), Text = UiText.T("Çıkış") + " " + (kv.Key == "*" ? UiText.T("Tümü") : UiLanguage.Item(kv.Key)), Colour = new Color(0.216f, 0.396f, 0.31f, 1f) });
            foreach (var c in cfg.Stash)
                marks.Add(new ChefBotHud.Marker { World = new Vector3(c.x, 1.1f, c.y), Text = UiText.T("Depo"), Colour = new Color(0.65f, 0.25f, 0.18f, 1f) });
            ChefBotHud.Markers = marks;
        }

        // ---------- where things go ----------

        /// <summary>A free counter marked as OUTPUT for this product (specific marks first, then 'any product' marks).</summary>
        Entity BestOutput(string itemName, IEnumerable<Vector3> pts, out bool anyConfigured)
        {
            var spec = cfg.OutputCellsFor(itemName);
            var any = cfg.AnyOutputCells();
            anyConfigured = spec.Count + any.Count > 0;
            var list = pts.ToList();
            if (list.Count == 0) list.Add(MyPos);
            foreach (var cells in new[] { spec, any })
            {
                if (cells.Count == 0) continue;
                Appl best = null; float bd = 1e9f;
                foreach (var a in Appls)
                {
                    if (!IsStash(a) || a.Held != Entity.Null || Reserved.Contains(a.E) || !cells.Contains(Nav.Cell(a.Pos)) || !Reachable(a)) continue;
                    float d = 0;
                    foreach (var p in list) d += Mathf.Abs(a.Pos.x - p.x) + Mathf.Abs(a.Pos.z - p.z);
                    if (d < bd) { bd = d; best = a; }
                }
                if (best != null) return best.E;
            }
            return Entity.Null;
        }

        // ---------- toppings / variants ----------
        readonly Dictionary<int, HashSet<int>> formsCache = new Dictionary<int, HashSet<int>>();

        /// <summary>All the forms an ingredient can take inside a dish (raw, chopped, cooked-wrapped ...).</summary>
        HashSet<int> ToppingForms(int extra)
        {
            if (formsCache.TryGetValue(extra, out var c)) return c;
            BuildIndexes();
            var set = new HashSet<int> { extra };
            for (int round = 0; round < 3; round++)
                foreach (var x in set.ToList())
                {
                    if (wrapResults.TryGetValue(x, out var wr)) foreach (var r in wr) set.Add(r);
                    foreach (var kv in madeBy) foreach (var d in kv.Value) if (!d.Bad && d.Src.ID == x) set.Add(kv.Key);
                }
            formsCache[extra] = set;
            return set;
        }

        bool ItemHasTopping(Entity held, int extra)
        {
            if (held == Entity.Null || !EntityManager.HasComponent<CItem>(held)) return false;
            var forms = ToppingForms(extra);
            var il = EntityManager.GetComponentData<CItem>(held).Items;
            for (int i = 0; i < il.Count; i++) if (forms.Contains(il[i])) return true;
            return false;
        }

        // ---------- the stock list ----------
        class PrepEntry { public int Item; public List<int> Extras = new List<int>(); public int Want; public string Why; public int MenuItem; public string Name; public bool Manual; }

        List<PrepEntry> BuildPrepList()
        {
            var list = BuildPrepListBase();
            if (cfg.MakeSides)
                foreach (int side in SideItems())
                {
                    // Portion broccoli directly onto the ordered plate from one shared pot.
                    bool pot = side == BroccoliPolicy.Serving;
                    int stockItem = pot ? BroccoliPolicy.CookedPot : side;
                    if (!list.Any(x => x.Item == side || x.Item == stockItem)
                        && Plan(stockItem, new HashSet<int>(), 0, noLoose: true) != null)
                        list.Add(new PrepEntry { Item = stockItem, Want = pot ? 1 : 2, Why = "side dish", Name = RawName(stockItem) });
                }
            // Keep one shared batch when the earned menu permits mushroom sauce.
            if (MenuItems().Where(OwnsAutomaticMeal).Any(m => AvailableIngredientsFor(m).Contains(MushroomPolicy.Serving))
                && !list.Any(e => e.Item == MushroomPolicy.CookedPot)
                && Plan(MushroomPolicy.CookedPot, new HashSet<int>(), 0, noLoose: true) != null)
                list.Insert(0, new PrepEntry { Item = MushroomPolicy.CookedPot, Want = 1,
                    Why = "sauce", Name = RawName(MushroomPolicy.CookedPot) });
            // Both automatic prep paths share this list. Order production is independent.
            list.RemoveAll(e => !MeatDecision.AllowPrep(e.Item, e.Manual));
            return list;
        }

        List<PrepEntry> BuildPrepListBase()
        {
            var list = new List<PrepEntry>();
            var mine = (cur != null && cur.Spec.Make.Count > 0) ? cur.Spec.Make : cfg.Make;   // the bot's own recipes, else the shared list
            if (mine.Count > 0)
            {
                foreach (var m in mine) list.Add(new PrepEntry { Item = m.Item, Extras = m.Extras, Want = m.Count, Manual = true, Why = "your list", Name = m.ItemName });
                return list;
            }
            foreach (int menuItem in MenuItems().Where(OwnsAutomaticMeal))
                foreach (var t in PrepTargets(menuItem))
                    list.Add(new PrepEntry { Item = t.item, Extras = t.extras ?? new List<int>(), Want = t.want, Why = t.why, MenuItem = menuItem, Name = RawName(t.item) });
            return list;
        }

        /// <summary>Quietly keep things stocked, in the order of your list. The humans plate and serve.</summary>
        string lastTacoPlan;

        // Spare portions must never raise
        // the customer's demand or delay a delivery that is already possible.
        Entity PlainStockCounter()
        {
            if (!ServerOnDuty() || ManualTacoService() || ServerCounterRequested() || WaiterReturningEmpty()
                || !Appls.Any(a => EntityManager.HasComponent<CItemProvider>(a.E) && LiveTacoTraySource(a)))
                return Entity.Null;
            var orders = TacoServiceOrders();
            if (orders.Any(o => TacoPrep.WantsCheese(o.Comps, o.ExtraId))) return Entity.Null;
            int ready = TacoStock(false) + ServedTacoPortions(orders, false);
            int needed = orders.Count == 0 ? TacoPrep.PortionsPerTray : orders.Count;
            if (ready < needed || ready - needed >= SpareTacoPortions()) return Entity.Null;
            var shared = SharedTacoPrepCounter();
            if (shared != Entity.Null) return shared;
            var passes = Appls.Where(a => IsServiceCounter(a) && !IsReturnCounter(a) && WaiterCanReach(a)).ToList();
            if (passes.Count == 0) return Entity.Null;
            return Appls.Where(a => IsStash(a) && !a.IsTable && !ServerBuffet(a) && !IsServiceCounter(a)
                    && HeldBy(a.E) == Entity.Null && !Reserved.Contains(a.E)
                    && !cfg.AllOutputCells.Contains(Nav.Cell(a.Pos)) && Reachable(a))
                .OrderBy(TacoPrepWalkCost).ThenBy(a => passes.Min(p => (p.Pos - a.Pos).sqrMagnitude)).ThenBy(TacoCounterDistance)
                .FirstOrDefault(a => GoPath(new HashSet<Vector2Int>(nav.StandingCells(a.Pos))) != null)?.E ?? Entity.Null;
        }

        // One unplated cut can still become any doneness. Leave a second
        // interior counter free for plating or a hot-hob recovery.
        IEnumerable<int> RareReserve()
        {
            R = false;
            const int steak = -1034349623;
            const string key = "prep:rare-reserve";
            if (cur == null || cur.Role != BotRole.Cook || cur.Spec.Make.Count != 0 || cfg.Make.Count != 0
                || MyHeld() != Entity.Null || hobBatches.Count != 0 || ClaimedByOther(key)
                || !MenuItems().Contains(steak) || !OwnsAutomaticMeal(steak)) yield break;
            Snapshot();
            var orders = OpenMeals();
            var supply = HobSupply();
            bool looseCut = supply.Any(e => MeatDecision.Steak(ItemId(e)) || ItemId(e) == MeatDecision.Raw);
            if (LiveLearningActive) rareReservePolicy.ObserveStock(looseCut);
            var spaces = Appls.Where(a => IsStash(a) && !IsServiceCounter(a) && !ServerBuffet(a)
                && !IsReturnCounter(a) && !cfg.AllOutputCells.Contains(Nav.Cell(a.Pos))
                && HobFree(a) && HobSpeed(a) == 0 && CookWalkSteps(a) >= 0).ToList();
            if (!MeatDecision.CanReserveRare(orders.Count, MealTimingPolicy.Ready(orders, supply, MealMatches),
                looseCut, spaces.Count)) yield break;
            var hob = Appls.Where(a => HobFree(a) && HobSpeed(a) > 0 && HobSpeed(a) <= 1
                && !a.IsConveyor && CookWalkSteps(a) >= 0).OrderBy(a => CookWalkSteps(a)).FirstOrDefault();
            var source = Appls.FirstOrDefault(a => a.IsProvider && a.Prov.ProvidedItem == MeatDecision.Raw
                && Stocked(a.Prov) && Reachable(a) && CookWalkSteps(a) >= 0);
            if (hob == null || source == null) yield break;
            if (!ChooseRareReserve(orders.Count, spaces.Count, CookWalkSteps(hob), CookWalkSteps(source))) yield break;
            var spot = spaces.OrderBy(a => (a.Pos - hob.Pos).sqrMagnitude).First();
            Claim(key); Reserved.Add(hob.E); Reserved.Add(spot.E);
            bool reserveMade = false;
            Entity reserveCut = Entity.Null;
            try
            {
                Status = "Preparing rare steak";
                foreach (var step in TakeFrom(source.E, MeatDecision.Raw)) yield return step;
                if (!R || HeldBy(hob.E) != Entity.Null || HeldBy(spot.E) != Entity.Null) { R = false; yield break; }
                var cut = MyHeld();
                foreach (var step in PutOn(hob.E)) yield return step;
                if (!R || HeldBy(hob.E) != cut) { R = false; yield break; }
                // Stay beside the hob even if a new order arrives midway.
                foreach (var step in WaitFor(() => HeldIdOf(hob.E) != MeatDecision.Raw || OnFire(hob.E), 15f)) yield return step;
                if (OnFire(hob.E) || !MeatDecision.Steak(HeldIdOf(hob.E))) { R = false; yield break; }
                foreach (var step in TakeFrom(hob.E, 0)) yield return step;
                if (!R || !MeatDecision.Steak(ItemId(MyHeld())) || HeldBy(spot.E) != Entity.Null) { R = false; yield break; }
                var cooked = MyHeld();
                foreach (var step in PutOn(spot.E)) yield return step;
                R = R && HeldBy(spot.E) == cooked;
                reserveMade = R;
                if (R) reserveCut = cooked;
                if (R) { RecordServiceWork("made", cooked, spot.E); Log("PREP steak reserve " + ItemId(cooked) + " counter=" + spot.E.Index); }
            }
            finally
            {
                if (CompleteRareReservePreparation(reserveMade,reserveCut))
                    Log("RARE reserve prep=" + (reserveMade ? "made" : "failed"));
                Reserved.Remove(hob.E); Reserved.Remove(spot.E); Release(key);
            }
        }

        IEnumerable<int> DoPrep()
        {
            R = false;
            Snapshot();
            bool waitingOnSomething = false;
            tacoSwapBlocked = false;
            bool cookOnly = cur != null && cur.Role == BotRole.Cook;
            var prepList = BuildPrepList();
            bool automaticTacos = prepList.Any(e => e.MenuItem == TacoPrep.Individual);
            if (cookOnly && !automaticTacos)
            {
                prepList = LongestFirst(prepList);
                foreach (var step in StockInPieces(prepList)) yield return step;
                if (R || MyHeld() != Entity.Null) yield break;
                foreach (var step in SaveFood(15)) yield return step;
                if (R || MyHeld() != Entity.Null) yield break;
                foreach (var step in CookParts(15)) yield return step;
                if (R || MyHeld() != Entity.Null) yield break;
                prepList = prepList.Where(e => !InPieces(e)).ToList();   // what is still cooking is fetched when it is done
            }
            bool plainMenu = automaticTacos && !prepList.Any(e => e.MenuItem == TacoPrep.Individual
                && e.Extras.Contains(TacoPrep.Cheese));
            var waitingTacos = automaticTacos ? TacoServiceOrders() : new List<Order>();
            var tacoOrders = waitingTacos
                .Select(o => TacoPrep.WantsCheese(o.Comps ?? new List<int>(), o.ExtraId)).Distinct().ToList();
            if (automaticTacos)
            {
                if (cookOnly && serverNeedsCounter != Entity.Null)
                {
                    // Serve a fully covered order before carrying leftovers back
                    // into the kitchen. Leave the pass available for the return.
                    if (tacoOrders.Count == 1 && ServerOnDuty())
                    {
                        foreach (var step in PresentTacoTray(RawName(TacoPrep.Tray), tacoOrders[0], buffetOnly: true))
                            yield return step;
                        if (R || MyHeld() != Entity.Null) yield break;
                    }
                    foreach (var step in MakeRoomForServer()) yield return step;
                    if (R || MyHeld() != Entity.Null) yield break;
                }
                foreach (var step in ReclaimTacoBuffet(tacoOrders.Count == 1 ? (bool?)tacoOrders[0] : null, RawName(TacoPrep.Tray))) yield return step;
                if (R || MyHeld() != Entity.Null) yield break;
                if (tacoOrders.Count > 0)
                {
                    // Unrequested stock must not occupy the only buffet while an order is waiting.
                    prepList = prepList.Where(e => e.MenuItem != TacoPrep.Individual || tacoOrders.Contains(e.Extras.Contains(TacoPrep.Cheese)))
                        .OrderBy(e => e.MenuItem == TacoPrep.Individual ? tacoOrders.IndexOf(e.Extras.Contains(TacoPrep.Cheese)) : int.MaxValue).ToList();
                }
            }
            Dictionary<bool, int> tacoPortions = null;
            PortionPlan<bool> tacoPlan = null;
            if (automaticTacos && cookOnly)
            {
                tacoPortions = new Dictionary<bool, int> {
                    { false, TacoStock(false) + ServedTacoPortions(waitingTacos, false) },
                    { true, TacoStock(true) + ServedTacoPortions(waitingTacos, true) }
                };
                foreach (var entry in prepList.Where(e => e.MenuItem == TacoPrep.Individual))
                {
                    bool cheese = entry.Extras.Contains(TacoPrep.Cheese);
                    entry.Want = waitingTacos.Count == 0 ? TacoPreparationTarget(cheese)
                        : waitingTacos.Count(o => TacoPrep.WantsCheese(o.Comps, o.ExtraId) == cheese);
                }
                tacoPlan = new PortionPlan<bool>();
                foreach (var entry in prepList.Where(e => e.MenuItem == TacoPrep.Individual))
                {
                    bool cheese = entry.Extras.Contains(TacoPrep.Cheese);
                    tacoPlan.Demand(cheese, entry.Want);
                    tacoPlan.Supply(cheese, tacoPortions[cheese]);
                }
                var groups = waitingTacos.Select(o => o.Group).Distinct().ToList();
                var portions = tacoPortions;
                bool plainBeforeUpgrade = TacoTrayCapacity() == 1 && tacoPlan.Needed(false) > 0 && tacoPlan.Needed(true) > 0;
                // Supply the earliest waiting group first; cover a missing variety
                // before building another tray of an available variety.
                prepList = prepList.OrderBy(e => e.MenuItem == TacoPrep.Individual
                    ? groups.IndexOf(waitingTacos.FirstOrDefault(o => TacoPrep.WantsCheese(o.Comps, o.ExtraId) == e.Extras.Contains(TacoPrep.Cheese)).Group) : int.MaxValue)
                    .ThenBy(e => plainBeforeUpgrade && e.MenuItem == TacoPrep.Individual && e.Extras.Contains(TacoPrep.Cheese) ? 1 : 0)
                    .ThenBy(e => e.MenuItem == TacoPrep.Individual && portions[e.Extras.Contains(TacoPrep.Cheese)] == 0 ? 0 : 1)
                    .ThenByDescending(e => e.MenuItem == TacoPrep.Individual ? e.Want : 0)
                    .ThenBy(e => e.MenuItem == TacoPrep.Individual ? tacoOrders.IndexOf(e.Extras.Contains(TacoPrep.Cheese)) : int.MaxValue).ToList();
                string plan = string.Join(", ", prepList.Where(e => e.MenuItem == TacoPrep.Individual).Select(e =>
                    (e.Extras.Contains(TacoPrep.Cheese) ? "cheese" : "plain") + " demand=" + e.Want
                    + " portions=" + portions[e.Extras.Contains(TacoPrep.Cheese)]
                    + " make=" + TacoPrep.TraysNeeded(e.Want, portions[e.Extras.Contains(TacoPrep.Cheese)])));
                if (plan != lastTacoPlan) { lastTacoPlan = plan; Log("TACO plan " + plan); }
            }
            // Present either stocked variety before starting a missing variety.
            foreach (var ready in prepList.Where(e => e.MenuItem == TacoPrep.Individual && e.Item == TacoPrep.Tray))
            {
                foreach (var step in PresentTacoTray(ready.Name, ready.Extras.Contains(TacoPrep.Cheese))) yield return step;
                if (R || MyHeld() != Entity.Null) yield break;
            }
            // Return loose empties only when no requested taco variety is missing.
            if (automaticTacos && !tacoOrders.Any(cheese => TacoStock(cheese) + ServedTacoPortions(waitingTacos, cheese)
                < waitingTacos.Count(o => TacoPrep.WantsCheese(o.Comps, o.ExtraId) == cheese)))
            {
                foreach (var step in ReturnLooseTacoTray()) yield return step;
                if (R || MyHeld() != Entity.Null) yield break;
            }
            foreach (var e in prepList)
            {
                if (e.MenuItem != 0 && !OwnsAutomaticMeal(e.MenuItem)) continue;
                int key = e.Item * 31 + e.Extras.Aggregate(7, (h, x) => h * 17 + x);
                if (failUntil.TryGetValue(key, out float until) && Now < until) { waitingOnSomething = true; continue; }
                string claimKey = "prep:" + key;
                string automaticKey = cookOnly && e.MenuItem != 0 && e.MenuItem != TacoPrep.Individual
                    ? AutomaticMealClaim(e.MenuItem) : null;
                if (ClaimedByOther(claimKey) || (automaticKey != null && ClaimedByOther(automaticKey))
                    || (plainMenu && e.MenuItem == TacoPrep.Individual && ClaimedByOther("taco:plain-reserve")))
                { waitingOnSomething = true; continue; }

                // which toppings must NOT be in stock items of this kind (plain pizza must not contain salami ...)
                banToppings.Clear();
                var canon = Plan(e.Item, new HashSet<int>(), 0, noLoose: true);
                var ban = canon != null ? ToppingsOf(canon) : new HashSet<int>();
                foreach (int x in e.Extras) ban.ExceptWith(ToppingForms(x));
                banToppings = ban;

                bool autoTaco = e.MenuItem == TacoPrep.Individual && e.Item == TacoPrep.Tray;
                bool needsTacoDestination = autoTaco && !cookOnly && TacoDestination(e.Name, e.Extras.Contains(TacoPrep.Cheese), out _) != Entity.Null;
                int stock = autoTaco && cookOnly ? tacoPortions[e.Extras.Contains(TacoPrep.Cheese)] : Appls.Count(a => autoTaco
                    ? (!a.IsTable || (!cookOnly && !needsTacoDestination && TacoTableNeeded(a, e.Extras.Contains(TacoPrep.Cheese)))) && a.HeldId == TacoPrep.Tray && TacoPrep.MatchesVariant(a.HeldId, TacoComponents(a.Held), e.Extras.Contains(TacoPrep.Cheese))
                    : (!cookOnly || !a.IsTable) && a.HeldId == e.Item && LooseOk(a) && e.Extras.All(x => ItemHasTopping(a.Held, x)));
                if (autoTaco && cookOnly ? tacoPlan.Batches(e.Extras.Contains(TacoPrep.Cheese), TacoPrep.PortionsPerTray) == 0 : stock >= e.Want || (!autoTaco && !LeavesVessel(e, prepList))) continue;

                if (autoTaco && cookOnly && waitingTacos.Count > 0)
                {
                    bool cheese = e.Extras.Contains(TacoPrep.Cheese);
                    var live = TacoServiceOrders();
                    int needed = live.Count(o => TacoPrep.WantsCheese(o.Comps, o.ExtraId) == cheese);
                    int available = TacoStock(cheese) + ServedTacoPortions(live, cheese);
                    if (available >= needed || AwaitTacoPickup(cheese, needed, available, live)) continue;
                }

                var upgradeRecipe = new Node { Kind = NK.Compose, Item = TacoPrep.Tray,
                    Parts = new List<Node> { new Node { Item = TacoPrep.Cheese } } };
                bool upgradeOnly = autoTaco && e.Extras.Count == 1 && e.Extras.Contains(TacoPrep.Cheese)
                    && UpgradeableTacoCounter(upgradeRecipe) != null;
                var fresh = upgradeOnly ? upgradeRecipe : Clone(Plan(e.Item, new HashSet<int>(), 0, noLoose: true));
                if (fresh == null && autoTaco && cookOnly) fresh = PlainTacoRecipe();
                if (fresh == null) { waitingOnSomething = true; if (Now - lastPrepLog > 30f) { lastPrepLog = Now; Log("cannot make " + e.Name + " in this kitchen"); } continue; }
                bool extrasOk = true;
                foreach (int x in e.Extras)
                {
                    if (Closure(fresh).Contains(x)) continue;
                    if (!AddExtra(fresh, x)) { Log($"cannot add {RawName(x)} to {e.Name}"); extrasOk = false; }
                }
                if (!extrasOk) { failUntil[key] = Now + (autoTaco ? 2f : 60f); continue; }

                // is there somewhere to put the result?
                var pts = NodePositions(fresh); pts.Add(MyPos);
                var outSpot = BestOutput(e.Name, pts, out bool anyConfigured);
                if (autoTaco) outSpot = TacoDestination(e.Name, e.Extras.Contains(TacoPrep.Cheese), out anyConfigured);
                if (outSpot == Entity.Null)
                {
                    if (autoTaco && cookOnly && FreeStashCount() <= 1 && ReusableTacoCounter(fresh) == null && UpgradeableTacoCounter(fresh) == null
                        && Appls.Any(a => a.Id == TacoPrep.Buffet && a.Held != Entity.Null)
                        && !(tacoOrders.Count == 1 && stock == 0))
                    {
                        waitingOnSomething = true;
                        continue;
                    }
                    if (anyConfigured && !cfg.OutputFallback && !cookOnly)
                    {
                        Status = "Waiting: output counters for " + e.Name + " are full";
                        if (Now - lastPrepLog > 15f) { lastPrepLog = Now; Log(Status); }
                        yield break;
                    }
                    if (FreeStashCount() < 2 && !(e.Item == TacoPrep.Tray && (UpgradeableTacoCounter(fresh) != null || ReusableTacoCounter(fresh) != null || FreeTacoCounter() != Entity.Null)))
                    {
                        Status = "Waiting: no free counter for " + e.Name;
                        if (Now - lastPrepLog > 15f) { lastPrepLog = Now; Log(Status + " (clear a counter or mark OUTPUT counters with F5)"); }
                        yield break;
                    }
                }

                // An in-progress tray temporarily occupies both a counter and
                // a tray slot. Keep the large group's target stable until delivery.
                bool largeBatch = autoTaco && cookOnly && waitingTacos.Count == 0 && e.Want > TacoPrep.PortionsPerTray;
                string batchKey = e.Extras.Contains(TacoPrep.Cheese) ? "taco:batch:cheese" : "taco:batch:plain";
                Claim(claimKey);
                if (automaticKey != null) Claim(automaticKey);
                if (largeBatch) Claim(batchKey);
                try
                {
                    Reserved.Clear();
                    if (outSpot != Entity.Null && !(autoTaco && FreeTacoCounter() == outSpot)) Reserved.Add(outSpot);
                    Status = $"Making {e.Name}" + (e.Extras.Count > 0 ? " with " + string.Join(", ", e.Extras.Select(RawName)) : "") + $" ({stock}/{e.Want} ready)";
                    PrepStarted(e.MenuItem);
                    Log($"PREP {e.Name} (stock {stock}/{e.Want}, {e.Why})" + (e.Extras.Count > 0 ? " with " + string.Join(", ", e.Extras.Select(RawName)) : ""));
                    foreach (var _ in ExecHand(fresh, 1, stockPrep: true)) yield return 0;
                    if (R && autoTaco && MyHeld() == Entity.Null) { Reserved.Clear(); yield break; }
                    if (!R) { failUntil[key] = Now + (autoTaco ? 2f : 20f); Reserved.Clear(); yield break; }
                    if (outSpot != Entity.Null) Reserved.Remove(outSpot);
                    Snapshot();
                    var spot = BestOutput(e.Name, NodePositions(fresh).Concat(new[] { MyPos }), out bool configuredNow);
                    if (spot == Entity.Null && configuredNow && !cfg.OutputFallback && !cookOnly)
                    {
                        Log("PREP failed: configured output occupied for " + e.Name);
                        failUntil[key] = Now + (autoTaco ? 2f : 20f);
                        Reserved.Clear();
                        var parking = Appls.FirstOrDefault(a => IsStash(a) && !EntityManager.HasComponent<CProvidesBuffet>(a.E)
                            && !IsReturnCounter(a) && a.Held == Entity.Null && !cfg.AllOutputCells.Contains(Nav.Cell(a.Pos)) && Reachable(a));
                        if (parking != null)
                            foreach (var step in PutOn(parking.E)) yield return step;
                        R = false;
                        yield break;
                    }
                    if (autoTaco) spot = TacoDestination(e.Name, e.Extras.Contains(TacoPrep.Cheese), out configuredNow);
                    bool tacoParked = autoTaco && cookOnly && spot == Entity.Null;
                    if (spot == Entity.Null) spot = e.Item == TacoPrep.Tray ? FreeTacoCounter() : BestStash(NodePositions(fresh).Concat(new[] { MyPos }));
                    if (spot == Entity.Null) { foreach (var _ in DropHeld()) yield return 0; Reserved.Clear(); yield break; }
                    if (autoTaco)
                    {
                        foreach (var _ in PutPreparedTaco(spot)) yield return 0;
                    }
                    else
                    {
                        var made = MyHeld();
                        CookTurn placement = null;
                        if (cookOnly && !configuredNow && cur.Spec.Make.Count == 0
                            && cfg.Make.Count == 0 && e.Item != TacoPrep.Tray && made != Entity.Null)
                            spot = ChooseCookStockPass(spot, out placement);
                        bool placed = false;
                        if (placement != null) Reserved.Add(spot);
                        try
                        {
                            foreach (var _ in PutOn(spot)) yield return 0;
                            placed = R && made != Entity.Null && HeldBy(spot) == made;
                            if (placed) RecordServiceWork("made", made, spot);
                        }
                        finally { FinishCookPass(placement, placed); }
                    }
                    Reserved.Clear();
                    if (tacoParked && Appls.Any(a => a.Id == TacoPrep.Buffet) && FreeTacoCounter() == Entity.Null)
                        Status = "Waiting: free counter needed to swap buffet trays";
                    Log("stocked " + e.Name + (e.Extras.Count > 0 ? " with " + string.Join(", ", e.Extras.Select(RawName)) : "") + " -> " + R);
                    yield break;
                }
                finally
                {
                    if (largeBatch) Release(batchKey);
                    Release(claimKey);
                    if (automaticKey != null) Release(automaticKey);
                }
            }
            if (automaticTacos && cookOnly && (plainMenu || waitingTacos.Count > 0) && !waitingOnSomething
                && !tacoSwapBlocked && MyHeld() == Entity.Null && !ClaimedByOther("taco:plain-reserve"))
            {
                var reserve = plainMenu ? PlainStockCounter() : PlainReserveCounter();
                if (reserve != Entity.Null)
                {
                    banToppings.Clear();
                    var recipe = PlainTacoRecipe();
                    if (recipe != null)
                    {
                        Claim("taco:plain-reserve");
                        try
                        {
                            Status = "Preparing plain taco reserve";
                            foreach (var step in MakeTacoTray(recipe, 1, reserve)) yield return step;
                        }
                        finally { Release("taco:plain-reserve"); }
                        yield break;
                    }
                }
            }
            if (cookOnly && !waitingOnSomething && !automaticTacos)
            {
                foreach (var step in MealReserve()) yield return step;
                if (R || MyHeld() != Entity.Null) yield break;
                foreach (var step in RareReserve()) yield return step;
                if (R || MyHeld() != Entity.Null) yield break;
            }
            Status = tacoSwapBlocked ? "Waiting: free counter needed to swap buffet trays" : waitingOnSomething ? "Waiting - something is busy, retrying shortly" : "Idle - everything on your list is stocked";
            R = false;
        }
    }
}
