using System;
using System.Collections.Generic;
using KitchenData;
using UnityEngine;
using Font = UnityEngine.Font;

namespace ChefBot
{
    internal static class UiLanguage
    {
        const string PreferenceKey = "parzisfriend.ui.language";
        static readonly string[] Codes = { "en", "fr", "de", "es", "ja", "pl", "pt-BR", "ru", "zh-CN", "zh-TW", "ko", "tr" };
        static readonly string[] Names = { "English", "Français", "Deutsch", "Español", "日本語", "Polski", "Português (Brasil)", "Русский", "简体中文", "繁體中文", "한국어", "Türkçe" };
        static readonly Locale[] Locales = { Locale.English, Locale.French, Locale.German, Locale.Spanish, Locale.Japanese, Locale.Polish, Locale.PortugueseBrazil, Locale.Russian, Locale.ChineseSimplified, Locale.ChineseTraditional, Locale.Korean, Locale.Turkish };
        static bool loaded;
        static int selection = -1;
        static GameData indexedData;
        static int indexedLanguage = -1;
        static readonly Dictionary<string, string> itemNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();
        static HashSet<string> installedFonts;

        static void Load()
        {
            if (loaded) return;
            loaded = true;
            selection = Array.IndexOf(Codes, PlayerPrefs.GetString(PreferenceKey, "auto"));
        }

        static int Index
        {
            get
            {
                Load();
                if (selection >= 0) return selection;
                int index = Array.IndexOf(Locales, Localisation.CurrentLocale);
                return index >= 0 ? index : 0;
            }
        }

        internal static string Code => Codes[Index];
        internal static string Name
        {
            get
            {
                int index = Index;
                return selection < 0 ? "Auto · " + Names[index] : Names[index];
            }
        }

        internal static void Next()
        {
            Load();
            selection++;
            if (selection >= Codes.Length) selection = -1;
            PlayerPrefs.SetString(PreferenceKey, selection < 0 ? "auto" : Codes[selection]);
            PlayerPrefs.Save();
        }

        // Asset names remain the lookup keys; no game data or game locale is changed.
        internal static string Item(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return raw;
            int index = Index;
            string specificName = UiIngredients.Name(raw, Codes[index]);
            if (!string.Equals(specificName, raw, StringComparison.Ordinal)) return specificName;
            var data = GameData.Main;
            if (data == null) return raw;
            if (indexedData != data || indexedLanguage != index)
            {
                itemNames.Clear();
                indexedData = data;
                indexedLanguage = index;
                foreach (var dish in data.Get<Dish>())
                {
                    if (dish == null || dish.Info == null) continue;
                    var translated = dish.Info.Get(Locales[index]);
                    if (translated == null || string.IsNullOrWhiteSpace(translated.Name)) continue;
                    if (dish.UnlocksMenuItems != null)
                        foreach (var menuItem in dish.UnlocksMenuItems)
                            if (menuItem.Item != null) AddName(menuItem.Item.name, translated.Name);
                }
                foreach (var appliance in data.Get<Appliance>())
                {
                    if (appliance == null || appliance.Info == null) continue;
                    var translated = appliance.Info.Get(Locales[index]);
                    if (translated == null || string.IsNullOrWhiteSpace(translated.Name)) continue;
                    AddName(appliance.name, translated.Name);
                    var english = appliance.Info.Get(Locale.English);
                    if (english != null) AddName(english.Name, translated.Name);
                }
            }
            return itemNames.TryGetValue(raw, out var name) ? name : UiIngredients.Name(raw, Codes[index]);
        }

        static void AddName(string raw, string translated)
        {
            if (!string.IsNullOrEmpty(raw) && !itemNames.ContainsKey(raw)) itemNames.Add(raw, translated);
        }

        internal static Font Font
        {
            get
            {
                string code = Code;
                if (code != "ja" && code != "zh-CN" && code != "zh-TW" && code != "ko") return null;
                if (fonts.TryGetValue(code, out var font)) return font;
                if (installedFonts == null) installedFonts = new HashSet<string>(UnityEngine.Font.GetOSInstalledFontNames(), StringComparer.OrdinalIgnoreCase);
                string[] candidates = code == "ko"
                    ? new[] { "Malgun Gothic", "Apple SD Gothic Neo", "Noto Sans CJK KR", "Arial Unicode MS" }
                    : code == "ja"
                        ? new[] { "Yu Gothic", "Meiryo", "Hiragino Sans", "Noto Sans CJK JP", "SimSun", "Arial Unicode MS" }
                        : code == "zh-TW"
                            ? new[] { "Microsoft JhengHei", "PingFang TC", "STHeiti", "Noto Sans CJK TC", "SimSun", "Arial Unicode MS" }
                            : new[] { "Microsoft YaHei", "SimSun", "Hiragino Sans GB", "STHeiti", "Noto Sans CJK SC", "Arial Unicode MS" };
                foreach (string candidate in candidates)
                {
                    if (!installedFonts.Contains(candidate)) continue;
                    font = UnityEngine.Font.CreateDynamicFontFromOSFont(candidate, 16);
                    if (font != null) break;
                }
                fonts[code] = font;
                return font;
            }
        }
    }
}
