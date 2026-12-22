using UnityEngine;

namespace ChefBot
{
    internal sealed class TrainingOverlay
    {
        static readonly Color Ink = new Color(.205f, .148f, .13f);
        static readonly Color Paper = new Color(1f, .961f, .844f);
        static readonly Color Jade = new Color(.072f, .43f, .332f);
        static readonly Color Rust = new Color(.78f, .27f, .16f);
        static readonly Color Gold = new Color(1f, .708f, .146f);
        static readonly Color Rule = new Color(.83f, .76f, .63f);
        static readonly string[] TrIn = { "Sıra", "Sipariş", "Temiz", "Kirli", "Aciliyet" };
        static readonly string[] EnIn = { "Queue", "Orders", "Clean", "Dirty", "Urgency" };
        static readonly string[] TrOut = { "Sipariş al", "Servis et", "Topla", "Yıka" };
        static readonly string[] EnOut = { "Order", "Serve", "Clear", "Wash" };
        static readonly string[] TrChefIn = { "Sipariş", "Tezgâh", "Aşçı uz.", "Gar. uz.", "Masa uz." };
        static readonly string[] EnChefIn = { "Orders", "Pass", "Cook dist.", "Wait dist.", "Table dist." };
        static readonly string[] TrChefOut = { "Aşçı yanı", "Garson yanı", "Masa yanı", "Boş alan" };
        static readonly string[] EnChefOut = { "Near cook", "Near waiter", "Near table", "Open space" };
        static readonly string[] TrWaiterSignals = { "Kapı sırası", "Açık sipariş", "Temiz tabak", "Kirli tabak", "Aciliyet" };
        static readonly string[] EnWaiterSignals = { "Door queue", "Open orders", "Clean plates", "Dirty plates", "Urgency" };
        static readonly string[] TrCookSignals = { "Açık sipariş", "Boş tezgâh", "Şef mesafesi", "Garson mesafesi", "Masa mesafesi" };
        static readonly string[] EnCookSignals = { "Open orders", "Free counters", "Chef distance", "Waiter distance", "Table distance" };
        static readonly string[] TrProcessIn = { "Biftek", "Doğranmış et", "Ocak yakın", "Tezgâh yakın", "Boş tezgâh" };
        static readonly string[] EnProcessIn = { "Steak", "Chopped meat", "Hob nearby", "Counter nearby", "Free counters" };
        static readonly string[] TrProcessOut = { "Pişir", "Doğra" };
        static readonly string[] EnProcessOut = { "Cook", "Chop" };
        static readonly string[] TrWashIn = { "Kapı sırası", "Açık sipariş", "Temiz tabak", "Masa bulaşığı", "Mesafe" };
        static readonly string[] EnWashIn = { "Door queue", "Open orders", "Clean plates", "Table dishes", "Distance" };
        static readonly string[] TrWashOut = { "En yakın", "Az tabak" };
        static readonly string[] EnWashOut = { "Nearest", "Few dishes" };
        GUIStyle heading, label, compactLabel, miniLabel, miniRight, right, score, value;
        string points, updates, delta, caption;
        MealSignal currentSignal;
        GUIStyle exchange;
        int washerEvents = -1;
        float washerEventTime = -10f;

        static GUIStyle Style(int size, TextAnchor anchor)
        {
            return new GUIStyle(GUI.skin.label) { fontSize = size, alignment = anchor,
                fontStyle = FontStyle.Bold, wordWrap = false, padding = new RectOffset(0,0,0,0),
                normal = { textColor = Color.white } };
        }

        static void Fill(float x, float y, float w, float h, Color c)
        {
            GUI.color = c;
            GUI.DrawTexture(new Rect(x,y,w,h), Texture2D.whiteTexture);
        }

        static void Text(float x, float y, float w, float h, string text, GUIStyle style, Color color)
        {
            GUI.color = color;
            GUI.Label(new Rect(x,y,w,h), text, style);
        }

        // The same clipped corners are used for the paper and the pixel nodes.
        static void Pixel(float x, float y, float w, float h, float cut, Color c)
        {
            Fill(x + cut, y, w - 2 * cut, h, c);
            Fill(x, y + cut, cut, h - 2 * cut, c);
            Fill(x + w - cut, y + cut, cut, h - 2 * cut, c);
        }

