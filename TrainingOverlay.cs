using UnityEngine;

namespace ChefBot
{
    /// <summary>One row of cards along the bottom edge: what each learner sees, decides and gained.</summary>
    internal sealed class TrainingOverlay
    {
        static readonly Color Ink = new Color(.205f, .148f, .13f);
        static readonly Color Soft = new Color(.43f, .35f, .30f);
        static readonly Color Paper = new Color(1f, .961f, .844f);
        static readonly Color Jade = new Color(.072f, .43f, .332f);
        static readonly Color Rust = new Color(.78f, .27f, .16f);
        static readonly Color Gold = new Color(1f, .708f, .146f);
        static readonly Color Rule = new Color(.83f, .76f, .63f);

        static readonly string[] TrWaiterIn = { "Kapıdaki sıra", "Açık siparişler", "Temiz tabaklar", "Kirli tabaklar", "Aciliyet" };
        static readonly string[] EnWaiterIn = { "Door queue", "Open orders", "Clean plates", "Dirty plates", "Urgency" };
        static readonly string[] TrWaiterOut = { "Sipariş al", "Servis et", "Masayı topla", "Bulaşık yıka" };
        static readonly string[] EnWaiterOut = { "Take order", "Serve", "Clear table", "Wash dishes" };
        static readonly string[] TrCookIn = { "Açık siparişler", "Boş tezgâhlar", "Aşçıya uzaklık", "Garsona uzaklık", "Masaya uzaklık" };
        static readonly string[] EnCookIn = { "Open orders", "Free counters", "Distance to cook", "Distance to server", "Distance to table" };
        static readonly string[] TrCookOut = { "Aşçının yanı", "Garsonun yanı", "Masanın yanı", "Boş alan" };
        static readonly string[] EnCookOut = { "Near the cook", "Near the server", "Near the table", "Open space" };
        static readonly string[] TrMeatIn = { "Biftek", "Doğranmış et", "Yakındaki ocak", "Yakındaki tezgâh", "Boş tezgâhlar" };
        static readonly string[] EnMeatIn = { "Steak", "Chopped meat", "Nearby hob", "Nearby counter", "Free counters" };
        static readonly string[] TrMeatOut = { "Pişir", "Doğra" };
        static readonly string[] EnMeatOut = { "Cook", "Chop" };
        static readonly string[] TrWashIn = { "Kapıdaki sıra", "Açık siparişler", "Temiz tabaklar", "Masadaki kirliler", "Uzaklık" };
        static readonly string[] EnWashIn = { "Door queue", "Open orders", "Clean plates", "Dishes on tables", "Distance" };
        static readonly string[] TrWashOut = { "En yakın masa", "Az tabaklı masa" };
        static readonly string[] EnWashOut = { "Nearest table", "Fewest dishes" };

        const float CardWidth = 340, CardHeight = 126, Gap = 10, Legend = 18, Margin = 6;
        const float InputX = 126, HiddenX = 174, OutputX = 222, Top = 33, Row = 13;

        // Coordinates are laid out in card units and drawn in whole screen pixels, so text
        // is rasterised at its final size instead of being stretched.
        float scale = 1, originX, originY;
        float styledScale = -1;
        GUIStyle title, left, rightAligned, centered;
        int washerEvents = -1;
        float washerEventTime = -10f;

        void Styles()
        {
            if (title != null && Mathf.Approximately(styledScale, scale)) return;
            styledScale = scale;
            title = Style(14, TextAnchor.MiddleLeft);
            left = Style(11, TextAnchor.MiddleLeft);
            rightAligned = Style(11, TextAnchor.MiddleRight);
            centered = Style(11, TextAnchor.MiddleCenter);
        }

        GUIStyle Style(int size, TextAnchor anchor)
        {
            return new GUIStyle(GUI.skin.label) { fontSize = Mathf.Max(9, Mathf.RoundToInt(size * scale)), alignment = anchor,
                fontStyle = FontStyle.Bold, wordWrap = false, padding = new RectOffset(0,0,0,0),
                normal = { textColor = Color.white } };
        }

        Rect Area(float x, float y, float w, float h)
        {
            float x0 = Mathf.Round(originX + x * scale), y0 = Mathf.Round(originY + y * scale);
            return new Rect(x0, y0, Mathf.Max(1, Mathf.Round(originX + (x + w) * scale) - x0), Mathf.Max(1, Mathf.Round(originY + (y + h) * scale) - y0));
        }

        void Fill(float x, float y, float w, float h, Color c)
        {
            GUI.color = c;
            GUI.DrawTexture(Area(x,y,w,h), Texture2D.whiteTexture);
        }

