#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/../../.."
root="$PWD"
rounds="${1:-2}"
seed="${2:-16122026}"
workers="${3:-4}"
wine="${CROSSOVER_WINE:-$HOME/Applications/CrossOver 2.app/Contents/SharedSupport/CrossOver/bin/wine}"
bottle="${CROSSOVER_BOTTLE_NAME:-Steam}"
csc="${CSC:-$root/../../work/chefbot/compiler/tasks/net472/csc.exe}"
input="${CAMPAIGN_INPUT:-$root/../Simulasyon/20261221-183218-Kt9kue/results/best}"
mkdir -p "$root/../Kampanya"
if [[ -n "${4:-}" ]]; then run="$4"; mkdir -p "$run"; else run="$(mktemp -d "$root/../Kampanya/$(date +%Y%m%d-%H%M%S)-XXXXXX")"; fi
run="$(cd "$run" && pwd -P)"
winpath() { printf 'Z:%s' "${1//\//\\}"; }
echo "Çalışma: $run"
# Refuse continuation after source or baseline model changes.
verify_manifest() {
python3 - "$root" "$input" "$run" <<'MANIFEST'
import glob, hashlib, json, os, sys, shutil
root, source, run = sys.argv[1:]
files = ['TrainingNet.cs', 'PlatePolicy.cs', 'WasherBatchPolicy.cs', 'CookPolicy.cs',
         'MealTimingPolicy.cs', 'OrderWindowPolicy.cs', 'tests/simulation/Menu.cs',
         'tests/simulation/Restaurant.cs', 'tests/simulation/Trainer.cs']
files += [os.path.relpath(p, root) for p in glob.glob(root+'/tests/simulation/campaign/*.cs')]
manifest = {p: hashlib.sha256(open(os.path.join(root,p),'rb').read()).hexdigest() for p in sorted(files)}
for name in ['rookie-cook-v1.bin','order-window-v2.bin','washer-batches-v1.bin']:
    manifest['input/'+name] = hashlib.sha256(open(os.path.join(source,name),'rb').read()).hexdigest()
path = os.path.join(run,'source-manifest.json')
if os.path.exists(path):
    if json.load(open(path)) != manifest:
        sys.exit('Kaynak veya başlangıç modelleri değişti. Yeni çalışma klasörü kullanın.')
elif os.path.exists(os.path.join(run,'results')):
    sys.exit('Bu eski çalışmada kaynak doğrulama kaydı yok. Yeni çalışma klasörü kullanın.')
else:
    for rel in manifest:
        src = os.path.join(source,rel[6:]) if rel.startswith('input/') else os.path.join(root,rel)
        dest = os.path.join(run,'source',rel)
        os.makedirs(os.path.dirname(dest),exist_ok=True)
        shutil.copyfile(src,dest)
    shutil.copyfile(os.path.join(root,'tests/simulation/campaign/run.command'),os.path.join(run,'source','tests/simulation/campaign/run.command'))
    with open(path,'x') as f: json.dump(manifest,f,sort_keys=True,indent=2)
MANIFEST
}
verify_manifest
"$wine" --bottle "$bottle" "$(winpath "$csc")" /nologo /langversion:9 /optimize+ /deterministic /target:exe /main:ChefBot.CampaignRunner "/out:$(winpath "$run/CampaignRunner.exe")" TrainingNet.cs PlatePolicy.cs WasherBatchPolicy.cs CookPolicy.cs MealTimingPolicy.cs OrderWindowPolicy.cs tests/simulation/Menu.cs tests/simulation/Restaurant.cs tests/simulation/Trainer.cs tests/simulation/campaign/*.cs
verify_manifest
"$wine" --bottle "$bottle" "$(winpath "$run/CampaignRunner.exe")" "$(winpath "$input")" "$(winpath "$run/results")" "$rounds" "$seed" "$workers" "${CAMPAIGN_VALIDATION_TRIALS:-2}" "${CAMPAIGN_TEST_TRIALS:-4}" | tee -a "$run/train.log"
echo "Devam: $root/tests/simulation/campaign/run.command $rounds $seed $workers '$run'"
