#!/usr/bin/env bash
# Build a mod in Release and zip it for release (Nexus Mods, GitHub):
#   scripts/package.sh speed_load
# The zip unpacks into the game folder: BepInEx/plugins/<AssemblyName>/<AssemblyName>.dll
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
mod="${1:?usage: $0 <mod folder under mods/>}"
proj=$(ls "$root/mods/$mod"/*.csproj)
name=$(sed -n 's#.*<AssemblyName>\(.*\)</AssemblyName>.*#\1#p' "$proj")
version=$(sed -n 's#.*<Version>\(.*\)</Version>.*#\1#p' "$proj")

dotnet build "$proj" -c Release --nologo -v q
dll="$root/mods/$mod/bin/Release/netstandard2.1/$name.dll"

stage=$(mktemp -d)
trap 'rm -rf "$stage"' EXIT
mkdir -p "$stage/BepInEx/plugins/$name"
cp "$dll" "$stage/BepInEx/plugins/$name/"

mkdir -p "$root/dist"
zip="$root/dist/$name-$version.zip"
rm -f "$zip"
(cd "$stage" && zip -qr "$zip" BepInEx)
echo "$zip"
unzip -l "$zip"
