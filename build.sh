#!/usr/bin/env bash
# Builds GameData/KSPDashboard with the Mono C# compiler:
#
#   Plugins/KSPDashboard.dll   the loader, the only DLL KSP loads itself
#   PluginData/Core.bin        everything else; the loader reloads it when it
#                              changes, so a build takes effect in the running game
#   Web -> ../../web           link, so panel edits only need a browser reload
#
# The loader is only rewritten when its source changed; a changed loader needs a
# game restart.
#
#   KSP_MANAGED  the game's KSP_Data/Managed folder. Everything is compiled against
#                the game's own mscorlib/System DLLs, not the system Mono ones, so
#                that an API the game lacks is a compile error instead of a
#                MissingMethodException in flight.
#   references/  every DLL from <KSP>/GameData/MechJeb2/Plugins.
set -o errexit -o nounset -o pipefail

root="$(cd "$(dirname "$0")" && pwd)"
steam="$HOME/.local/share/Steam/steamapps/common"
managed="${KSP_MANAGED:-$steam/Kerbal Space Program/KSP_Data/Managed}"
out="$root/GameData/KSPDashboard"

refs=()
for name in mscorlib System System.Core Assembly-CSharp Assembly-CSharp-firstpass \
            UnityEngine UnityEngine.CoreModule UnityEngine.UI \
            UnityEngine.ImageConversionModule; do
  [ -f "$managed/$name.dll" ] || { echo "Missing $managed/$name.dll" >&2; exit 1; }
  refs+=("-r:$managed/$name.dll")
done

[ -f "$root/references/MechJeb2.dll" ] || {
  echo "Missing references/MechJeb2.dll (copy the MechJeb2/Plugins DLLs there)" >&2
  exit 1
}
mj_refs=()
for dll in "$root"/references/*.dll; do mj_refs+=("-r:$dll"); done

mkdir -p "$out/Plugins" "$out/PluginData"
tmp="$(mktemp -d "${TMPDIR:-/tmp}/kspdash.XXXXXX")"
trap 'rm -rf "$tmp"' EXIT

compile() { # <output file> <sources...>
  local target="$1"; shift
  mcs -nostdlib -noconfig -target:library -optimize+ -debug- -nowarn:1591 \
      "${refs[@]}" "${mj_refs[@]}" -define:MECHJEB -out:"$target" "$@"
}

# Files are compiled elsewhere and then renamed into place: the running game keeps
# its copy of the old file, and the loader never sees a half-written one.
install_file() { # <built file> <destination>
  mv "$1" "$2.new"
  mv "$2.new" "$2"
}

loader="$out/Plugins/KSPDashboard.dll"
if [ ! -f "$loader" ] || [ -n "$(find "$root/src/loader" -newer "$loader" -print -quit)" ]
then
  compile "$tmp/loader.dll" "$root"/src/loader/*.cs
  install_file "$tmp/loader.dll" "$loader"
  echo "Built loader: RESTART KSP for this build to take effect"
fi

# The game's Mono returns the already loaded copy when asked to load an assembly
# with a name it knows, even from new bytes. So every build gets its own assembly
# name (taken from the file name it is compiled to).
core="$tmp/KSPDashboard.Core.$(date +%Y%m%d%H%M%S).dll"
compile "$core" "$root"/src/core/*.cs
install_file "$core" "$out/PluginData/Core.bin"

if [ ! -L "$out/Web" ]; then
  rm -rf "$out/Web"
  ln -s ../../web "$out/Web"
fi

echo "Built core: a running game reloads it within a second or two"