        void Text(float x, float y, float w, float h, string text, GUIStyle style, Color color)
        {
            GUI.color = color;
            GUI.Label(Area(x,y,w,h), text, style);
        }

        // The same clipped corners are used for the paper and the nodes.
        void Pixel(float x, float y, float w, float h, float cut, Color c)
        {
            Fill(x + cut, y, w - 2 * cut, h, c);
            Fill(x, y + cut, cut, h - 2 * cut, c);
            Fill(x + w - cut, y + cut, cut, h - 2 * cut, c);
        }

        void Node(float x, float y, float strength, Color accent, bool selected)
        {
            if (selected) Pixel(x-6,y-6,12,12,3,Gold);
            Pixel(x-4,y-4,8,8,2,Ink);
            Pixel(x-3,y-3,6,6,1,selected ? accent : Color.Lerp(Paper, accent, strength));
        }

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

        // Direction follows the forward pass. Colour encodes sign, opacity
        // encodes magnitude of the actual weighted activation.
        void Edge(float x, float y, float endX, float endY, float signal, bool active, float phase)
        {
            float intensity = Mathf.Clamp01(Mathf.Abs(signal) * 7f);
            Color tint = signal >= 0 ? Jade : Rust;
            tint.a = .105f + intensity * .44f + (active ? .28f : 0);
            float dx = (endX-x) * scale, dy = (endY-y) * scale, length = Mathf.Sqrt(dx*dx + dy*dy);
            Line(x, y, dx, dy, length, active ? 2f : 1f, tint);
            if (phase < 0 || phase >= 2 || intensity < .015f) return;
            float progress = Mathf.Clamp01(phase);
            tint.a = .85f * (phase <= 1.45f ? 1f : Mathf.Clamp01((2f-phase)/.55f));
            Line(x, y, dx, dy, length * progress, 2f, tint);
            if (phase < 1f)
            {
                float size = active ? 5 : 3;
                Fill(x + (endX-x)*progress - size/2, y + (endY-y)*progress - size/2, size, size, tint);
            }
        }

        void Line(float x, float y, float dx, float dy, float length, float thickness, Color tint)
        {
            var saved = GUI.matrix;
            float width = Mathf.Max(1, thickness * scale);
            GUI.matrix = saved * Matrix4x4.TRS(new Vector3(originX + x*scale, originY + y*scale, 0),
                Quaternion.Euler(0,0,Mathf.Atan2(dy,dx)*Mathf.Rad2Deg), Vector3.one);
            GUI.color = tint;
            GUI.DrawTexture(new Rect(0, -width/2, length, width), Texture2D.whiteTexture);
            GUI.matrix = saved;
        }

        static string Number(int value, bool tr)
        {
            string text = value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
            return tr ? text.Replace(',', '.') : text;
        }

        static string Decimal(float value, bool tr, string format = "0.0")
        {
            string text = value.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
            return tr ? text.Replace('.', ',') : text;
        }

        static string Count(int value, bool tr, string trNoun, string enOne, string enMany)
            => Number(value, tr) + " " + (tr ? trNoun : value == 1 ? enOne : enMany);
        static string Updates(int value, bool tr) => Count(value, tr, "güncelleme", "update", "updates");
        static string Points(int value, bool tr) => Count(value, tr, "puan", "point", "points");
        static string Steps(int value, bool tr) => Count(value, tr, "adım", "step", "steps");
        static string Seconds(float value, bool tr) => Decimal(value, tr) + (tr ? " saniye" : " seconds");