        static void Bell()
        {
            Fill(27, 11, 6, 3, Ink); Fill(29, 14, 2, 4, Ink);
            Pixel(18, 17, 24, 12, 4, Ink); Pixel(20, 19, 20, 9, 3, Gold);
            Fill(24, 21, 4, 2, Paper); Fill(15, 28, 30, 3, Ink);
            Fill(17, 32, 26, 2, Rust);
        }

        static void Node(float x, float y, float strength, Color accent, bool selected)
        {
            if (selected) Pixel(x-10,y-10,20,20,5,Gold);
            Pixel(x-7,y-7,14,14,3,Ink);
            Pixel(x-5,y-5,10,10,2,selected ? accent : Color.Lerp(Paper, accent, strength));
        }

        // Direction follows the forward pass. Colour encodes sign, opacity
        // encodes magnitude of the actual weighted activation.
        static void Pulse(bool live, float age, out float input, out float output)
        {
            input = output = -1f;
            if (!live || age < 0 || age >= 2f) return;
            if (age >= 1.6f) input = output = 1.4f + (age - 1.6f) * 1.5f;
            else
            {
                input = Mathf.Min(age * 1.1f, 1.4f);
                output = Mathf.Min((age - 1f) * 2.2f, 1.4f);
            }
        }

        static void Edge(float x, float y, float endX, float endY, float signal, bool active, float phase)
        {
            float intensity = Mathf.Clamp01(Mathf.Abs(signal) * 7f);
            Color tint = signal >= 0 ? Jade : Rust;
            tint.a = .105f + intensity * .44f + (active ? .28f : 0);
            var saved = GUI.matrix;
            float dx = endX-x, dy = endY-y;
            GUI.matrix = saved * Matrix4x4.TRS(new Vector3(x,y,0), Quaternion.Euler(0,0,Mathf.Atan2(dy,dx)*Mathf.Rad2Deg), Vector3.one);
            Fill(0,0,Mathf.Sqrt(dx*dx + dy*dy),active ? 2f : 1f,tint);
            GUI.matrix = saved;
            if (phase < 0 || phase >= 2 || intensity < .015f) return;
            float progress = Mathf.Clamp01(phase);
            tint.a = .85f * (phase <= 1.45f ? 1f : Mathf.Clamp01((2f-phase)/.55f));
            saved = GUI.matrix;
            GUI.matrix = saved * Matrix4x4.TRS(new Vector3(x,y,0), Quaternion.Euler(0,0,Mathf.Atan2(dy,dx)*Mathf.Rad2Deg), Vector3.one);
            Fill(0,0,Mathf.Sqrt(dx*dx + dy*dy)*progress,2f,tint);
            GUI.matrix = saved;
            if (phase < 1f)
            {
                float size = active ? 5 : 3;
                Fill(x + dx*progress - size/2, y + dy*progress - size/2, size, size, tint);
            }
        }

        static string Describe(string kind, bool tr)
        {
            switch (kind)
            {
                case "process_recipe": return tr ? "Tarifi izliyor" : "Following recipe";
                case "process_choice": return tr ? "Ağ seçti" : "Model chose";
                case "process_ok": return tr ? "İşlem başarılı" : "Process succeeded";
                case "process_wrong": return tr ? "Yanlış doğradı" : "Chopped by mistake";
                case "process_binned": return tr ? "Eti çöpe attı" : "Discarded meat";
                case "made": return tr ? "Yemek yaptı" : "Made a meal";
                case "handed_off": return tr ? "Yemeği verdi" : "Handed off meal";
                case "cook_failed": return tr ? "Yemek yapamadı" : "Cooking failed";
                case "choice": return tr ? "Görev seçti" : "Chose a task";
                case "retry": return tr ? "Tekrar deneyecek" : "Will retry";
                case "washed": return tr ? "Tabağı yıkadı" : "Washed a plate";
                case "restocked": return tr ? "Tabağı rafa koydu" : "Restocked a plate";
                case "ordered": return tr ? "Sipariş aldı" : "Took an order";
                case "served": return tr ? "Servis yaptı" : "Served a meal";
                case "cleared": return tr ? "Tepsiyi topladı" : "Cleared a tray";
                case "service_wait": return tr ? "Servis bekledi" : "Service delayed";
                case "table_free": return tr ? "Masa boşaldı" : "Table cleared";
                case "collected": return tr ? "Tabağı aldı" : "Picked up a plate";
                case "unloaded": return tr ? "Tabağı bıraktı" : "Put the plate away";
                case "returned": return tr ? "Tepsiyi rafa koydu" : "Returned the tray";
                case "parked": return tr ? "Tepsiyi bıraktı" : "Put the tray down";
                case "merged": return tr ? "Tepsileri birleştirdi" : "Combined trays";
                default: return tr ? "Servis bekliyor" : "Waiting for service";
            }
        }

