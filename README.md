# Parzi's Friend

[PlateUp! için yerel bot modu](https://parzi.dev/plateup/). Her bot bir oyuncu yuvası kullanır. Botları oyunu kuran bilgisayar yönetir.

[Steam Atölyesi](https://steamcommunity.com/sharedfiles/filedetails/?id=3857596999) · [Son sürüm](https://github.com/parzidev/parzisfriend/releases/latest) · [Issues](https://github.com/parzidev/parzisfriend/issues)

## Yerel öğrenme

Bu kaynak sürümünde başlangıç modelleri DLL içindedir. Oyunu kuran bilgisayar her restoranın ağırlıklarını `ChefBot/learning` altında ayrı tutar. PPO, sonuçlanan servislerde doğrulanmış kararlardan öğrenir. Öğrenme için sunucu veya ayrı model indirmesi gerekmez. F1 menüsündeki “Öğrenme: Kapalı” düğmesi öğrenmeyi durdurur, botlar bildikleriyle oynamaya devam eder.

Botlar gündelik işlerde de deneyip ölçer: dar koridorda kim yol verecek, tencere pişerken beklemeli mi, son malzeme ocaktaki tencereye mi atılmalı, tabak lavaboya mı makineye mi gitmeli. Geçen süre ve yanan yemek ceza olarak yazılır, hızlı çıkan yol daha sık seçilir. Bu genel tecrübe yeni açılan restorana azaltılmış ağırlıkla taşınır. Raf boşsa tencere alınmaması gibi oyun kuralları ve bekleme sınırları kodda sabittir.

[Biftekçi deneyleri](models/steak-day13/trials.tsv) · [20 sentetik menüde model seçimi](models/workshop/selection.csv) · [Bağımsız simülasyon sonuçları](models/workshop/independent.csv)

## Yardıma ihtiyacım var

En çok taco ve kahveyi denedim. Diğer tarifleri deneyebilir, iki garsonun takıldığı düzenleri bildirebilir veya çevirileri gözden geçirebilirsin. [Sorun bildirirken](https://github.com/parzidev/parzisfriend/issues/new) tarif, bot görevleri, varsa harita kodu ve ne beklediğini yazman yeterli. Kod ve çeviri düzeltmeleri için pull request açabilirsin.

İstersen [plateup@parzi.dev](mailto:plateup@parzi.dev) adresine de yazabilirsin.

## I need help testing and translating

This is an open-source PlateUp! mod. I need help testing recipes beyond tacos and coffee, reproducing two-waiter delivery problems and reviewing translations. Please [open an issue](https://github.com/parzidev/parzisfriend/issues/new) with the recipe, bot roles, map seed if available, and what happened. Code and translation pull requests are welcome.

You can also email me at [plateup@parzi.dev](mailto:plateup@parzi.dev).

Subscribe on Steam or install the ZIP from Releases. Use one installation method. During preparation, press F1 for the team menu, F7 to add a bot and F8 to start or stop. The menu follows the game language. Click the language name in F1 to change it.

## Kurulum

Steam Atölyesi üzerinden abone olabilirsin. Elle kuracaksan önce Atölye aboneliğini kaldır.

1. Oyunu kapat. ZIP içindeki `parzisfriend` klasörünü oyunun `Mods` dizinine çıkar. DLL dosyasının yolu `PlateUp/Mods/parzisfriend/parzisfriend.dll` olmalı.
2. Eski `Mods/ChefBot` klasörü varsa onu `Mods` dışına taşı. AppData altındaki kayıt ve ayar klasörünü koru.
3. Restoranın hazırlık aşamasında F1 ile ekibi düzenle. F8 ile botları başlat. Menü oyun dilini izler. F1’de üstteki dil adına tıklayarak 12 dil arasında geçiş yapabilirsin.

## Ekip

| Rol | Görev |
| --- | --- |
| Aşçı | Mutfakta hazırlık yapar. Taco tepsilerini servis tezgâhına veya büfeye bırakır. |
| Garson | Masaların geliş sırasını ve kalan sabrı izler. Hazır yemekleri servis eder ve kalan tepsileri toplar. |
| Bulaşık | Kirli tabakları toplar, yıkar ve temiz tabakları yerine koyar. |
| Temizlik | Bulaşık rolündeki ayrı seçimdir. Salondaki kirleri hedefler ve mutfağa girmez. |
| Tümü | Hazırlığı, servisi ve bulaşığı tek bot üstlenir. |

## Taco otomasyonu

- Aşçı mikserden ve banttan hazır malzeme alabilir. Hazır malzeme yoksa uygun aletlerle kendisi hazırlar. Uygun sade tepsilere kalan porsiyon sayısını koruyarak peynir ekler.
- Garson ilk masanın siparişini balon çıkar çıkmaz alır. Önceki siparişten büfede yemek kaldıysa önce onu kaldırır. Yoğunlukta yeterli stok ve iki garson varsa ikinci masayı da açabilir. Öncelikli masanın beklediği porsiyonları diğer masa için kullanmaz.
- Garson ilk tepsiyi götürmeden önce masanın istediği sade ve peynirli taco sayısını ayrı ayrı kontrol eder. Örneğin 9 peynirli için önce üç tepsi hazırlanır. Sabır kritik seviyeye düşerse eldekiyle servis başlar. İlk porsiyondan sonra kalan tepsiler bekletilmez.
- Büfe kullanımı açık siparişlere ve servis edilebilir stoğa bağlıdır. Garson, büfeye giden müşterinin tepsisini almaz. Bekleme süresi masa uzaklığına ve kalan sabra göre değişir.
- İki uygun servis tezgâhı varsa biri tepsi dönüşü için ayrılır. Boş tepsiler mümkünse rafa döner. Raftan alım başarısız olursa aşçı güncel stoğu tekrar okur.

## Tuşlar

| Tuş | İşlev |
| --- | --- |
| F1 | Harita, ekip, tarifler ve tezgâhlar |
| F2 | Ayarları yeniden yükle |
| F3 | Çıkış tezgâhı için ürün seç |
| F4 | Tezgâh işaretlerini temizle |
| F5 / F6 | Çıkış / çalışma tezgâhını işaretle |
| F7 | Bot ekle |
| F8 | Botları başlat veya durdur |
| F9 | Mutfağın anlık durumunu kaydet |

## Ayarlar ve hata kayıtları

`%USERPROFILE%\AppData\LocalLow\It's Happening\PlateUp\ChefBot` içinde `config.txt`, tarif listesi `cookbook.txt`, son F9 kaydı `kitchen.txt` ve önceki 15 kayıt bulunur. CrossOver'da aynı klasör Steam şişesinin C sürücüsündedir.

Bir oyuncu ve üç bot için örnek ayarlar

```text
max_players = 4
bots_count_as_players = false
bot cook "Aşçı"
bot server "Garson"
bot dishwasher "Temizlik" clean_floors_only=true
```

`clean_floors_only=false` bulaşığı seçer. `make` stok listesini, `output` bitmiş ürün tezgâhlarını, `stash` çalışma alanlarını belirler. Otomatik taco hazırlığı için özel üretim listesini boş bırak.

## Derleme

Windows'ta .NET SDK ve .NET Framework 4.7.2 hedefleme paketiyle proje dizininde `dotnet build -c Release` çalıştır. Kurulum yolu farklıysa `-p:GameDir="D:\Games\steamapps\common\PlateUp\PlateUp"` ekle. Proje derlemeden sonra modu oyuna kopyalar.

macOS ve CrossOver için Roslyn 4.8 derleyicisini belirt.

```sh
CSC=/path/to/csc.exe ./build-crossover.sh
```

Bu betik `bin/Release/parzisfriend.dll` üretir. Dosyayı oyun kapalıyken `Mods/parzisfriend` içine kopyala.

## Bilinen sınırlar ve gelecek planı

Simülasyonlarda tepsi dönüşü, stok kontrolü, büfe bekleme süresi, temizlik ve müşteri trafiği sınandı. Her restoran düzeni canlı oyunda doğrulanmadı. Wok, tencere ve bahçe ürünleri gerektiren bazı tariflerde otomatik planlama eksik. Çevrimiçi lobinin oyuncu sınırı ayrıca geçerli olabilir.

- [ ] Kalabalık masalarda tahmin edilen ve istenen porsiyonları karşılaştırmak.
- [ ] Dar salonlarda müşteri geçişini ve tepsi iadesini birden fazla botla denemek.
- [ ] CrossOver açılışlarını ve arka arkaya oynanan günleri takip etmek.
- [x] Biftekçi, 3. yuvanın kopyası: 10. ve 11. gün canlı oyunda kazanıldı (25.12.2026). 12-15. günler ve diğer mutfaklar henüz tamamlanmadı.
- [ ] Makarna ve çorba menüsü, 4. yuvanın kopyası: 8. gün canlı oyunda kazanıldı (25.12.2026). 9. gün kazanılamadı, sonraki günler denenmedi.
- [x] F9 kayıtlarına botların son 30 saniyedeki kararlarını eklemek.

## Lisans

[Jesse Voogt’un ChefBot projesi](https://github.com/Jesse-Voo/plateup-chefbot) temel alınmıştır. [MIT lisansı](./LICENSE) geçerlidir. Bu bağımsız modun It's Happening veya Yogscast Games ile resmî bağlantısı yoktur.