        static string Describe(string kind, bool tr)
        {
            switch (kind)
            {
                case "process_recipe": return tr ? "Tarifi izliyor" : "Following recipe";
                case "process_choice": return tr ? "Kararı ağ verdi" : "Network decided";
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

        static string DishChoice(string choice, bool tr)
        {
            if (string.IsNullOrEmpty(choice)) return tr ? "Bulaşık bekliyor" : "Waiting for dishes";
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
            return tr ? "Bulaşık bekliyor" : "Waiting for dishes";
        }

        static string RouteText(RouteSignal route, bool tr)
        {
            float now = Time.unscaledTime;
            if (!route.Active || now < route.Time || now - route.Time > 30f) return null;
            string text = (tr ? "Yol: " : "Route: ") + Steps(route.Steps, tr);
            if (!route.Completed)
                return route.ExpectedSeconds > 0 ? text + (tr ? ", tahmini " : ", about ") + Seconds(route.ExpectedSeconds, tr) : text;
            if (!route.Reached) return text + (tr ? ", ulaşamadı" : ", not reached");
            // A subsequent delivery leg is still a prediction at pickup.
            if (route.HasAlternative)
                return text + ", " + Seconds(route.ComparisonSeconds, tr) + (tr ? " (diğer yol: " : " (other way: ") + Decimal(route.AlternativeSeconds, tr) + ")";
            return text + ", " + Seconds(route.Seconds, tr);
        }

        internal void Draw(TrainingNet waiter, string waiterEvent, float waiterTime, bool tr,
            TrainingNet chef, string chefEvent, float chefTime, MealSignal signal,
            TrainingNet processNet, string processEvent, float processTime,
            RouteSignal waiterRoute, RouteSignal chefRoute, TrainingNet washer,
            int dishUpdates, string dishAction, int floorUpdates, string floorAction, float floorReward)
        {
            int count = (waiter != null ? 1 : 0) + (chef != null ? 1 : 0) + (washer != null ? 1 : 0);
            if (count == 0) return;
            float now = Time.unscaledTime;
            if (waiter == null || chef == null || !signal.Live(now)) signal = default;
            bool process = chef != null && processNet != null && !string.IsNullOrEmpty(processEvent)
                && now >= processTime && now - processTime < 3.5f && signal.Step == MealSignal.Phase.None;
            if (process) { chef = processNet; chefEvent = processEvent; chefTime = processTime; }

            scale = Mathf.Min(Screen.width / 1060f, Screen.height / 720f);
            float width = count * CardWidth + (count - 1) * Gap;
            float x = (Screen.width - width * scale) / 2f;
            originY = Screen.height - (CardHeight + Margin) * scale;
            var oldColor = GUI.color; var oldMatrix = GUI.matrix; int oldDepth = GUI.depth;
            try
            {
                GUI.depth = -10;
                Styles();
                originX = x;
                DrawLegend(width, tr);
                if (waiter != null) { DrawRole(waiter, waiterEvent, waiterTime, tr, false, false, signal, waiterRoute); originX += (CardWidth + Gap) * scale; }
                if (chef != null) { DrawRole(chef, chefEvent, chefTime, tr, true, process, signal, chefRoute); originX += (CardWidth + Gap) * scale; }
                if (washer != null) DrawWasher(washer, tr, dishUpdates, dishAction, floorUpdates, floorAction, floorReward);
            }
            finally { GUI.depth = oldDepth; GUI.matrix = oldMatrix; GUI.color = oldColor; }
        }

        void DrawLegend(float width, bool tr)
        {
            const float w = 330;
            float x = (width - w) / 2, y = -Legend - 2;
            Pixel(x,y,w,Legend,4,Ink); Pixel(x+2,y+2,w-4,Legend-4,3,Paper);
            Fill(x+12,y+8,14,2,Jade);
            Text(x+31,y+2,96,14,tr ? "Kararı destekler" : "Supports choice",left,Jade);
            Fill(x+133,y+8,14,2,Rust);
            Text(x+152,y+2,100,14,tr ? "Karara karşı" : "Against choice",left,Rust);
            Text(x+242,y+2,78,14,tr ? "F10: gizle" : "F10: hide",rightAligned,Soft);
        }

        void DrawCard(string name, TrainingNet net, bool tr)
        {
            Pixel(0,0,CardWidth,CardHeight,5,Ink); Pixel(2,2,CardWidth-4,CardHeight-4,4,Paper);
            Text(10,4,105,18,name,title,Ink);
            Text(118,4,116,18,Updates(net.Updates,tr),rightAligned,Jade);
            Text(240,4,90,18,Points(net.Points,tr),rightAligned,Ink);
            Fill(10,24,CardWidth-20,1,Rule);
            Fill(10,95,CardWidth-20,1,Rule);
        }

        void DrawNetwork(TrainingNet net, string[] inputs, string[] outputs, bool observed, bool live, float age)
        {
            Pulse(live, age, out float p1, out float p2);
            const float middle = Top + 2 * Row;
            float step = outputs.Length == 2 ? 26 : 16;
            float HiddenY(int j) => middle + (j - 2.5f) * 11;
            float OutputY(int k) => middle + (k - (outputs.Length - 1) / 2f) * step;
            for (int i=0;i<inputs.Length;i++) for (int j=0;j<6;j++)
                Edge(InputX,Top+i*Row,HiddenX,HiddenY(j),observed ? net.Weight(true,i,j)*net.Inputs[i] : 0,false,p1-i*.025f);
            for (int j=0;j<6;j++) for (int k=0;k<outputs.Length;k++)
            {
                bool chosen = live && k == net.Action;
                Edge(HiddenX,HiddenY(j),OutputX,OutputY(k),observed ? net.Weight(false,j,k)*net.Hidden[j] : 0,chosen,chosen ? p2-j*.035f : -1);
            }
            for (int i=0;i<inputs.Length;i++)
            {
                Text(8,Top+i*Row-7,110,14,inputs[i],rightAligned,Ink);
                Node(InputX,Top+i*Row,observed ? net.Inputs[i] : 0,Jade,false);
            }
            for (int j=0;j<6;j++)
                Node(HiddenX,HiddenY(j),observed ? Mathf.Clamp01(Mathf.Abs(net.Hidden[j])*3) : 0,observed && net.Hidden[j]<0 ? Rust : Jade,false);
            for (int k=0;k<outputs.Length;k++)
            {
                bool chosen = live && k == net.Action;
                Node(OutputX,OutputY(k),observed ? Mathf.Clamp01(Mathf.Abs(net.Outputs[k])) : 0,observed && net.Outputs[k]<0 ? Rust : Jade,chosen);
                Text(OutputX+10,OutputY(k)-7,CardWidth-OutputX-14,14,outputs[k],left,chosen ? Jade : Ink);
            }
        }

        void DrawRole(TrainingNet net, string kind, float eventTime, bool tr, bool chef, bool process, MealSignal signal, RouteSignal route)
        {
            DrawCard(process ? (tr ? "Aşçı: et" : "Cook: meat") : chef ? (tr ? "Aşçı" : "Cook") : (tr ? "Garson" : "Server"), net, tr);
            bool live = !string.IsNullOrEmpty(kind);
            DrawNetwork(net,
                process ? (tr ? TrMeatIn : EnMeatIn) : chef ? (tr ? TrCookIn : EnCookIn) : (tr ? TrWaiterIn : EnWaiterIn),
                process ? (tr ? TrMeatOut : EnMeatOut) : chef ? (tr ? TrCookOut : EnCookOut) : (tr ? TrWaiterOut : EnWaiterOut),
                true, live, Time.unscaledTime - eventTime);
            if (signal.Step != MealSignal.Phase.None)
                Text(10,96,CardWidth-20,14,chef ? signal.Kitchen(tr) : signal.Waiter(tr),centered,chef ? Jade : Ink);
            else
            {
                Text(10,96,210,14,chef && !live ? (tr ? "Aşçı bekliyor" : "Cook waiting") : Describe(kind,tr),left,Ink);
                bool reward = live && net.Events > 0 && kind != "choice" && kind != "retry"
                    && kind != "process_choice" && kind != "process_recipe" && kind != "process_binned";
                if (reward) Text(224,96,106,14,(net.LastReward > 0 ? "+" : "") + Points(net.LastReward,tr),rightAligned,net.LastReward < 0 ? Rust : Jade);
            }
            string walk = RouteText(route, tr);
            if (walk != null) Text(10,109,CardWidth-20,14,walk,left,Soft);
        }

        void DrawWasher(TrainingNet net, bool tr, int dishUpdates, string dishAction, int floorUpdates, string floorAction, float reward)
        {
            DrawCard(tr ? "Bulaşıkçı" : "Dishwasher", net, tr);
            if (washerEvents != net.Events)
            {
                if (net.Events > 0 && washerEvents >= 0 && net.Events > washerEvents) washerEventTime = Time.unscaledTime;
                washerEvents = net.Events;
            }
            bool observed = net.Events > 0;
            float age = Time.unscaledTime - washerEventTime;
            DrawNetwork(net, tr ? TrWashIn : EnWashIn, tr ? TrWashOut : EnWashOut, observed, observed && age < 2f, age);
            Text(10,96,210,14,DishChoice(dishAction,tr),left,Ink);
            Text(224,96,106,14,Updates(dishUpdates,tr),rightAligned,Soft);
            string floor = floorUpdates == 0 ? (tr ? "Yer temizliği bekliyor" : "Floor cleaning: waiting")
                : (floorAction == "floor" ? (tr ? "Yeri temizle" : "Clean the floor") : (tr ? "Yeri sonra temizle" : "Clean the floor later"))
                    + " (" + Decimal(reward, tr, "+0.0;-0.0;0.0") + ")";
            Text(10,109,210,14,floor,left,Ink);
            Text(224,109,106,14,Count(floorUpdates,tr,"gözlem","observation","observations"),rightAligned,Soft);
        }
    }
}