        internal void Draw(TrainingNet net, string kind, float eventTime, bool tr)
        {
            Draw(net, kind, eventTime, tr, null, null, 0);
        }

        internal void Draw(TrainingNet waiter, string waiterEvent, float waiterTime, bool tr,
            TrainingNet chef, string chefEvent, float chefTime, bool compact = false, MealSignal signal = default,
            TrainingNet processNet = null, string processEvent = null, float processTime = 0,
            RouteSignal waiterRoute = default, RouteSignal chefRoute = default, TrainingNet washer = null,
            int dishUpdates = 0, string dishAction = null, int floorUpdates = 0, string floorAction = null, float floorReward = 0)
        {
            int count = (waiter != null ? 1 : 0) + (chef != null ? 1 : 0);
            if (count == 0 && washer == null) return;
            currentSignal = count == 2 && signal.Live(Time.unscaledTime) ? signal : default;
            bool process = chef != null && processNet != null && !string.IsNullOrEmpty(processEvent)
                && Time.unscaledTime >= processTime && Time.unscaledTime - processTime < 3.5f
                && currentSignal.Step == MealSignal.Phase.None;
            if (process) { chef = processNet; chefEvent = processEvent; chefTime = processTime; }
            if (compact) { DrawCompact(waiter, waiterEvent, waiterTime, tr, chef, chefEvent, chefTime, process, waiterRoute, chefRoute, washer, dishUpdates, dishAction, floorUpdates, floorAction, floorReward); return; }
            float scale = Mathf.Min(Screen.width / 1420f, Screen.height / (count == 2 ? 700f : 800f));
            if (waiter != null) DrawRole(waiter, waiterEvent, waiterTime, tr, false, scale, 0, false, waiterRoute);
            if (chef != null) DrawRole(chef, chefEvent, chefTime, tr, true, scale, waiter != null ? 1 : 0, process, chefRoute);
            if (washer != null) DrawWasher(washer, tr, Screen.width - 280 * scale, scale, dishUpdates, dishAction, floorUpdates, floorAction, floorReward);
        }

        void DrawCompact(TrainingNet waiter, string waiterEvent, float waiterTime, bool tr,
            TrainingNet chef, string chefEvent, float chefTime, bool process, RouteSignal waiterRoute, RouteSignal chefRoute,
            TrainingNet washer, int dishUpdates, string dishAction, int floorUpdates, string floorAction, float floorReward)
        {
            float scale = Mathf.Min(Screen.width / 1160f, Screen.height / 660f);
            int count = (waiter != null ? 1 : 0) + (chef != null ? 1 : 0);
            if (washer != null) count++;
            float x = (Screen.width - count * 274f * scale) / 2f;
            if (waiter != null) { DrawCompactRole(waiter, waiterEvent, waiterTime, tr, false, x, scale, false, waiterRoute); x += 274f * scale; }
            if (chef != null) { DrawCompactRole(chef, chefEvent, chefTime, tr, true, x, scale, process, chefRoute); x += 274f * scale; }
            if (washer != null) DrawWasher(washer, tr, x, scale, dishUpdates, dishAction, floorUpdates, floorAction, floorReward);
        }

