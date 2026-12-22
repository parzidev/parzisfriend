#!/bin/bash
# Run in an isolated directory. A model directory is always read-only input.
set -euo pipefail
cd "$(dirname "$0")/../.."
root="$PWD"
bottle="${CROSSOVER_BOTTLE_NAME:-Steam}"
wine="${CROSSOVER_WINE:-$HOME/Applications/CrossOver 2.app/Contents/SharedSupport/CrossOver/bin/wine}"
csc="${CSC:-$root/../../work/chefbot/compiler/tasks/net472/csc.exe}"
default_data="$HOME/Library/Application Support/CrossOver/Bottles/$bottle/drive_c/users/crossover/AppData/LocalLow/It's Happening/PlateUp"
data="${PLATEUP_USERDIR:-$default_data}"
source_dir="${1:-$data/ChefBot}"
rounds="${2:-30}"
seed="${3:-$(( ( RANDOM * 32768 + RANDOM ) % 5000000 * 20 ))}"
workers="${4:-4}"
dest="${SIM_OUTPUT:-$root/../Simulasyon}"
[[ -x "$wine" && -f "$csc" ]] || { echo 'CrossOver veya C# derleyicisi bulunamadı.' >&2; exit 1; }
umask 077
mkdir -p "$dest"
dest="$(cd "$dest" && pwd -P)"
run="$(mktemp -d "$dest/$(date +%Y%m%d-%H%M%S)-XXXXXX")"
# Only a completed, verified simulation can be resumed. Explicit inputs take priority.
if [[ $# -eq 0 && -f "$dest/last-run" ]]; then
    previous="$(cat "$dest/last-run")"
    [[ "$previous" =~ ^[0-9]{8}-[0-9]{6}-[a-zA-Z0-9]{6}$ && -s "$dest/$previous/results/Ozet.md" ]] || exit 2
    source_dir="$dest/$previous/results/best"
fi
mkdir "$run/input"
echo "$source_dir" > "$run/parent.txt"
for name in rookie-cook-v1 order-window-v2 washer-batches-v1; do
    cp "$source_dir/$name.bin" "$run/input/"
done
winpath() { printf 'Z:%s' "${1//\//\\}"; }
echo "Çalışma klasörü $run"
"$wine" --bottle "$bottle" "$(winpath "$csc")" /nologo /langversion:9 /optimize+ /deterministic /target:exe \
    "/out:$(winpath "$run/Trainer.exe")" TrainingNet.cs PlatePolicy.cs WasherBatchPolicy.cs \
    CookPolicy.cs MealTimingPolicy.cs OrderWindowPolicy.cs 'tests\simulation\Menu.cs' \
    'tests\simulation\Restaurant.cs' 'tests\simulation\Trainer.cs'
"$wine" --bottle "$bottle" "$(winpath "$run/Trainer.exe")" "$(winpath "$run/input")" \
    "$(winpath "$run/results")" "$rounds" "$seed" "$workers" | tee "$run/train.log"
test -s "$run/results/run.csv"
python3 tests/simulation/report.py "$run/results"
if [[ $# -eq 0 ]]; then
    basename "$run" > "$run/next"
    mv "$run/next" "$dest/last-run"
fi
echo "Eğitim bitti. Oyun dosyaları değişmedi."
