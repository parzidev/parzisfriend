#!/bin/bash
# Modu derler, oyuna kurar, PlateUp'ı açar ve eğitimi izler. Terminal kapanırsa eğitim de durur.
#   egitim.sh            biftek kampanyası (özel eğitim kopyası, 15. güne kadar)
#   egitim.sh otomatik [yuva]  kayıt yuvanın (1-5) kopyasını kendi oynar, asıl kayda dokunmaz
#   egitim.sh serbest    oyunu açar, senin başlattığın restoranı izler (her menü)
#   egitim.sh izle       zaten açık olan oyunu izler; derlemez, bir şey değiştirmez
#   egitim.sh dur        çalışan eğitimi durdurur
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd -P)"
bottle="${CROSSOVER_BOTTLE:-$HOME/Library/Application Support/CrossOver/Bottles/Steam}"
export USERDIR="$bottle/drive_c/users/crossover/AppData/LocalLow/It's Happening/PlateUp"
export GAME="$bottle/drive_c/Program Files (x86)/Steam/steamapps/common/PlateUp/PlateUp"
export WINE="${CROSSOVER_WINE:-$HOME/Applications/CrossOver 2.app/Contents/SharedSupport/CrossOver/bin/wine}"
export CSC="${CSC:-$root/../../work/chefbot/compiler/tasks/net472/csc.exe}"
export OUT="$root/bin/live" MODE="${1:-kampanya}"
mkdir -p "$OUT"
if [ "$MODE" = dur ]; then echo stop > "$USERDIR/ChefBot/real-days/stop"; echo 'Durdurma istendi.'; exit; fi
export SLOT="${2:-}"
case "$MODE" in kampanya|serbest|otomatik|izle) ;; *) sed -n 2,8p "$0"; exit 2;; esac
if [ "$MODE" != izle ]; then
if ps -Ao comm | grep -qiE 'PlateUp[.]exe *$'; then echo 'PlateUp açık. Kapatmanı bekliyorum, sonra kendim devam edeceğim.'; fi
while ps -Ao comm | grep -qiE 'PlateUp[.]exe *$'; do sleep 2; done
# İki kopya aynı adı taşıdığı için oyun ikisini birden düzgün yükleyemiyor.
shop="$GAME/../../../workshop/content/1599600/3857596999"
if [ -d "$shop" ] && [ -n "$(find "$shop" -name '*.dll' -print -quit)" ]; then
  echo 'Atölyedeki parzisfriend hâlâ yüklü. Steam > PlateUp > Atölye > parzisfriend > Abonelikten çık. Bekliyorum.'
  while [ -d "$shop" ] && [ -n "$(find "$shop" -name '*.dll' -print -quit)" ]; do sleep 3; done
fi
echo 'Derleniyor...'
CSC="$(cd "$(dirname "$CSC")" && pwd -P)/csc.exe" bash "$root/build-crossover.sh" > "$OUT/derleme.log" 2>&1 || { grep -m 20 error "$OUT/derleme.log" || tail -20 "$OUT/derleme.log"; exit 1; }
mod="$GAME/Mods/parzisfriend"; mkdir -p "$mod"
cp "$root/bin/Release/parzisfriend.dll" "$mod/parzisfriend.dll.new"
mv "$mod/parzisfriend.dll.new" "$mod/parzisfriend.dll"
echo 'Kuruldu, oyun açılıyor.'
fi
exec /usr/bin/python3 -u - <<'PY'
import gzip, os, re, secrets, shutil, signal, subprocess, time
from pathlib import Path
user, out = Path(os.environ['USERDIR']), Path(os.environ['OUT'])
data, log = user/'ChefBot', user/'Player.log'
runs = data/'real-days'; lease, manifest, stop = runs/'session.lease', runs/'start.once', runs/'stop'
mode = os.environ['MODE']; campaign = mode in ('kampanya', 'otomatik'); watch = mode == 'izle'; world = 'late.world'; token = secrets.token_hex(16); over = False
def quit(*_):
    global over; over = True
for s in (signal.SIGINT, signal.SIGTERM, signal.SIGHUP): signal.signal(s, quit)
def write(path, text):
    tmp = path.with_name(path.name + '.tmp'); tmp.write_text(text); os.replace(tmp, path)
def game():
    for line in subprocess.check_output(['ps', '-Ao', 'pid=,comm='], text=True).splitlines():
        if re.search(r'plateup\.exe\s*$', line, re.I): return int(line.split()[0])
def gone():
    # Wine süreç adını kısa süre değiştirebiliyor; tek bir boş bakış oyunun kapandığını göstermez.
    for _ in range(8):
        if over or game(): return over
        time.sleep(1)
    return True