        static string DishChoice(string choice, bool tr)
        {
            if (string.IsNullOrEmpty(choice)) return tr ? "Bulaşık: bekliyor" : "Dish: waiting";
            int split = choice.IndexOf(": ", System.StringComparison.Ordinal);
            string phase = split < 0 ? "" : choice.Substring(0, split);
            string action = split < 0 ? choice : choice.Substring(split + 2);
            if (phase == "deposit")
            {
                if (action == "processor:-823922901") return tr ? "Makineye bırak" : "Load dishwasher";
                if (action == "processor:-266993023") return tr ? "Lavaboya bırak" : "Load sink";
                if (action.StartsWith("processor:", System.StringComparison.Ordinal)) return tr ? "Yıkayıcıya bırak" : "Load washer";
                if (action.StartsWith("buffer:", System.StringComparison.Ordinal)) return tr ? "Tezgâha bırak" : "Place on counter";
            }
            if (phase == "collect") return action == "table" ? (tr ? "Masadan topla" : "Collect from table") : (tr ? "Depodan topla" : "Collect from storage");
            if (phase == "finish") return action == "defer" ? (tr ? "Yıkamayı ertele" : "Defer washing") : (tr ? "Yıkamaya devam et" : "Continue washing");
            if (phase == "queue") return action == "work" ? (tr ? "Yıkamaya öncelik ver" : "Prioritize washing") : (tr ? "Masaya öncelik ver" : "Prioritize table");
            return tr ? "Bulaşık: bekliyor" : "Dish: waiting";
        }

        void DrawWasher(TrainingNet net, bool tr, float x, float scale, int updates, string action, int floorUpdates, string floorAction, float reward)
        {
            if (miniLabel == null) { miniLabel = Style(10, TextAnchor.MiddleLeft); miniRight = Style(10, TextAnchor.MiddleRight); }
            var color = GUI.color; var matrix = GUI.matrix; int depth = GUI.depth;
            try
            {
                GUI.depth = -10;
                GUI.matrix = Matrix4x4.TRS(new Vector3(x, Screen.height - 92 * scale, 0), Quaternion.identity, new Vector3(scale, scale, 1));
                Pixel(0,0,265,86,5,Ink); Pixel(2,2,261,82,4,Paper);
                Pixel(0,-18,265,17,3,Ink); Pixel(2,-16,261,13,2,Paper);
                Text(7,-16,125,13,(tr ? "Bulaşık: " : "Dish: ") + updates + (tr ? " günc." : " upd."),miniLabel,Ink);
                Text(134,-16,124,13,(tr ? "Zemin: " : "Floor: ") + floorUpdates + (tr ? " gözlem" : " obs."),miniRight,Ink);
                Text(8,3,72,13,tr ? "Bulaşıkçı" : "Dishwasher",miniLabel,Ink);
                Text(82,3,107,13,net.Updates + (tr ? " güncelleme" : " updates"),miniLabel,Jade);
                Text(191,3,65,13,net.Points + (tr ? " puan" : " pts"),miniRight,Ink);
                if (washerEvents != net.Events)
                {
                    if (net.Events > 0 && washerEvents >= 0 && net.Events > washerEvents) washerEventTime = Time.unscaledTime;
                    washerEvents = net.Events;
                }
                bool observed = net.Events > 0;
                bool live = observed && Time.unscaledTime - washerEventTime < 2f;
                Pulse(live, Time.unscaledTime - washerEventTime, out float p1, out float p2);
                var inputs = tr ? TrWashIn : EnWashIn;
                var outputs = tr ? TrWashOut : EnWashOut;
                const float inputX = 97, hiddenX = 142, outputX = 186;
                for (int i=0;i<5;i++) for (int j=0;j<6;j++)
                    Edge(inputX,22+i*11,hiddenX,21+j*9,observed ? net.Weight(true,i,j)*net.Inputs[i] : 0,false,p1-i*.025f);
                for (int j=0;j<6;j++) for (int k=0;k<2;k++)
                {
                    bool chosen = live && k == net.Action;
                    Edge(hiddenX,21+j*9,outputX,32+k*23,observed ? net.Weight(false,j,k)*net.Hidden[j] : 0,chosen,chosen ? p2-j*.035f : -1);
                }
                for (int i=0;i<5;i++)
                {
                    Text(6,16+i*11,83,12,inputs[i],miniRight,Ink);
                    CompactNode(inputX,22+i*11,observed ? net.Inputs[i] : 0,Jade,false);
                }
                for (int j=0;j<6;j++) CompactNode(hiddenX,21+j*9,observed ? Mathf.Clamp01(Mathf.Abs(net.Hidden[j])*3) : 0,observed && net.Hidden[j]<0 ? Rust : Jade,false);
                for (int k=0;k<2;k++)
                {
                    bool chosen = live && k == net.Action;
                    CompactNode(outputX,32+k*23,observed ? Mathf.Clamp01(Mathf.Abs(net.Outputs[k])) : 0,observed && net.Outputs[k]<0 ? Rust : Jade,chosen);
                    Text(194,26+k*23,67,12,outputs[k],miniLabel,chosen ? Jade : Ink);
                }
                Text(8,71,122,12,DishChoice(action,tr),miniLabel,Ink);
                string floor = floorUpdates == 0 ? (tr ? "Zemin: bekliyor" : "Floor: waiting") :
                    (tr ? "Zemin: " : "Floor: ") + (floorAction == "floor" ? (tr ? "temizle " : "clean ") : (tr ? "bekle " : "wait ")) + reward.ToString("+0.0;-0.0;0.0");
                Text(130,71,126,12,floor,miniRight,Ink);
            }
            finally { GUI.depth = depth; GUI.matrix = matrix; GUI.color = color; }
        }

