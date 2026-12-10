#!/usr/bin/env bash
# Builds GameData/KerK with the Mono C# compiler:
#
#   Plugins/KerK.dll           the loader, the only DLL KSP loads itself
#   PluginData/Core.bin        everything else; the loader reloads it when it
#                              changes, so a build takes effect in the running game
#   PluginData/MechJeb.bin     the part that uses MechJeb; the core loads it only
#                              when the game has MechJeb
#   Web -> ../../web           link, so panel edits only need a browser reload
#   KerK.version               the version file KSP-AVC and CKAN read
#
# The loader is only rewritten when its source changed; a changed loader needs a
# game restart.
#
#   ./build.sh           build in place, for the game installed on this computer
#   ./build.sh package   build, then make dist/KerK-<version>.zip for a release
#
#   VERSION      the release version (MAJOR.MINOR.PATCH), compiled into the core.
#   KSP_MANAGED  the game's KSP_Data/Managed folder. Everything is compiled against
#                the game's own mscorlib/System DLLs, not the system Mono ones, so
#                that an API the game lacks is a compile error instead of a
#                MissingMethodException in flight.
#   KSP_BCL      where to take mscorlib/System from when KSP_MANAGED lacks them
#                (the stripped reference DLLs used on GitHub may).
#   MECHJEB_PLUGINS  every DLL from <KSP>/GameData/MechJeb2/Plugins; by default
#                the copies in references/.
set -o errexit -o nounset -o pipefail

mode="${1:-build}"
case "$mode" in build|package) ;; *) echo "Usage: $0 [package]" >&2; exit 2 ;; esac

root="$(cd "$(dirname "$0")" && pwd)"
steam="$HOME/.local/share/Steam/steamapps/common"
managed="${KSP_MANAGED:-$steam/Kerbal Space Program/KSP_Data/Managed}"
mechjeb="${MECHJEB_PLUGINS:-$root/references}"
out="$root/GameData/KerK"

version="$(tr -d '[:space:]' < "$root/VERSION")"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || {
  echo "VERSION must be MAJOR.MINOR.PATCH, not '$version'" >&2
  exit 1
}

refs=()
for name in mscorlib System System.Core Assembly-CSharp Assembly-CSharp-firstpass \
            UnityEngine UnityEngine.CoreModule UnityEngine.UI \
            UnityEngine.ImageConversionModule UnityEngine.IMGUIModule \
            UnityEngine.AnimationModule; do
  if [ -f "$managed/$name.dll" ]; then
    refs+=("-r:$managed/$name.dll")
  elif [ -n "${KSP_BCL:-}" ] && [ -f "$KSP_BCL/$name.dll" ]; then
    refs+=("-r:$KSP_BCL/$name.dll")
  else
    echo "Missing $managed/$name.dll" >&2
    exit 1
  fi
done

[ -f "$mechjeb/MechJeb2.dll" ] || {
  echo "Missing $mechjeb/MechJeb2.dll (copy the MechJeb2/Plugins DLLs there)" >&2
  exit 1
}
mj_refs=()
for dll in "$mechjeb"/*.dll; do mj_refs+=("-r:$dll"); done

mkdir -p "$out/Plugins" "$out/PluginData"
tmp="$(mktemp -d "${TMPDIR:-/tmp}/kerk.XXXXXX")"
trap 'rm -rf "$tmp"' EXIT

compile() { # <output file> <sources and extra options...>
  local target="$1"; shift
  mcs -nostdlib -noconfig -target:library -optimize+ -debug- -nowarn:1591 \
      "${refs[@]}" -out:"$target" "$@"
}

# Files are compiled elsewhere and then renamed into place: the running game keeps
# its copy of the old file, and the loader never sees a half-written one.
install_file() { # <built file> <destination>
  mv "$1" "$2.new"
  mv "$2.new" "$2"
}

loader="$out/Plugins/KerK.dll"
if [ ! -f "$loader" ] || [ -n "$(find "$root/src/loader" -newer "$loader" -print -quit)" ]
then
  compile "$tmp/loader.dll" "$root"/src/loader/*.cs
  install_file "$tmp/loader.dll" "$loader"
  echo "Built loader: RESTART KSP for this build to take effect"
fi

printf 'namespace KerK { static class Release { public const string Version = "%s"; } }\n' \
  "$version" > "$tmp/Release.cs"

# The game's Mono returns the already loaded copy when asked to load an assembly
# with a name it knows, even from new bytes. So every build gets its own assembly
# name (taken from the file name it is compiled to).
stamp="$(date +%Y%m%d%H%M%S)"
core="$tmp/KerK.Core.$stamp.dll"
compile "$core" "$root"/src/core/*.cs "$tmp/Release.cs"

# The MechJeb part is compiled against this build of the core and against MechJeb.
# It is put in place first: the loader watches Core.bin, and the new core must
# find the part that was built for it.
mj_part="$tmp/KerK.MechJeb.$stamp.dll"
compile "$mj_part" "$root"/src/mechjeb/*.cs "-r:$core" "${mj_refs[@]}"
install_file "$mj_part" "$out/PluginData/MechJeb.bin"
install_file "$core" "$out/PluginData/Core.bin"

IFS=. read -r major minor patch <<< "$version"
releases="https://github.com/subsite/KerK/releases"
printf '%s\n' \
  '{' \
  '  "NAME": "Kerbal Kneeboard",' \
  "  \"URL\": \"$releases/latest/download/KerK.version\"," \
  "  \"DOWNLOAD\": \"$releases\"," \
  '  "GITHUB": { "USERNAME": "subsite", "REPOSITORY": "KerK" },' \
  "  \"VERSION\": { \"MAJOR\": $major, \"MINOR\": $minor, \"PATCH\": $patch }," \
  '  "KSP_VERSION_MIN": { "MAJOR": 1, "MINOR": 12, "PATCH": 0 },' \
  '  "KSP_VERSION_MAX": { "MAJOR": 1, "MINOR": 12, "PATCH": 99 }' \
  '}' > "$tmp/KerK.version"
install_file "$tmp/KerK.version" "$out/KerK.version"

if [ ! -L "$out/Web" ]; then
  rm -rf "$out/Web"
  ln -s ../../web "$out/Web"
fi

echo "Built core $version: a running game reloads it within a second or two"

if [ "$mode" = package ]; then
  # A release holds real copies of the panel's files, not the link.
  stage="$tmp/stage/GameData/KerK"
  mkdir -p "$stage" "$root/dist"
  cp -r "$out/Plugins" "$out/PluginData" "$out/KerK.version" "$stage/"
  cp -rL "$root/web" "$stage/Web"
  cp "$root/LICENSE" "$root/README.md" "$stage/"
  zip_file="$root/dist/KerK-$version.zip"
  rm -f "$zip_file"
  (cd "$tmp/stage" && zip -q -r "$zip_file" GameData)
  cp "$out/KerK.version" "$root/dist/KerK.version"
  echo "Packaged $zip_file"
fi
