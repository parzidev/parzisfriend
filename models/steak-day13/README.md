# Biftekçi · 13. gün

[Mod ve model paketi](https://github.com/parzidev/parzisfriend/releases/download/ppo-day13-r49/parzisfriend-day13.zip) · [Yalnız model](https://github.com/parzidev/parzisfriend/releases/download/ppo-day13-r49/model-day13.zip) · [Tur sonuçları](trials.tsv)

49. denemenin sonunda alınan kayıt. PPO ağı 54 güncelleme içeriyor. Ekip gerçek oyunda 10. günü 6, 11. günü 5, 12. günü 1 ve 13. günü 2 denemede geçti. 13. günün kazanan turunda beş masa tamamlandı. 14. günün sonucu kaydedilmedi. Önceki simülasyon sonuçları ayrı bir ölçümdür.

## Kurulum

1. PlateUp! kapalıyken mevcut mod ve `ChefBot` klasörlerini yedekle. Aynı modun Atölye kopyasını devre dışı bırak.
2. Tam paketteki `parzisfriend` klasörünü `PlateUp/PlateUp/Mods/` altına koy. Yalnız model paketini kullanıyorsan bu deneysel sürümün DLL dosyası ayrıca gerekir.
3. Paketteki `ChefBot` klasörünün içeriğini `%USERPROFILE%\AppData\LocalLow\It's Happening\PlateUp\ChefBot\` içine çıkar. CrossOver'da Steam şişesindeki `drive_c/users/crossover/AppData/LocalLow/It's Happening/PlateUp/ChefBot/` dizinini kullan. Aynı adlı dosyalar mevcut öğrenme verilerinin üzerine yazılır.
4. Restoranda F8 ile botları aç. Normal serviste oyun günlüğündeki `PPO snapshot loaded for play updates=54` satırı modelin yüklendiğini gösterir.

`ChefBot/ppo15.bin` ağ ağırlıklarını ve eğitim durumunu içerir. Normal oyun bu dosyayı yalnızca okur. Yardımcı modeller ve rota kayıtları oynadıkça değişebilir. Paket otomatik eğitim başlatmaz. PPO, modun sunduğu geçerli eylemler arasından seçim yapar. Yerleşim ve tarif adımlarında ayrıca oyun kuralları ve planlama kullanılır.

Paketin son derlemesi kısmi tabakları tamamlama ve iki tencerede eşzamanlı hazırlık değişikliklerini de içeriyor. Bu değişiklikler 13. gün kazanıldıktan sonra eklendi ve canlı oyunda henüz doğrulanmadı.