        void DrawCompactRole(TrainingNet net, string kind, float eventTime, bool tr, bool chef, float x, float scale, bool process, RouteSignal route)
        {
            if (miniLabel == null)
            {
                miniLabel = Style(10, TextAnchor.MiddleLeft);
                miniRight = Style(10, TextAnchor.MiddleRight);
            }
            var inputs = process ? (tr ? TrProcessIn : EnProcessIn) : chef ? (tr ? TrCookSignals : EnCookSignals) : (tr ? TrWaiterSignals : EnWaiterSignals);
            var outputs = process ? (tr ? TrProcessOut : EnProcessOut) : chef ? (tr ? TrChefOut : EnChefOut) : (tr ? TrOut : EnOut);
            var oldColor = GUI.color; var oldMatrix = GUI.matrix; int oldDepth = GUI.depth;
            try
            {
                GUI.depth = -10;
                GUI.matrix = Matrix4x4.TRS(new Vector3(x, Screen.height - 92*scale, 0), Quaternion.identity, new Vector3(scale,scale,1));
                DrawRoute(route, tr, 265, miniLabel);
                Pixel(0,0,265,86,5,Ink); Pixel(2,2,261,82,4,Paper);
                Text(8,3,55,13,process ? (tr ? "Şef · Et" : "Chef · Meat") : chef ? (tr ? "Şef" : "Chef") : (tr ? "Garson" : "Waiter"), miniLabel,Ink);
                Text(65,3,111,13,net.Updates + (tr ? " güncelleme" : " updates"),miniLabel,Jade);
                Text(179,3,77,13,net.Points + (tr ? " puan" : " pts"),miniRight,Ink);
                float age = Time.unscaledTime-eventTime;
                bool live = !string.IsNullOrEmpty(kind);
                Pulse(live, age, out float p1, out float p2);
                const float inputX = 97, hiddenX = 142, outputX = 186;
                for (int i=0;i<5;i++) for (int j=0;j<6;j++)
                    Edge(inputX,22+i*11,hiddenX,21+j*9,net.Weight(true,i,j)*net.Inputs[i],false,p1-i*.025f);
                for (int j=0;j<6;j++) for (int k=0;k<(process ? 2 : 4);k++)
                {
                    bool chosen = live && k == net.Action;
                    Edge(hiddenX,21+j*9,outputX,process ? 32+k*23 : 23+k*14,net.Weight(false,j,k)*net.Hidden[j],chosen,chosen ? p2-j*.035f : -1);
                }
                for (int i=0;i<5;i++)
                {
                    Text(6,16+i*11,83,12,inputs[i],miniRight,Ink);
                    CompactNode(inputX,22+i*11,net.Inputs[i],Jade,false);
                }
                for (int j=0;j<6;j++) CompactNode(hiddenX,21+j*9,Mathf.Clamp01(Mathf.Abs(net.Hidden[j])*3),net.Hidden[j]>=0 ? Jade : Rust,false);
                for (int k=0;k<(process ? 2 : 4);k++)
                {
                    bool chosen = live && k == net.Action;
                    CompactNode(outputX,process ? 32+k*23 : 23+k*14,Mathf.Clamp01(Mathf.Abs(net.Outputs[k])),net.Outputs[k]>=0 ? Jade : Rust,chosen);
                    Text(194,process ? 26+k*23 : 17+k*14,67,12,outputs[k],miniLabel,chosen ? Jade : Ink);
                }
                if (currentSignal.Step != MealSignal.Phase.None)
                {
                    if (exchange == null) exchange = Style(12, TextAnchor.MiddleCenter);
                    Text(9,69,247,16,chef ? currentSignal.Kitchen(tr) : currentSignal.Waiter(tr),
                        exchange, chef ? Jade : Ink);
                    // The direction runs from the kitchen on the right to the waiter.
                    if (chef)
                    {
                        Fill(-15,76,22,3,Jade);
                        for (int i=0;i<4;i++) Fill(-16+2*i,76-i,2,3+2*i,Jade);
                    }
                    return;
                }
                Text(8,71,126,12,chef && !live ? (tr ? "Şef bekliyor" : "Chef waiting") : Describe(kind,tr),miniLabel,Ink);
                Text(138,71,58,12,tr ? "+ Pozitif" : "+ Positive",miniRight,Jade);
                Text(199,71,57,12,tr ? "− Negatif" : "− Negative",miniRight,Rust);
            }
            finally { GUI.depth=oldDepth; GUI.matrix=oldMatrix; GUI.color=oldColor; }
        }

