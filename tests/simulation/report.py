"""Check one complete run and summarize independent evaluation in Turkish."""
import csv
import math
import pathlib
import sys

NAMES = dict(coffee='Kahve', steak='Biftek', tacos='Taco', pizza='Pizza', burger='Burger',
             salad='Salata', fish='Balık', hotdog='Sosisli', breakfast='Kahvaltı', pie='Turta',
             turkey='Hindi', dumplings='Mantı', stir_fry='Wok', pomodoro='Pomodoro',
             fajitas='Fajita', sandwich='Sandviç', sundae='Dondurma', cakes='Pastane',
             birthday_cake='Doğum günü pastası', wellington='Beef Wellington')


def read(path):
    with path.open(encoding='utf-8-sig', newline='') as f:
        return list(csv.DictReader(f))


def check(ok, message):
    if not ok:
        raise ValueError(message)


def rate(row):
    return 100 * int(row['served']) / int(row['requested'])


def summary(row):
    return (f"{row['completed_days']}/{row['restaurants']} | %{rate(row):.1f} | "
            f"{float(row['mean_served_wait_seconds']):.1f} sn | {row['burned']}")


def main(folder):
    run, = read(folder / 'run.csv')
    rows = read(folder / 'results.csv')
    rounds = int(run['rounds'])
    check(run['load_save_verified'].lower() == 'true', 'Model kaydı doğrulanamadı.')
    train = [r for r in rows if r['phase'] == 'training' and r['menu'] == 'all']
    check(len(train) == rounds and all(int(r['restaurants']) == 20 for r in train), 'Eğitim eksik.')
    days_log = read(folder / 'training-days.csv')
    check(len(days_log) == 20 * rounds and len({r['seed'] for r in days_log}) == len(days_log), 'Günler yinelendi.')
    for i, row in enumerate(days_log):
        n = i // 20
        check(row['menu'] == tuple(NAMES)[i % 20] and int(row['round']) == n + 1, 'Menü sırası hatalı.')
        check(row['start_snapshot'] == (f'checkpoint-{n:05}' if n else 'baseline'), 'Model zinciri kopuk.')
        if row['menu'] in ('coffee', 'salad', 'sandwich', 'sundae'):
            check(int(row['burned']) == 0, 'Isıtılmayan üründe yanma.')
        if row['menu'] in ('coffee', 'tacos', 'fajitas', 'sandwich', 'sundae', 'cakes', 'birthday_cake'):
            check(row['washer_samples'] == '0' and row['washed'] == '0', 'Tabaksız menüde yıkama.')
    for role in ('cook_samples', 'waiter_samples', 'washer_samples'):
        check(sum(int(r[role]) for r in train) == int(run[role]) > 0, role)
    for r in rows:
        check(int(r['requested']) == int(r['served']) + int(r['lost']), 'Porsiyon sayısı tutarsız.')
        check(math.isfinite(float(r['objective'])), 'Geçersiz puan.')
    validation = [r for r in rows if r['phase'].endswith('_validation') and r['menu'] == 'all']
    check(len(validation) == rounds + 1 and max(validation, key=lambda r:float(r['objective']))['round'] == run['best_round'], 'Seçim hatası.')
    def phase(key):
        parts = {r['menu']: r for r in rows if r['phase'] == key + '_test'}
        check(set(parts) == set(NAMES) | {'all'}, 'Eksik menü.')
        for field in ['restaurants', 'completed_days', 'served', 'requested', 'lost', 'burned', 'washed']:
            check(sum(int(parts[k][field]) for k in NAMES) == int(parts['all'][field]), field)
        return parts
    before, best, last = map(phase, ['baseline','best','final'])
    for name in before:
        check(before[name]['requested'] == best[name]['requested'] == last[name]['requested'], name)
    days = sum(int(r['restaurants']) for r in train)
    lines = ['# Sanal restoran eğitimi', '',
             f"{rounds} turda {days} sanal gün oynandı. Her turda 20 menü denendi. "
             f"Model seçimi 100 ayrı günle yapıldı. Tabloda seçim sırasında kullanılmayan {best['all']['restaurants']} gün var.",
             '', 'Sürüm | Eksiksiz gün | Servis edilen porsiyon | Servis edilenlerin ortalama bekleme süresi | Yanan porsiyon',
             '---|---:|---:|---:|---:', 'Başlangıç | ' + summary(before['all']),
             'Seçilen (' + run['best_round'] + '. tur) | ' + summary(best['all']),
             'Son tur | ' + summary(last['all']), '',
             f"Aşçının servis tezgâhı seçimi için {run['cook_samples']}, garsonun ikinci masadan sipariş alma zamanı için "
             f"{run['waiter_samples']}, bulaşık makinesinin başlatılması için {run['washer_samples']} örnek işlendi.",
             '', 'Menü | Önceki servis oranı | Seçilen servis oranı | Önceki eksiksiz gün | Seçilen eksiksiz gün',
             '---|---:|---:|---:|---:']
    for name, title in NAMES.items():
        a, b = before[name], best[name]
        lines.append(f"{title} | %{rate(a):.1f} | %{rate(b):.1f} | {a['completed_days']}/{a['restaurants']} | {b['completed_days']}/{b['restaurants']}")
    lines += ['', 'Eksiksiz gün, tüm porsiyonların süre dolmadan verildiği senaryodur. Bir masa kaybedilince kalan siparişlerin sonuçları da ölçülür. '
              'Hazırlık süreleri ve mesafeler yaklaşık değerlerdir. Çarpışmalar, tam tarif adımları, alışveriş ve kart seçimleri simüle edilmez. '
              'Sonuçlar PlateUp içinde ölçülmedi. Oyunun kayıtları ve aktif modelleri değiştirilmedi.']
    (folder / 'Ozet.md').write_text('\n'.join(lines) + '\n', encoding='utf8')
    print('\n'.join(lines[4:9]))


if __name__ == '__main__':
    main(pathlib.Path(sys.argv[1]))
