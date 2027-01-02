#!/bin/sh
# Builds the mod into build/<id>_<version>.zip. Needs VINTAGE_STORY and python3.
set -e
cd "$(dirname "$0")/.."
dotnet build src -c Release -v q --nologo
python3 - <<'PY'
import json, os, zipfile
m = json.load(open("modinfo.json")); os.makedirs("build", exist_ok=True); out = f"build/{m['modid']}_{m['version']}.zip"
dll = next(f for f in os.listdir("src/bin/Release") if f.endswith(".dll") and not f.startswith("Vintagestory"))
with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED) as z:
    z.write("modinfo.json"); z.write("src/bin/Release/" + dll, dll)
    for d, _, fs in os.walk("assets"):
        for f in fs: z.write(os.path.join(d, f))
print(out)
PY