        void DrawRoute(RouteSignal route, bool tr, float width, GUIStyle style)
        {
            if (!route.Active || Time.unscaledTime < route.Time || Time.unscaledTime - route.Time > 30f) return;
            string duration = route.ExpectedSeconds > 0 ? route.ExpectedSeconds.ToString("0.0") : "–";
            if (route.Completed) duration += " → " + route.Seconds.ToString("0.0");
            string text = (tr ? "Rota · " : "Route · ") + route.Steps + (tr ? " adım · " : " steps · ")
                + duration + (tr ? " sn · " : " s · ") + route.Updates + (tr ? " örnek" : " samples")
                + (route.Completed && !route.Reached ? (tr ? " · Başarısız" : " · Failed") : "");
            if (route.HasAlternative && route.Completed && route.Reached)
            {
                // A subsequent delivery leg is still a prediction at pickup.
                string unit = tr ? " sn" : " s";
                text = route.Steps + (tr ? " adım · " : " steps · ")
                    + (route.NextSteps > 0 ? (tr ? "Toplam ≈ " : "Total ≈ ") : "")
                    + route.ComparisonSeconds.ToString("0.0") + unit
                    + (tr ? " · Alternatif ≈ " : " · Other ≈ ") + route.AlternativeSeconds.ToString("0.0") + unit;
            }
            Pixel(0,-18,width,17,3,Ink);
            Pixel(2,-16,width-4,13,2,Paper);
            Text(7,-16,width-14,13,text,style,Ink);
        }

        static void CompactNode(float x, float y, float strength, Color accent, bool selected)
        {
            if (selected) Pixel(x-4,y-4,8,8,2,Gold);
            Pixel(x-3,y-3,6,6,1,Ink);
            Pixel(x-2,y-2,4,4,1,selected ? accent : Color.Lerp(Paper,accent,strength));
        }