runs.mkdir(parents=True, exist_ok=True)
if mode == 'otomatik':
    slots = [os.environ['SLOT']] if os.environ['SLOT'] else [p.name for p in (user/'Full').iterdir() if p.is_dir()]
    saves = [p for n in slots for p in (user/'Full'/n).glob('*.plateupsave')]
    if not saves: raise SystemExit('Bu yuvada kayıt yok. Oyunda bir restoran başlatıp hazırlık aşamasında çık.')
    save = max(saves, key=lambda p: int(p.stem)); world = 'yuva' + save.parent.name + '.world'
    print('Kullanılan kayıt: yuva', save.parent.name, time.strftime('%d.%m.%Y %H:%M', time.localtime(int(save.stem))))
    # Aynı yuva daha önce başladıysa kaldığı günden sürer.
    if not (runs/world).is_file():
        raw = save.read_bytes(); (runs/world).write_bytes(gzip.decompress(raw) if raw[:2] == b'\x1f\x8b' else raw)
    net = runs/('ppo15-' + world[:-6] + '.bin')
    if not net.is_file(): shutil.copyfile(runs/'ppo15.bin', net)
if campaign and not ((runs/world).is_file() and (runs/'ppo15.bin').is_file()):
    raise SystemExit('Eğitim kopyası yok (late.world / ppo15.bin). "egitim.sh serbest" ile devam edebilirsin.')
if watch and not game(): print('PlateUp bekleniyor, oyunu açabilirsin.')
if not watch:
    for f in (stop, manifest, lease): f.unlink(missing_ok=True)
launched = 0 if watch else time.time()
# Oyun açılırken lease'i görürse odak dışında da çalışır.
if campaign: write(lease, token + '\n' + str(int(time.time())) + '\n')
if not watch: subprocess.Popen([os.environ['WINE'], '--bottle', 'Steam', r'C:\Program Files (x86)\Steam\steam.exe', '-applaunch', '1599600'], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
try:
    while not over and not game():
        if not watch and time.time() - launched > 240: raise SystemExit('Oyun 4 dakikada açılmadı. Steam bir onay bekliyor olabilir.')
        if campaign: write(lease, token + '\n' + str(int(time.time())) + '\n')
        time.sleep(1)
    if campaign:
        write(lease, token + '\n' + str(int(time.time())) + '\n')
        write(manifest, 'session:' + token + '\nuntil-day15\n' + world + '\n')
    keep = re.compile(r'LIVE |JOB |WASH |xception|cookbook written|no recipe plan|order build failed|process produced|no valid merge')
    pos = 0; copied = 0
    with (out/'egitim.log').open('a', buffering=1) as f:
        f.write('--- ' + time.strftime('%Y-%m-%d %H:%M:%S') + ' ' + os.environ['MODE'] + '\n')
        while not gone():
            if campaign: write(lease, token + '\n' + str(int(time.time())) + '\n')
            if log.exists() and log.stat().st_mtime > launched:
                with log.open('rb') as src:
                    if log.stat().st_size < pos: pos = 0
                    src.seek(pos); chunk = src.read(); end = chunk.rfind(b'\n') + 1; pos += end
                for line in chunk[:end].decode(errors='replace').splitlines():
                    if not keep.search(line): continue
                    line = line.split('[parzisfriend] ')[-1][:300]; f.write(time.strftime('%H:%M:%S ') + line + '\n')
                    if 'LIVE ' in line or 'JOB day' in line or 'JOB policy' in line or 'xception' in line: print(line)
                    if campaign and 'LIVE stop ' in line: over = True
            if time.time() - copied > 30:
                copied = time.time()
                shutil.copyfile(log, out/'Player.log')
                mods = [str(x.relative_to(x.parents[2])) + ' ' + str(x.stat().st_size) + ' ' + time.strftime('%d.%m %H:%M', time.localtime(x.stat().st_mtime)) for x in Path(os.environ['GAME'], 'Mods').glob('*/*.dll')]
                (out/'mods.txt').write_text('\n'.join(mods) + '\n')
                for name in ('cookbook.txt', 'gamedata.txt', 'kitchen.txt', 'kitchen-prev-1.txt', 'kitchen-prev-2.txt', 'day-summary.txt', 'real-outcomes.tsv'):
                    if (data/name).is_file(): shutil.copyfile(data/name, out/name)
            time.sleep(1)
finally:
    if lease.exists() and lease.read_text().startswith(token): lease.unlink()
    if not watch: manifest.unlink(missing_ok=True)
    print('İzleme bitti. Kayıt:', out/'egitim.log')
PY
