#!/bin/sh
# Gives the mod another id and name everywhere at once. Do this before anyone keeps a world: saved people are stored under the id.
# Usage: tools/rename.sh <new id, lower case letters and digits> <NewName, letters and digits> ["Name players see"]
set -e
cd "$(dirname "$0")/.."
id=$1; name=$2; shown=${3:-$2}
case "$id" in ''|*[!a-z0-9]*) echo "the id may only hold a-z and 0-9"; exit 1;; esac
case "$name" in ''|*[!A-Za-z0-9]*) echo "the name may only hold letters and digits"; exit 1;; esac
oldid=$(sed -n 's/.*"modid": "\([^"]*\)".*/\1/p' modinfo.json); oldname=$(basename src/*.csproj .csproj)
sed -i "s|\"name\": \"[^\"]*\"|\"name\": \"$shown\"|" modinfo.json
grep -rlE "$oldid|$oldname" --include='*.cs' --include='*.json' --include='*.csproj' --include='*.sh' --include='README.md' --include='.gitignore' . | grep -v '/tools/' | grep -vE '/(bin|obj)/' | while read -r f; do sed -i "s/$oldname/$name/g; s/$oldid/$id/g" "$f"; done
sed -i "s|\"name\": \"$name\"|\"name\": \"$shown\"|" modinfo.json
[ "$oldid" = "$id" ] || mv "assets/$oldid" "assets/$id"
[ "$oldname" = "$name" ] || { mv "src/$oldname.csproj" "src/$name.csproj"; mv "src/${oldname}System.cs" "src/${name}System.cs"; }
echo "$oldid is now $id"
