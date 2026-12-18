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
        GUIStyle heading, label, right, score, value;
        int lastCount = -1, lastPoints, lastUpdate;
        bool lastLanguage;
        string points, updates, delta, caption, lastKind;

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
        static void Edge(float x, float y, float endX, float endY, float signal, bool active, float phase)
        {
            float intensity = Mathf.Clamp01(Mathf.Abs(signal) * 7f);
            Color tint = signal >= 0 ? Jade : Rust;
            tint.a = .105f + intensity * .44f + (active ? .28f : 0);
            var saved = GUI.matrix;
            float dx = endX-x, dy = endY-y;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(dy,dx)*Mathf.Rad2Deg, new Vector2(x,y));
            Fill(x,y,Mathf.Sqrt(dx*dx + dy*dy),active ? 2f : 1f,tint);
            GUI.matrix = saved;
            if (phase < 0 || phase >= 1 || intensity < .015f) return;
            tint.a = .8f + intensity * .2f;
            float size = active ? 5 : 3;
            Fill(x + dx*phase - size/2, y + dy*phase - size/2, size, size, tint);
        }

        static string Describe(string kind, bool tr)
        {
            switch (kind)
            {
                case "choice": return tr ? "Görev seçti" : "Chose a task";
                case "retry": return tr ? "Tekrar deneyecek" : "Will retry";
                case "washed": return tr ? "Tabağı yıkadı" : "Washed a plate";
                case "restocked": return tr ? "Tabağı rafa koydu" : "Restocked a plate";
                case "ordered": return tr ? "Sipariş aldı" : "Took an order";
                case "served": return tr ? "Servis yaptı" : "Served a meal";
                case "cleared": return tr ? "Tepsiyi topladı" : "Cleared a tray";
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
            if (heading == null)
            {
                heading = Style(18,TextAnchor.MiddleLeft);
                label = Style(13,TextAnchor.MiddleLeft);
                right = Style(12,TextAnchor.MiddleRight);
                score = Style(22,TextAnchor.MiddleRight);
                value = Style(17,TextAnchor.MiddleLeft);
            }
            if (lastCount != net.Events || lastLanguage != tr || lastPoints != net.Points || lastUpdate != net.Updates || lastKind != kind)
            {
                lastKind = kind;
                lastCount = net.Events; lastLanguage = tr; lastPoints = net.Points; lastUpdate = net.Updates;
                points = net.Points + (tr ? " puan" : " pts");
                updates = net.Updates + (tr ? " güncelleme" : " updates");
                delta = (net.LastReward > 0 ? "+" : "") + net.LastReward;
                caption = Describe(kind,tr);
            }
            var oldColor = GUI.color;
            var oldMatrix = GUI.matrix;
            int oldDepth = GUI.depth;
            try
            {
                GUI.depth = -10;
                float scale = Mathf.Min(Screen.width/1420f, Screen.height/800f);
                GUI.matrix = Matrix4x4.TRS(new Vector3(Screen.width-375*scale,78*scale,0),
                    Quaternion.identity, new Vector3(scale,scale,1));
                Pixel(3,4,360,248,8,new Color(.15f,.065f,.03f,.34f));
                Pixel(0,0,360,248,8,Ink);
                Pixel(3,3,354,242,6,Paper);
                Bell();
                Text(54,8,150,30,tr ? "Garson" : "Waiter",heading,Ink);
                Text(197,9,145,28,updates,right,Jade);
                Fill(17,44,326,1,Rule);
                float age = UnityEngine.Time.unscaledTime - eventTime;
                bool showReward = kind != "choice" && kind != "retry" && net.Events > 0;
                bool live = !string.IsNullOrEmpty(kind);
                float pulse = live && age >= 0 && age < 1.4f ? age*1.75f : -1;
                for (int i=0; i<5; i++)
                    for (int j=0; j<6; j++)
                        Edge(81,68+i*28,173,62+j*25,net.Weight(true,i,j)*net.Inputs[i],false,pulse-i*.045f);
                for (int j=0; j<6; j++)
                    for (int k=0; k<4; k++)
                    {
                        bool chosen = live && k == net.Action;
                        Edge(173,62+j*25,255,73+k*34,net.Weight(false,j,k)*net.Hidden[j],
                            chosen,chosen ? pulse-1-j*.035f : -1f);
                    }
                for (int i=0; i<5; i++)
                {
                    Text(18,57+i*28,60,22,(tr ? TrIn : EnIn)[i],label,Ink);
                    Node(81,68+i*28,net.Inputs[i],Jade,false);
                }
                for (int j=0; j<6; j++)
                    Node(173,62+j*25,Mathf.Clamp01(Mathf.Abs(net.Hidden[j])*3),net.Hidden[j]>=0 ? Jade : Rust,false);
                for (int k=0; k<4; k++)
                {
                    bool chosen = live && k==net.Action;
                    Node(255,73+k*34,Mathf.Clamp01(Mathf.Abs(net.Outputs[k])),net.Outputs[k]>=0 ? Jade : Rust,chosen);
                    Text(272,62+k*34,81,22,(tr ? TrOut : EnOut)[k],label,chosen ? Jade : Ink);
                }
                Fill(17,204,326,1,Rule);
                Text(18,209,163,33,caption,label,Ink);
                if (showReward) Text(184,209-5*Mathf.Clamp01(1-age*2),48,33,delta,value,net.LastReward<0 ? Rust : Jade);
                Text(234,209,108,33,points,score,Ink);
            }
            finally { GUI.depth=oldDepth; GUI.matrix=oldMatrix; GUI.color=oldColor; }
        }
    }
}
