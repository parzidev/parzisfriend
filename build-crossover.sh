#!/bin/bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")" && pwd)"
CSC="${CSC:?Set CSC to the extracted Roslyn 4.8.0 csc.exe path}"
BOTTLE="${CROSSOVER_BOTTLE:-$HOME/Library/Application Support/CrossOver/Bottles/Steam}"
MANAGED="${PLATEUP_MANAGED:-$BOTTLE/drive_c/Program Files (x86)/Steam/steamapps/common/PlateUp/PlateUp/PlateUp_Data/Managed}"
CO="${CROSSOVER_APP:-}"
if [ -z "$CO" ]; then
  for candidate in "$HOME/Applications/CrossOver 2.app" "$HOME/Applications/CrossOver.app" /Applications/'CrossOver 2.app' /Applications/CrossOver.app; do
    if [ -d "$candidate" ]; then CO="$candidate"; break; fi
  done
fi
[ -f "$CSC" ] || { echo "Roslyn csc.exe not found: $CSC" >&2; exit 1; }
[ -d "$MANAGED" ] || { echo "PlateUp Managed directory not found: $MANAGED" >&2; exit 1; }
[ -n "$CO" ] || { echo 'CrossOver.app not found; set CROSSOVER_APP' >&2; exit 1; }
WINE="$CO/Contents/SharedSupport/CrossOver/bin/wine"
[ -x "$WINE" ] || { echo "CrossOver wine not found: $WINE" >&2; exit 1; }
mkdir -p "$ROOT/bin/Release"
RSP="$ROOT/bin/Release/compile.rsp"
export MANAGED ROOT RSP
python3 - <<'PYTHON'
import os
from pathlib import Path

managed = Path(os.environ["MANAGED"])
root = Path(os.environ["ROOT"])

def windows_path(path):
    return "Z:" + str(Path(path).resolve()).replace("/", "\\")

with open(os.environ["RSP"], "w", encoding="utf-8") as response:
    print('/nologo /nostdlib+ /langversion:9 /target:library /unsafe+ /optimize+ /deterministic /out:bin/Release/parzisfriend.dll /nowarn:0649,0169,0414,8981', file=response)
    seen = set()
    for pattern in ["mscorlib.dll", "System.dll", "System.Core.dll", "netstandard.dll", "Kitchen*.dll", "Controllers.dll", "Unity.*.dll", "UnityEngine*.dll", "MessagePack*.dll", "Utility.dll", "Huey.Game.dll", "Sirenix*.dll"]:
        for path in sorted(managed.glob(pattern)):
            if path in seen or path.name in ["Unity.InputSystem.ForUI.dll", "Unity.InputSystem.RebindingUI.dll", "Unity.Properties.UI.dll"]:
                continue
            seen.add(path)
            print('/reference:"' + windows_path(path) + '"', file=response)
    models = root / "models" / "steak-day13" / "ChefBot"
    if not (models / 'ppo15.bin').is_file():
        raise SystemExit("Missing Workshop seed resources")
    for path in sorted(models.glob("*.bin*")):
        if path.name != "order-window-v1.bin" and path.name.endswith((".bin", ".bin.outcomes", ".bin.exploration")):
            print('/resource:"' + windows_path(path) + '",ChefBot.Seed.' + path.name, file=response)
    for path in sorted((root / "models" / "workshop" / "menus").glob("*.bin")):
        print('/resource:"' + windows_path(path) + '",ChefBot.Seed.Menu.' + path.name, file=response)
    jobs = root / "models" / "jobs" / "jobs-v1.bin"
    for path in sorted(jobs.parent.glob("*.bin")):
        print('/resource:"' + windows_path(path) + '",ChefBot.Seed.' + path.name, file=response)
    for path in sorted(root.glob("*.cs")):
        print('"' + windows_path(path) + '"', file=response)
PYTHON
cd "$ROOT"
CSC_WIN="$(python3 -c 'import pathlib,sys; print("Z:" + str(pathlib.Path(sys.argv[1]).resolve()).replace("/", "\\"))' "$CSC")"
RSP_WIN="$(python3 -c 'import pathlib,sys; print("Z:" + str(pathlib.Path(sys.argv[1]).resolve()).replace("/", "\\"))' "$RSP")"
"$WINE" --bottle Steam "$CSC_WIN" /noconfig "@$RSP_WIN"
