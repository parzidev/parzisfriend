using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ChefBot
{
    public class ItemOption { public int Item; public string Name; public bool Feasible; public string Note; }
    public class AddCand { public int Item; public List<int> Extras = new List<int>(); public string Label; }
    public struct MapCell { public Vector2Int C; public string Name; public string Kind; public string Held; }

    /// <summary>Data the map window shows. Filled by the system on the main thread, read by the window.</summary>
    public static class MapData
    {
        public static bool Open;
        public static List<MapCell> Cells = new List<MapCell>();
        public static List<Vector2Int> Floor = new List<Vector2Int>();
        public static List<KeyValuePair<Vector3, string>> Bots = new List<KeyValuePair<Vector3, string>>();
        public static List<Vector3> Humans = new List<Vector3>();
        public static List<string> Products = new List<string> { "*" };
        public static List<AddCand> AddCandidates = new List<AddCand>();
        public static List<KeyValuePair<int, string>> ToppingChoices = new List<KeyValuePair<int, string>>();
        public static int SelectedEntry = -1;
        public static List<ItemOption> SearchResults = new List<ItemOption>();
        public static int SelectedBot = -1;      // whose recipe list the panel edits (-1 = shared list)
    }

    /// <summary>Top-down kitchen map: click counters to mark them, pick what to stock, choose toppings. F1 opens/closes.</summary>
    public class ChefBotMapUi : MonoBehaviour
    {
        Vector2 panelScroll;
        string searchText = "";
        bool wasOpen;
        bool cursorWasVisible; CursorLockMode lockWas;
        GUIStyle small, bold, tipStyle, btn, title, field, left;
        int tab;

        static Texture2D Tex => Texture2D.whiteTexture;

        void Fill(Rect r, Color c) { var old = GUI.color; GUI.color = c; GUI.DrawTexture(r, Tex); GUI.color = old; }
        void Frame(Rect r, Color c, float t)
        {
            Fill(new Rect(r.x, r.y, r.width, t), c); Fill(new Rect(r.x, r.yMax - t, r.width, t), c);
            Fill(new Rect(r.x, r.y, t, r.height), c); Fill(new Rect(r.xMax - t, r.y, t, r.height), c);
        }

        void Update()
        {
            if (MapData.Open)
            {
                if (!wasOpen) { cursorWasVisible = Cursor.visible; lockWas = Cursor.lockState; }
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
            }
            else if (wasOpen)
            {
                Cursor.visible = cursorWasVisible;
                Cursor.lockState = lockWas;
            }
            wasOpen = MapData.Open;
        }

        static Color KindColour(string kind)
        {
            switch (kind)
            {
                case "counter": return new Color(.70f, .58f, .45f);
                case "source": return new Color(.78f, .68f, .47f);
                case "station": return new Color(.72f, .43f, .35f);
                case "table": return new Color(.58f, .64f, .52f);
                case "bin": return new Color(.53f, .49f, .42f);
                default: return Color.gray;
            }
        }

        readonly TrainingOverlay trainingOverlay = new TrainingOverlay();

        void OnGUI()
        {
            var sys = ChefBotSystem.Instance;
            if (sys == null) return;
            if (!MapData.Open) { sys.DrawTraining(trainingOverlay); return; }
            if (small == null)
            {
                small = new GUIStyle(GUI.skin.label) { fontSize = 11, alignment = TextAnchor.MiddleCenter, wordWrap = true, normal = { textColor = new Color(0.25f, 0.19f, 0.15f) } };
                bold = new GUIStyle(GUI.skin.label) { fontSize = 16, fontStyle = FontStyle.Bold, normal = { textColor = new Color(0.25f, 0.19f, 0.15f) } };
                tipStyle = new GUIStyle(GUI.skin.box) { fontSize = 12, alignment = TextAnchor.MiddleLeft, normal = { textColor = new Color(0.25f, 0.19f, 0.15f) } };
                btn = new GUIStyle(GUI.skin.label) { fontSize = 14, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(0.25f, 0.19f, 0.15f) }, hover = { textColor = Color.black }, active = { textColor = Color.black } };
                left = new GUIStyle(bold) { fontSize = 15, alignment = TextAnchor.MiddleLeft };
                title = new GUIStyle(bold) { fontSize = 24 };
                field = new GUIStyle(GUI.skin.textField) { fontSize = 15, normal = { textColor = new Color(.25f, .19f, .15f), background = Texture2D.whiteTexture }, focused = { textColor = new Color(.25f, .19f, .15f), background = Texture2D.whiteTexture } };
                tipStyle.normal.background = Texture2D.whiteTexture;
            }

            foreach (var style in new[] { small, bold, tipStyle, btn, title, field, left }) style.font = UiLanguage.Font ?? GUI.skin.label.font;
            var win = new Rect(Screen.width * 0.04f, Screen.height * 0.06f, Screen.width * 0.92f, Screen.height * 0.88f);
            Fill(win, new Color(1f, .973f, .914f));
            MenuArt.Hat(new Rect(win.x + 20, win.y + 13, 40, 40));
            title.fontSize = win.width < 850 ? 17 : 24;
            GUI.Label(new Rect(win.x + 70, win.y + 12, Mathf.Max(110, win.width - 580), 42), "parzisfriend", title);
            if (ActionButton(new Rect(win.xMax - 275, win.y + 15, 150, 38), sys.Enabled ? UiText.T("Durdur  F8") : UiText.T("Başlat  F8"), sys.Enabled ? new Color(.72f,.255f,.184f) : new Color(.216f,.396f,.31f))) sys.UiToggleEnabled();
            if (Button(new Rect(win.xMax - 115, win.y + 15, 95, 38), UiText.T("Kapat  F1"))) MapData.Open = false;
            if (Button(new Rect(win.xMax - 490, win.y + 15, 205, 38), UiLanguage.Name)) { UiLanguage.Next(); sys.UiSearch(searchText); }
            float panelWidth = Mathf.Clamp(win.width * .31f, 350f, 485f);
            var panel = new Rect(win.xMax - panelWidth - 18, win.y + 70, panelWidth, win.height - 84);
            var mapR = new Rect(win.x + 18, win.y + 70, win.width - panelWidth - 54, win.height - 115);
            DrawMap(sys, mapR);
            DrawPanel(sys, panel);

            float lx = win.x + 12, ly = win.yMax - 32;
            var legends = new[] { ("counter", UiText.T("Tezgâh")), ("source", UiText.T("Malzeme")), ("station", UiText.T("İstasyon")), ("table", UiText.T("Masa")), ("bin", UiText.T("Çöp")) };
            float step = (mapR.width - 12) / 7f;
            foreach (var kv in legends)
            {
                Fill(new Rect(lx, ly + 5, 10, 10), KindColour(kv.Item1));
                GUI.Label(new Rect(lx + 12, ly, step - 12, 22), kv.Item2, small); lx += step;
            }
            Frame(new Rect(lx, ly + 5, 10, 10), new Color(.38f, .51f, .35f), 2);
            GUI.Label(new Rect(lx + 12, ly, step - 12, 22), UiText.T("Çıkış"), small); lx += step;
            Frame(new Rect(lx, ly + 5, 10, 10), new Color(.66f, .37f, .25f), 2);
            GUI.Label(new Rect(lx + 12, ly, step - 12, 22), UiText.T("Depo"), small);
        }

        void DrawMap(ChefBotSystem sys, Rect mapR)
        {
            Fill(mapR, new Color(0.88f, 0.86f, 0.79f));
            var all = new List<Vector2Int>(MapData.Floor);
            all.AddRange(MapData.Cells.Select(c => c.C));
            if (all.Count == 0) { GUI.Label(mapR, UiText.T("Mutfak henüz yüklenmedi."), small); return; }
            int minX = all.Min(c => c.x), maxX = all.Max(c => c.x), minZ = all.Min(c => c.y), maxZ = all.Max(c => c.y);
            int w = maxX - minX + 1, h = maxZ - minZ + 1;
            float cs = Mathf.Min(56f, Mathf.Min(mapR.width / w, mapR.height / h));
            float ox = mapR.x + (mapR.width - cs * w) / 2f, oy = mapR.y + (mapR.height - cs * h) / 2f;

            Rect CellRect(Vector2Int c) => new Rect(ox + (c.x - minX) * cs, oy + (maxZ - c.y) * cs, cs - 1, cs - 1);

            foreach (var c in MapData.Floor) Fill(CellRect(c), (c.x + c.y) % 2 == 0 ? new Color(.94f, .90f, .82f) : new Color(.89f, .84f, .74f));

            var cfg = sys.Cfg;
            var outputs = new Dictionary<Vector2Int, string>();
            foreach (var kv in cfg.Outputs) foreach (var c in kv.Value) outputs[c] = kv.Key;

            Vector2 mp = Event.current.mousePosition;
            string tip = null;
            foreach (var cell in MapData.Cells)
            {
                var r = CellRect(cell.C);
                MenuArt.Tile(r, cell, KindColour(cell.Kind));
                if (outputs.TryGetValue(cell.C, out string outFor))
                {
                    Frame(r, new Color(.38f, .51f, .35f), 3);

                }
                else if (cfg.Stash.Contains(cell.C)) Frame(r, new Color(0.66f, 0.37f, 0.25f), 3);
                if (!string.IsNullOrEmpty(cell.Held)) Fill(new Rect(r.xMax - 9, r.y + 1, 8, 8), new Color(1f, 1f, 1f, 0.9f));
                if (r.Contains(mp))
                {
                    tip = UiLanguage.Item(cell.Name) + (cell.Kind == "counter" ? "  (" + UiText.T("İşaretle") + ")" : "") + (string.IsNullOrEmpty(cell.Held) ? "" : "\n" + UiText.T("Üzerinde: ") + DisplayItem(cell.Held))
                          + (outputs.TryGetValue(cell.C, out string o2) ? "\n" + UiText.T("Çıkış") + ": " + (o2 == "*" ? UiText.T("Tüm ürünler") : DisplayItem(o2)) : cfg.Stash.Contains(cell.C) ? "\n" + UiText.T("Depo") : "");
                }
            }

            foreach (var bm in MapData.Bots)
            {
                var br = CellRect(new Vector2Int(Mathf.RoundToInt(bm.Key.x), Mathf.RoundToInt(bm.Key.z)));
                MenuArt.Person(br, bm.Value);
            }
            foreach (var hp in MapData.Humans)
            {
                var hr = CellRect(new Vector2Int(Mathf.RoundToInt(hp.x), Mathf.RoundToInt(hp.z)));
                MenuArt.Person(hr, null);
            }

            // clicks
            var e = Event.current;
            if (e.type == EventType.MouseDown && mapR.Contains(e.mousePosition))
            {
                foreach (var cell in MapData.Cells)
                    if (CellRect(cell.C).Contains(e.mousePosition))
                    {
                        if (cell.Kind == "counter") sys.UiClickCell(cell.C, e.button == 0);
                        e.Use();
                        break;
                    }
            }

            if (tip != null)
            {
                var size = tipStyle.CalcSize(new GUIContent(tip));
                var tr = new Rect(Mathf.Clamp(mp.x + 14, mapR.x, Mathf.Max(mapR.x, mapR.xMax - size.x - 12)), Mathf.Clamp(mp.y + 14, mapR.y, Mathf.Max(mapR.y, mapR.yMax - size.y - 6)), Mathf.Min(size.x + 12, mapR.width), size.y + 6);
                GUI.Box(tr, tip, tipStyle);
            }
        }

        static string DisplayItem(string value)
        {
            if (string.IsNullOrEmpty(value)) return value;
            const string sideMissing = "  (side dish - needs more in the kitchen)";
            const string side = "  (side dish)";
            if (value.EndsWith(sideMissing)) return DisplayItem(value.Substring(0, value.Length - sideMissing.Length)) + " (" + UiText.T("Side dish") + ": " + UiText.T("Kitchen needs more equipment") + ")";
            if (value.EndsWith(side)) return DisplayItem(value.Substring(0, value.Length - side.Length)) + " (" + UiText.T("Side dish") + ")";
            string name = value.Trim().Replace("  +  ", " + ");
            if (name == "Tacos On Tray") return UiText.T("Sade taco");
            if (name == "Tacos On Tray + Cheese - Grated" || name == "Tacos On Tray +Cheese - Grated") return UiText.T("Peynirli taco");
            if (name == "Cheese - Grated") return UiText.T("Rendelenmiş peynir");
            if (name == "Taco Tray") return UiText.T("Taco tepsisi");
            return string.Join(" + ", value.Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries).Select(x => UiLanguage.Item(x.Trim())));
        }
        internal static string BotName(BotAgent ag)
        {
            if (ag.GivenName != "") return ag.GivenName;
            return (ag.Role == BotRole.Cook ? UiText.T("Aşçı") : ag.Role == BotRole.Server ? UiText.T("Servis") : ag.Role == BotRole.Dishwasher ? (ag.Spec.CleanFloorsOnly ? UiText.T("Temizlik") : UiText.T("Bulaşık")) : UiText.T("Tümü")) + " " + (ag.Index + 1);
        }

        bool ActionButton(Rect r, string text, Color color)
        {
            MenuArt.Pill(r, color, 5);
            var oldColor = btn.normal.textColor; var oldFont = btn.fontStyle;
            btn.normal.textColor = Color.white; btn.fontStyle = FontStyle.Bold;
            bool clicked = GUI.Button(r, text, btn);
            btn.normal.textColor = oldColor; btn.fontStyle = oldFont;
            return clicked;
        }
        bool Button(Rect r, string text, bool selected = false)
        {
            if (text.Length > 1 && btn.CalcSize(new GUIContent(text)).x > r.width - 12) { while (text.Length > 1 && btn.CalcSize(new GUIContent(text + "…")).x > r.width - 12) text = text.Substring(0, text.Length - 1); text += "…"; }
            if (selected) return ActionButton(r, text, new Color(.216f,.396f,.31f));
            MenuArt.Pill(r, r.Contains(Event.current.mousePosition) ? new Color(.87f,.84f,.76f) : new Color(.94f,.91f,.84f), 5);
            return GUI.Button(r, text, btn);
        }
        internal static string StatusText(string status)
        {
            if (string.IsNullOrEmpty(status)) return UiText.T("Hazır");
            string s = status.ToLowerInvariant();
            if (s == "yerleri temizliyor") return UiText.T("Cleaning floor");
            if (s == "returning tray") return UiText.T("Returning tray");
            if (s.Contains("returning dirty plate")) return UiText.T("Returning dirty plate");
            if (s.Contains("taking order")) return UiText.T("Taking order");
            if (s.Contains("clearing tray")) return UiText.T("Clearing tray");
            if (s.Contains("combining taco trays")) return UiText.T("Combining taco trays");
            if (s.Contains("emptying the bin")) return UiText.T("Emptying the bin");
            if (s.Contains("joining")) return UiText.T("Joining");
            if (s.Contains("ready for the day")) return UiText.T("Hazır");
            if (s.Contains("blocked by traffic")) return UiText.T("Blocked by traffic");
            if (s.Contains("picking up the sharp knife")) return UiText.T("Picking up knife");
            if (s.StartsWith("config reloaded")) return UiText.T("Config reloaded");
            if (s == "all counter marks cleared") return UiText.T("All counter marks cleared");
            if (s.StartsWith("added ")) return UiText.T("Added");
            if (s.StartsWith("stand next to")) return UiText.T("Face a counter");
            if (s.StartsWith("that is not a plain")) return UiText.T("Not a plain counter");
            if (s.StartsWith("cannot get rid of")) return UiText.T("Cannot put item down");
            if (s.StartsWith("the restaurant holds")) return UiText.T("Player limit reached");
            if (s.StartsWith("marking counters for: ")) return UiText.T("Ürün seçimi") + ": " + (status.Substring("Marking counters for: ".Length) == "any product" ? UiText.T("Tüm ürünler") : UiLanguage.Item(status.Substring("Marking counters for: ".Length)));
            if (s.StartsWith("unmarked ") || s.EndsWith(": unmarked")) return UiText.T("Unmarked");
            if (s.StartsWith("marked ") || s.StartsWith("counter ")) return UiText.T("Marked");
            if (s.Contains("place(s) with dirty plates are out of reach")) return status.Split(' ')[0] + " · " + UiText.T("Dirty plates out of reach");
            if (s.Contains("waiting for floor mess")) return UiText.T("Temizlik bekliyor");
            if (s.Contains("cleaned the floor")) return UiText.T("Zemin temizlendi");
            if (s.Contains("putting down held item")) return UiText.T("Eşyayı bırakıyor");
            if (s.Contains("putting down equipment")) return UiText.T("Ekipmanı bırakıyor");
            if (s.Contains("waiting for dirty")) return UiText.T("Bulaşık bekliyor");
            if (s.Contains("waiting for order")) return UiText.T("Sipariş bekliyor");
            if (s.Contains("making")) return s.Contains("taco") ? (s.Contains("cheese") ? UiText.T("Peynirli taco hazırlıyor") : UiText.T("Sade taco hazırlıyor")) : UiText.T("Yemek hazırlıyor");
            if (s.Contains("stopped")) return UiText.T("Durduruldu");
            if (s.Contains("idle")) return UiText.T("Stok hazır");
            if (s.Contains("wash")) return UiText.T("Bulaşık yıkıyor");
            if (s.StartsWith("serving ")) return UiText.T("Servis yapıyor");
            if (s.Contains("free counter") || s.Contains("counters for") || s.Contains("no free counter")) return UiText.T("Tezgâh boşalmalı");
            if (s.Contains("plain taco reserve")) return UiText.T("Yedek taco hazırlıyor");
            if (s.Contains("waiting")) return UiText.T("Bekliyor");
            return status;
        }

        void DrawPanel(ChefBotSystem sys, Rect panel)
        {
            float x = panel.x, w = panel.width, y = panel.y;
            x += 18; w -= 36;
            string[] tabs = { UiText.T("Ekip"), UiText.T("Tarifler"), UiText.T("Tezgâhlar") };
            for (int i = 0; i < tabs.Length; i++) if (Button(new Rect(x + i * w / 3, y, w / 3 - 3, 30), tabs[i], tab == i)) { tab = i; panelScroll = Vector2.zero; }
            y += 46;
            float contentHeight = tab == 0 ? 272 + sys.Agents.Count * 130 + sys.Agents.Count(ag => ag.Role == BotRole.Dishwasher) * 30 : tab == 1 ? 152 + sys.Agents.Count * 30 + sys.EditList.Count * 32 + (sys.EditList.Count == 0 ? 32 : 0) + (MapData.SelectedEntry >= 0 && MapData.SelectedEntry < sys.EditList.Count ? MapData.ToppingChoices.Count * 30 : 0) + MapData.AddCandidates.Count * 30 + MapData.SearchResults.Count * 30 : 160 + MapData.Products.Count * 30;
            Rect viewport = new Rect(x, y, w, panel.yMax - y);
            panelScroll = GUI.BeginScrollView(viewport, panelScroll, new Rect(0, 0, w - 18, contentHeight));
            float a = 0, cw = w - 22;
            if (tab == 0)
            {
                GUI.Label(new Rect(0, a, cw, 24), UiText.T("Eğitim paneli") + "  F10", left);
                a += 27;
                float half = cw / 2f;
                var mode = sys.CurrentTrainingView;
                if (Button(new Rect(0, a, half - 3, 28), UiText.T("Görünür"), mode == ChefBotSystem.TrainingView.Visible))
                    sys.SetTrainingView(ChefBotSystem.TrainingView.Visible);
                if (Button(new Rect(half, a, half - 3, 28), UiText.T("Gizli"), mode == ChefBotSystem.TrainingView.Hidden))
                    sys.SetTrainingView(ChefBotSystem.TrainingView.Hidden);
                a += 44;
                GUI.Label(new Rect(0, a, cw, 24), UiText.T("Öğrenme"), left);
                a += 27;
                if (Button(new Rect(0, a, half - 3, 28), UiText.T("Açık"), sys.Cfg.Learning)) sys.UiSetLearning(true);
                if (Button(new Rect(half, a, half - 3, 28), UiText.T("Kapalı"), !sys.Cfg.Learning)) sys.UiSetLearning(false);
                a += 44;
                for (int i = 0; i < sys.Agents.Count; i++)
                {
                    var ag = sys.Agents[i];
                    string name = GUI.TextField(new Rect(0, a, cw - 115, 28), ag.Spec.Name ?? "", 18, field);
                    if (name != (ag.Spec.Name ?? "")) sys.UiRename(i, name);
                    if (string.IsNullOrEmpty(name)) GUI.Label(new Rect(8, a, cw - 125, 28), BotName(ag), left);
                    if (Button(new Rect(cw - 110, a, 60, 28), UiText.T("Tarif"), MapData.SelectedBot == i)) { sys.UiSelectList(i); tab = 1; panelScroll = Vector2.zero; }
                    if (ActionButton(new Rect(cw - 46, a, 46, 28), UiText.T("Sil"), new Color(.72f,.255f,.184f))) { sys.UiSelectList(-1); sys.UiRemoveBot(i); break; }
                    a += 32;
                    var roles = new[] { BotRole.Cook, BotRole.Server, BotRole.Dishwasher, BotRole.All };
                    var labels = new[] { UiText.T("Aşçı"), UiText.T("Servis"), UiText.T("Bulaşık"), UiText.T("Tümü") };
                    for (int j = 0; j < roles.Length; j++) if (Button(new Rect(j * cw / 4, a, cw / 4 - 3, 27), labels[j], ag.Role == roles[j])) sys.UiSetRole(i, roles[j]);
                    a += 30;
                    if (ag.Role == BotRole.Dishwasher)
                    {
                        if (Button(new Rect(0, a, cw / 2 - 3, 27), UiText.T("Bulaşık"), !ag.Spec.CleanFloorsOnly)) sys.UiSetCleanFloorsOnly(i, false);
                        if (Button(new Rect(cw / 2, a, cw / 2 - 3, 27), UiText.T("Temizlik"), ag.Spec.CleanFloorsOnly)) sys.UiSetCleanFloorsOnly(i, true);
                        a += 30;
                    }
                    if (Button(new Rect(0, a, 120, 26), ag.Spec.Knife == 2 ? UiText.T("Bıçak: yüksek") : ag.Spec.Knife == 0 ? UiText.T("Bıçak: kapalı") : UiText.T("Bıçak: normal"))) sys.UiCycleKnife(i);
                    GUI.Label(new Rect(130, a, cw - 130, 26), StatusText(ag.Status), small); a += 40;
                    Fill(new Rect(0, a, cw, 1), new Color(.85f,.81f,.74f)); a += 20;
                }
                GUI.Label(new Rect(0, a, cw, 26), UiText.T("Ekip üyesi ekle"), left); a += 32;
                if (Button(new Rect(0, a, cw / 3 - 3, 30), "+ " + UiText.T("Aşçı"))) sys.UiAddBot(BotRole.Cook);
                if (Button(new Rect(cw / 3, a, cw / 3 - 3, 30), "+ " + UiText.T("Servis"))) sys.UiAddBot(BotRole.Server);
                if (Button(new Rect(2 * cw / 3, a, cw / 3 - 3, 30), "+ " + UiText.T("Bulaşık"))) sys.UiAddBot(BotRole.Dishwasher);
            }
            else if (tab == 2)
            {
                GUI.Label(new Rect(0, a, cw, 25), "F2 ↻   ·   F3 " + UiText.T("Ürün seçimi") + "   ·   F4 ×", small); a += 25;
                GUI.Label(new Rect(0, a, cw, 25), "F5 " + UiText.T("Çıkış") + "   ·   F6 " + UiText.T("Depo"), small); a += 28;
                GUI.Label(new Rect(0, a, cw, 28), UiText.T("Ürün seçimi"), bold); a += 30;
                for (int i = 0; i < MapData.Products.Count; i++) { if (Button(new Rect(0, a, cw, 27), MapData.Products[i] == "*" ? UiText.T("Tüm ürünler") : DisplayItem(MapData.Products[i]), sys.MarkIndex == i)) sys.UiSetProduct(i); a += 30; }
                if (Button(new Rect(0, a, cw, 30), UiText.T("İşaretleri temizle"))) sys.UiClearMarks();
            }
            else
            {
                if (Button(new Rect(0, a, cw, 28), UiText.T("Herkes"), MapData.SelectedBot == -1)) sys.UiSelectList(-1); a += 32;
                for (int i = 0; i < sys.Agents.Count; i++) { if (Button(new Rect(0, a, cw, 28), BotName(sys.Agents[i]), MapData.SelectedBot == i)) sys.UiSelectList(i); a += 30; }
                GUI.Label(new Rect(0, a, cw, 26), UiText.T("Tarif listesi"), bold); a += 28;
                if (sys.EditList.Count == 0) { GUI.Label(new Rect(0, a, cw, 28), MapData.SelectedBot < 0 ? UiText.T("Otomatik stok") : UiText.T("Ortak liste kullanılıyor"), left); a += 32; }
                for (int i = 0; i < sys.EditList.Count; i++)
                {
                    var m = sys.EditList[i];
                    if (Button(new Rect(0, a, cw - 146, 28), DisplayItem(m.ItemName + (m.ExtraNames.Count > 0 ? " +" + string.Join("+", m.ExtraNames) : "")), MapData.SelectedEntry == i)) sys.UiSelectEntry(i);
                    if (Button(new Rect(cw - 143, a, 25, 28), "−")) sys.UiCount(i, -1);
                    GUI.Label(new Rect(cw - 118, a, 26, 28), "" + m.Count, small);
                    if (Button(new Rect(cw - 92, a, 25, 28), "+")) sys.UiCount(i, 1);
                    if (Button(new Rect(cw - 66, a, 22, 28), "↑")) sys.UiMove(i, -1);
                    if (Button(new Rect(cw - 44, a, 22, 28), "↓")) sys.UiMove(i, 1);
                    if (Button(new Rect(cw - 22, a, 22, 28), "×")) { sys.UiRemove(i); break; }
                    a += 32;
                }
                if (MapData.SelectedEntry >= 0 && MapData.SelectedEntry < sys.EditList.Count)
                    foreach (var t in MapData.ToppingChoices) { bool on = sys.EditList[MapData.SelectedEntry].Extras.Contains(t.Key); if (Button(new Rect(0, a, cw, 27), DisplayItem(t.Value), on)) sys.UiToggleTopping(MapData.SelectedEntry, t.Key); a += 30; }
                GUI.Label(new Rect(0, a, cw, 26), UiText.T("Tarif ekle"), bold); a += 28;
                string search = GUI.TextField(new Rect(0, a, cw, 28), searchText, 24, field); if (search != searchText) { searchText = search; sys.UiSearch(search); } if (string.IsNullOrEmpty(search)) GUI.Label(new Rect(8, a, cw - 16, 28), UiText.T("Ürün ara"), left); a += 32;
                foreach (var c in MapData.AddCandidates) { if (Button(new Rect(0, a, cw, 27), DisplayItem(c.Label))) sys.UiAdd(c.Item, c.Extras); a += 30; }
                foreach (var m in MapData.SearchResults) { if (Button(new Rect(0, a, cw, 27), DisplayItem(m.Name) + (m.Feasible ? "" : " (" + (m.Note.StartsWith("needs a ") ? UiText.T("Gerekli: ") + UiLanguage.Item(m.Note.Substring(8)) : UiText.T("Bu mutfakta yapılamaz")) + ")"))) sys.UiAdd(m.Item, null); a += 30; }
            }
            GUI.EndScrollView();
        }
    }
}
