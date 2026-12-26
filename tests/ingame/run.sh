#!/bin/sh
# Watches a group on a real server. Usage: VINTAGE_STORY=<server folder> tests/ingame/run.sh [seed] [port]   (FOLK_MINUTES, FOLK_HOUR, FOLK_DAY)
set -e
here=$(cd "$(dirname "$0")" && pwd); root=$here/../..; seed=${1:-4242}; port=${2:-42499}
if [ -z "$NOBUILD" ]; then for p in "$root/src" "$here"; do dotnet build "$p" -c Release -v q --nologo > /tmp/hf-build.log || { grep error /tmp/hf-build.log | sort -u; exit 1; }; done; fi
data=$(mktemp -d); mkdir -p "$data/Mods/hearthfolk" "$data/Mods/hearthfolktest"
cp -r "$root/modinfo.json" "$root/assets" "$root/src/bin/Release/Hearthfolk.dll" "$data/Mods/hearthfolk/"; cp "$here/modinfo.json" "$here/bin/Release/HearthfolkTest.dll" "$data/Mods/hearthfolktest/"
(cd "$VINTAGE_STORY" && dotnet VintagestoryServer.dll --dataPath "$data" --genconfig > /dev/null 2>&1 < /dev/null || true)
python3 - "$data/serverconfig.json" "$seed" "$port" <<'PY'
import json, sys
c = json.load(open(sys.argv[1])); c.update(AdvertiseServer=False, VerifyPlayerAuth=False, PassTimeWhenEmpty=True, Port=int(sys.argv[3])); c["WorldConfig"].update(Seed=sys.argv[2], MapSizeY=256)
json.dump(c, open(sys.argv[1], "w"))
PY
cd "$VINTAGE_STORY" && timeout "${LIMIT:-280}" dotnet VintagestoryServer.dll --dataPath "$data" --addModPath "$data/Mods" > "$data/out.txt" 2>&1 < /dev/null || true
grep -h "\[folk\]\|\[hearthfolk\]" "$data"/Logs/server-main.* | sed 's/^[0-9.]* //; s/\[Server Notification\] //'
echo "--- errors"; grep -hi "error\|exception\|fatal\|hearthfolk.*warn\|warn.*hearthfolk\|   at Hearthfolk" "$data"/Logs/server-*.* "$data/out.txt" | sort | uniq -c | sort -rn | head -25
