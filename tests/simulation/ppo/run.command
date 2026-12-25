#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/../../.."
root="$PWD"
rounds="${1:-30}"
seed="${2:-16122026}"
workers="${3:-4}"
wine="${CROSSOVER_WINE:-$HOME/Applications/CrossOver 2.app/Contents/SharedSupport/CrossOver/bin/wine}"
bottle="${CROSSOVER_BOTTLE_NAME:-Steam}"
csc="${CSC:-$root/../../work/chefbot/compiler/tasks/net472/csc.exe}"
input="${PPO_INPUT:-$root/../../work/ppo15/before}"
if [[ -n "${4:-}" ]]; then run="$4"; mkdir -p "$run"; else run="$(mktemp -d "$root/../../work/ppo15/run-XXXXXX")"; fi
run="$(cd "$run" && pwd -P)"
winpath() { printf 'Z:%s' "${1//\//\\}"; }
python3 - "$root" "$input" "$run" <<'PY'
import glob, hashlib, json, os, shutil, sys
root, source, run = sys.argv[1:]
if os.path.exists(run+'/source-manifest.json') or os.path.exists(run+'/results'):
    sys.exit('Use a new run folder')
files=['PpoPolicy.cs','TrainingNet.cs','PlatePolicy.cs','WasherBatchPolicy.cs','CookPolicy.cs','MealTimingPolicy.cs','OrderWindowPolicy.cs','tests/simulation/Menu.cs','tests/simulation/Restaurant.cs','tests/simulation/Trainer.cs']
files += [os.path.relpath(p,root) for p in glob.glob(root+'/tests/simulation/campaign/*.cs')+glob.glob(root+'/tests/simulation/ppo/*')]
manifest={}
for rel in files:
    p=os.path.join(root,rel); dest=os.path.join(run,'source',rel)
    os.makedirs(os.path.dirname(dest),exist_ok=True); shutil.copyfile(p,dest)
    manifest[rel]=hashlib.sha256(open(p,'rb').read()).hexdigest()
for p in glob.glob(source+'/*.bin'):
    dest=os.path.join(run,'baseline',os.path.basename(p));os.makedirs(os.path.dirname(dest),exist_ok=True);shutil.copyfile(p,dest)
    manifest['baseline/'+os.path.basename(p)]=hashlib.sha256(open(p,'rb').read()).hexdigest()
with open(run+'/source-manifest.json','x') as f:json.dump(manifest,f,sort_keys=True,indent=2)
PY
"$wine" --bottle "$bottle" "$(winpath "$csc")" /nologo /langversion:9 /optimize+ /deterministic /target:exe /main:ChefBot.PpoRunner "/out:$(winpath "$run/PpoRunner.exe")" PpoPolicy.cs TrainingNet.cs PlatePolicy.cs WasherBatchPolicy.cs CookPolicy.cs MealTimingPolicy.cs OrderWindowPolicy.cs tests/simulation/Menu.cs tests/simulation/Restaurant.cs tests/simulation/Trainer.cs tests/simulation/campaign/*.cs tests/simulation/ppo/*.cs
"$wine" --bottle "$bottle" "$(winpath "$run/PpoRunner.exe")" "$(winpath "$run/baseline")" "$(winpath "$run/results")" "$rounds" "$seed" "$workers" "${PPO_EPISODES:-4}" "${PPO_EVALUATION_TRIALS:-4}" "${PPO_MODE:-steak}" | tee "$run/train.log"
echo "Sonuç: $run/results"
