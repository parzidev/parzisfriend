using System;
using System.Collections.Generic;

namespace ChefBot
{
    // These are internal item names without their own localised game label.
    // Keep the raw keys intact for recipes, counter assignments and saves.
    internal static class UiIngredients
    {
        static readonly string[] Codes = "en fr de es ja pl pt-BR ru zh-CN zh-TW ko tr".Split(' ');
        static readonly Dictionary<string, string[]> Names = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Taco - Individual"] = "Taco|Taco|Taco|Taco|タコス|Taco|Taco|Тако|塔可|塔可|타코|Taco".Split('|'),
            ["Taco Tray"] = "Taco tray|Plateau à tacos|Taco-Tablett|Bandeja de tacos|タコストレイ|Taca na taco|Bandeja de tacos|Поднос для тако|塔可托盘|塔可托盤|타코 쟁반|Taco tepsisi".Split('|'),
            ["Tacos On Tray"] = "Plain tacos|Tacos nature|Tacos ohne Käse|Tacos sin queso|チーズなしタコス|Taco bez sera|Tacos sem queijo|Тако без сыра|原味塔可|原味塔可|기본 타코|Sade taco".Split('|'),
            ["Tortilla"] = "Tortilla|Tortilla|Tortilla|Tortilla|トルティーヤ|Tortilla|Tortilha|Тортилья|玉米饼|玉米餅|토르티야|Tortilla".Split('|'),
            ["Mince"] = "Minced meat|Viande hachée|Hackfleisch|Carne picada|ひき肉|Mięso mielone|Carne moída|Фарш|肉末|絞肉|다진 고기|Kıyma".Split('|'),
            ["Mince - Cooked"] = "Cooked mince|Viande hachée cuite|Gebratenes Hackfleisch|Carne picada cocinada|調理済みのひき肉|Usmażone mięso mielone|Carne moída cozida|Готовый фарш|熟肉末|熟絞肉|익힌 다진 고기|Pişmiş kıyma".Split('|'),
            ["Cheese"] = "Cheese|Fromage|Käse|Queso|チーズ|Ser|Queijo|Сыр|奶酪|起司|치즈|Peynir".Split('|'),
            ["Cheese - Grated"] = "Grated cheese|Fromage râpé|Geriebener Käse|Queso rallado|粉チーズ|Tarty ser|Queijo ralado|Тёртый сыр|芝士碎|起司絲|간 치즈|Rendelenmiş peynir".Split('|'),
            ["Coffee Cup"] = "Coffee cup|Tasse à café|Kaffeetasse|Taza de café|コーヒーカップ|Filiżanka do kawy|Xícara de café|Чашка для кофе|咖啡杯|咖啡杯|커피 잔|Kahve fincanı".Split('|'),
            ["Coffee Cup - Coffee"] = "Black coffee|Café noir|Schwarzer Kaffee|Café solo|ブラックコーヒー|Czarna kawa|Café preto|Чёрный кофе|黑咖啡|黑咖啡|블랙커피|Sade kahve".Split('|'),
            ["Iced Coffee"] = "Iced coffee|Café glacé|Eiskaffee|Café con hielo|アイスコーヒー|Kawa mrożona|Café gelado|Кофе со льдом|冰咖啡|冰咖啡|아이스커피|Buzlu kahve".Split('|'),
            ["Latte"] = "Latte|Café latte|Caffè Latte|Café latte|カフェラテ|Latte|Café com leite|Латте|拿铁|拿鐵|라테|Latte".Split('|'),
            ["Milk"] = "Milk|Lait|Milch|Leche|牛乳|Mleko|Leite|Молоко|牛奶|牛奶|우유|Süt".Split('|'),
            ["Milk - Frothed Ingredient"] = "Frothed milk|Mousse de lait|Milchschaum|Espuma de leche|フォームミルク|Spienione mleko|Espuma de leite|Молочная пена|奶泡|奶泡|우유 거품|Köpürtülmüş süt".Split('|'),
            ["Affogato Item"] = "Affogato|Affogato|Affogato|Affogato|アフォガート|Affogato|Affogato|Аффогато|阿芙佳朵|阿芙佳朵|아포가토|Affogato".Split('|'),
            ["Ice Cream - Serving"] = "Ice cream|Glace|Eiscreme|Helado|アイスクリーム|Lody|Sorvete|Мороженое|冰淇淋|冰淇淋|아이스크림|Dondurma".Split('|'),
            ["Ice Cream - Vanilla"] = "Vanilla ice cream|Glace à la vanille|Vanilleeis|Helado de vainilla|バニラアイス|Lody waniliowe|Sorvete de baunilha|Ванильное мороженое|香草冰淇淋|香草冰淇淋|바닐라 아이스크림|Vanilyalı dondurma".Split('|'),
            ["Ice Cream - Chocolate"] = "Chocolate ice cream|Glace au chocolat|Schokoladeneis|Helado de chocolate|チョコアイス|Lody czekoladowe|Sorvete de chocolate|Шоколадное мороженое|巧克力冰淇淋|巧克力冰淇淋|초콜릿 아이스크림|Çikolatalı dondurma".Split('|'),
            ["Ice Cream - Strawberry"] = "Strawberry ice cream|Glace à la fraise|Erdbeereis|Helado de fresa|いちごアイス|Lody truskawkowe|Sorvete de morango|Клубничное мороженое|草莓冰淇淋|草莓冰淇淋|딸기 아이스크림|Çilekli dondurma".Split('|'),
            ["Plate"] = "Plate|Assiette|Teller|Plato|皿|Talerz|Prato|Тарелка|盘子|盤子|접시|Tabak".Split('|'),
            ["Plate - Dirty"] = "Dirty plate|Assiette sale|Schmutziger Teller|Plato sucio|汚れた皿|Brudny talerz|Prato sujo|Грязная тарелка|脏盘子|髒盤子|더러운 접시|Kirli tabak".Split('|'),
            ["Bin Bag"] = "Bin bag|Sac-poubelle|Müllsack|Bolsa de basura|ゴミ袋|Worek na śmieci|Saco de lixo|Мешок для мусора|垃圾袋|垃圾袋|쓰레기봉투|Çöp torbası".Split('|'),
            ["Mop"] = "Mop|Serpillière|Wischmopp|Fregona|モップ|Mop|Esfregão|Швабра|拖把|拖把|대걸레|Paspas".Split('|')
        };

        internal static string Name(string raw, string code)
        {
            if (string.IsNullOrEmpty(raw) || !Names.TryGetValue(raw, out var row)) return raw;
            int index = Array.IndexOf(Codes, code);
            return row[index >= 0 && index < row.Length ? index : 0];
        }
    }
}