        void DrawRole(TrainingNet net, string kind, float eventTime, bool tr, bool chef, float scale, int row, bool process, RouteSignal route)
        {
            if (heading == null)
            {
                heading = Style(18,TextAnchor.MiddleLeft);
                label = Style(13,TextAnchor.MiddleLeft);
                compactLabel = Style(11,TextAnchor.MiddleLeft);
                right = Style(12,TextAnchor.MiddleRight);
                score = Style(22,TextAnchor.MiddleRight);
                value = Style(17,TextAnchor.MiddleLeft);
            }
            {
                points = net.Points + (tr ? " puan" : " pts");
                updates = net.Updates + (tr ? " güncelleme" : " updates");
                delta = (net.LastReward > 0 ? "+" : "") + net.LastReward;
                caption = chef && string.IsNullOrEmpty(kind) ? (tr ? "Şef bekliyor" : "Chef waiting") : Describe(kind,tr);
            }
            var oldColor = GUI.color;
            var oldMatrix = GUI.matrix;
            int oldDepth = GUI.depth;
            try
            {
                GUI.depth = -10;
                GUI.matrix = Matrix4x4.TRS(new Vector3(Screen.width-375*scale,(78 + row*268)*scale,0),
                    Quaternion.identity, new Vector3(scale,scale,1));
                DrawRoute(route, tr, 360, compactLabel);
                Pixel(3,4,360,248,8,new Color(.15f,.065f,.03f,.34f));
                Pixel(0,0,360,248,8,Ink);
                Pixel(3,3,354,242,6,Paper);
                Bell();
                Text(54,8,150,30,process ? (tr ? "Şef · Et" : "Chef · Meat") : chef ? (tr ? "Şef" : "Chef") : (tr ? "Garson" : "Waiter"),heading,Ink);
                Text(197,9,145,28,updates,right,Jade);
                Fill(17,44,326,1,Rule);
                float age = UnityEngine.Time.unscaledTime - eventTime;
                bool showReward = kind != "choice" && kind != "process_choice" && kind != "process_recipe" && kind != "process_binned" && kind != "retry" && net.Events > 0;
                bool live = !string.IsNullOrEmpty(kind);
                Pulse(live, age, out float p1, out float p2);
                for (int i=0; i<5; i++)
                    for (int j=0; j<6; j++)
                        Edge(process ? 104 : 81,68+i*28,173,62+j*25,net.Weight(true,i,j)*net.Inputs[i],false,p1-i*.025f);
                for (int j=0; j<6; j++)
                    for (int k=0; k<(process ? 2 : 4); k++)
                    {
                        bool chosen = live && k == net.Action;
                        Edge(173,62+j*25,255,process ? 98+k*52 : 73+k*34,net.Weight(false,j,k)*net.Hidden[j],
                            chosen,chosen ? p2-j*.035f : -1f);
                    }
                for (int i=0; i<5; i++)
                {
                    Text(18,57+i*28,process ? 83 : 60,22,(process ? (tr ? TrProcessIn : EnProcessIn) : chef ? (tr ? TrChefIn : EnChefIn) : (tr ? TrIn : EnIn))[i],chef ? compactLabel : label,Ink);
                    Node(process ? 104 : 81,68+i*28,net.Inputs[i],Jade,false);
                }
                for (int j=0; j<6; j++)
                    Node(173,62+j*25,Mathf.Clamp01(Mathf.Abs(net.Hidden[j])*3),net.Hidden[j]>=0 ? Jade : Rust,false);
                for (int k=0; k<(process ? 2 : 4); k++)
                {
                    bool chosen = live && k==net.Action;
                    Node(255,process ? 98+k*52 : 73+k*34,Mathf.Clamp01(Mathf.Abs(net.Outputs[k])),net.Outputs[k]>=0 ? Jade : Rust,chosen);
                    Text(272,process ? 87+k*52 : 62+k*34,81,22,(process ? (tr ? TrProcessOut : EnProcessOut) : chef ? (tr ? TrChefOut : EnChefOut) : (tr ? TrOut : EnOut))[k],chef ? compactLabel : label,chosen ? Jade : Ink);
                }
                Fill(17,204,326,1,Rule);
                if (currentSignal.Step != MealSignal.Phase.None)
                {
                    caption = chef ? currentSignal.Kitchen(tr) : currentSignal.Waiter(tr);
                    showReward = false;
                }
                Text(18,209,showReward ? 163 : 208,33,caption,label,chef && currentSignal.Step != MealSignal.Phase.None ? Jade : Ink);
                if (showReward) Text(184,209-5*Mathf.Clamp01(1-age*2),48,33,delta,value,net.LastReward<0 ? Rust : Jade);
                Text(234,209,108,33,points,score,Ink);
            }
            finally { GUI.depth=oldDepth; GUI.matrix=oldMatrix; GUI.color=oldColor; }
        }
    }
}
