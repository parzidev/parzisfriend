using System;
using UnityEngine;

namespace ChefBot
{
    internal static class MenuArt
    {
        static readonly Color Ink = new Color(0.26f, 0.176f, 0.145f);
        static readonly Color Cream = new Color(1f, 0.973f, 0.914f);
        static readonly Color Tomato = new Color(0.722f, 0.255f, 0.184f);
        static GUIStyle caption, personText;

        public static void Pill(Rect rect, Color color, float radius)
        {
            Color old = GUI.color;
            GUI.color = Color.white;
            GUI.DrawTexture(rect, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, color, 0f, radius);
            GUI.color = old;
        }

        static Rect Part(Rect r, float x, float y, float w, float h)
        { return new Rect(r.x + r.width * x, r.y + r.height * y, r.width * w, r.height * h); }
        static void Shape(Rect r, float x, float y, float w, float h, Color c, float radius = 2f)
        { Pill(Part(r, x, y, w, h), c, radius); }

        public static void Hat(Rect r)
        {
            Pill(r, Tomato, r.width / 2);
            Shape(r, .25f, .34f, .5f, .25f, Cream, r.width * .12f);
            Shape(r, .34f, .24f, .32f, .3f, Cream, r.width * .15f);
            Shape(r, .32f, .56f, .36f, .16f, Cream, 2);
        }

        public static void Person(Rect r, string botLabel)
        {
            Pill(r, Ink, r.width / 2);
            if (botLabel == null)
            {
                Shape(r, .37f, .22f, .26f, .26f, Cream, r.width);
                Shape(r, .23f, .53f, .54f, .27f, Cream, r.width * .2f);
            }
            else
            {
                if (personText == null) personText = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, normal = { textColor = Color.white } };
                personText.fontSize = Mathf.Max(9, Mathf.RoundToInt(r.height * .36f));
                personText.font = UiLanguage.Font ?? GUI.skin.label.font;
                GUI.Label(Part(r, .08f, .28f, .84f, .57f), botLabel, personText);
                Shape(r, .33f, .16f, .34f, .12f, Cream, r.width * .08f);
                Shape(r, .39f, .1f, .22f, .12f, Cream, r.width * .08f);
            }
        }

        public static void Tile(Rect r, MapCell cell, Color baseColour)
        {
            string n = (cell.Name ?? "").ToLowerInvariant();
            string k = (cell.Kind ?? "").ToLowerInvariant();
            string text = "Tezgâh";
            if (k == "table") text = "Masa";
            else if (n.Contains("buffet")) text = "Büfe";
            else if (n.Contains("grabber") || n.Contains("conveyor")) text = "Bant";
            else if (n.Contains("tortilla")) text = "Tortilla";
            else if (n.Contains("cheese")) text = "Peynir";
            else if (n.Contains("mince")) text = "Kıyma";
            else if (n.Contains("tray")) text = "Tepsi";
            else if (n.Contains("hob") || n.Contains("oven")) text = "Ocak";
            else if (n.Contains("sink")) text = "Evye";
            else if (n.Contains("mixer")) text = "Mikser";
            else if (k == "bin" || n == "bin" || n.StartsWith("bin -")) text = "Çöp";
            else if (k == "source") text = "Malzeme";
            Rect tile = new Rect(r.x + 2, r.y + 2, r.width - 4, r.height - 4);
            Pill(new Rect(tile.x, tile.y + 1.5f, tile.width, tile.height), new Color(Ink.r, Ink.g, Ink.b, .13f), 6);
            Color pastel = Color.Lerp(baseColour, Cream, .60f); pastel.a = 1;
            Pill(tile, pastel, 6);
            Rect icon = new Rect(tile.x + tile.width * .22f, tile.y + tile.height * .13f, tile.width * .56f, tile.height * (r.width > 45 ? .48f : .65f));
            if (text == "Masa")
            {
                Shape(icon, .18f, .2f, .64f, .6f, Ink, 3); Shape(icon, .3f, .31f, .4f, .38f, pastel, 2);
                Shape(icon, .37f, .02f, .26f, .12f, Ink); Shape(icon, .37f, .86f, .26f, .12f, Ink);
            }
            else if (text == "Ocak")
            {
                Shape(icon, .08f, .08f, .84f, .84f, Ink, 3); Shape(icon, .25f, .25f, .5f, .5f, pastel, 20); Shape(icon, .38f, .38f, .24f, .24f, Ink, 20);
            }
            else if (text == "Bant")
            {
                Shape(icon, .05f, .2f, .9f, .6f, Ink, 8); Shape(icon, .15f, .3f, .7f, .4f, pastel, 8);
                Shape(icon, .3f, .45f, .4f, .1f, Ink); Shape(icon, .62f, .36f, .12f, .28f, Ink);
            }
            else if (text == "Peynir" || text == "Tortilla" || text == "Kıyma")
            {
                Shape(icon, .18f, .15f, .64f, .7f, Ink, text == "Peynir" ? 3 : 20);
                Shape(icon, .3f, .3f, .12f, .12f, pastel, 10); Shape(icon, .56f, .5f, .13f, .13f, pastel, 10);
            }
            else if (text == "Evye")
            {
                Shape(icon, .08f, .2f, .84f, .65f, Ink, 4); Shape(icon, .2f, .3f, .6f, .43f, pastel, 5); Shape(icon, .43f, .02f, .14f, .25f, Ink);
            }
            else if (text == "Çöp")
            {
                Shape(icon, .24f, .24f, .52f, .65f, Ink, 3); Shape(icon, .18f, .12f, .64f, .1f, Ink); Shape(icon, .36f, .35f, .08f, .38f, pastel); Shape(icon, .56f, .35f, .08f, .38f, pastel);
            }
            else if (text == "Mikser")
            {
                Shape(icon, .2f, .12f, .6f, .2f, Ink, 4); Shape(icon, .44f, .27f, .12f, .35f, Ink); Shape(icon, .22f, .58f, .56f, .28f, Ink, 6); Shape(icon, .32f, .61f, .36f, .1f, pastel);
            }
            else
            {
                Shape(icon, .1f, .17f, .8f, .68f, Ink, 3); Shape(icon, .2f, .27f, .6f, .24f, pastel, 2); Shape(icon, .4f, .59f, .2f, .07f, pastel);
            }
            if (r.width > 45)
            {
                if (caption == null) caption = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, clipping = TextClipping.Clip, normal = { textColor = Ink } };
                caption.fontSize = Mathf.Clamp(Mathf.RoundToInt(r.width * .16f), 8, 10);
                caption.font = UiLanguage.Font ?? GUI.skin.label.font;
                GUI.Label(new Rect(tile.x + 1, tile.y + tile.height * .66f, tile.width - 2, tile.height * .27f), UiText.T(text), caption);
            }
        }
    }
}
