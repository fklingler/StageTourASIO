#!/usr/bin/env bash
# Runs the tests on Linux with Wine: tests/run.sh [test name...]. See "Tests" in the README for what it needs.
set -euo pipefail
cd "$(dirname "$0")"
: "${FMOD_DLL:?a 64-bit Windows fmod.dll}" "${BEPINEX:?folder with the Windows BepInEx pack}" "${WIN_DOTNET:?folder with the Windows .NET 6 runtime}" "${MODSETTINGS:?checkout of StageTour-ModSettings}"
export BEPINEX MODSETTINGS DOTNET_CLI_TELEMETRY_OPTOUT=1
DOTNET="${DOTNET:-dotnet}"
WORK="$PWD/.work"
mkdir -p "$WORK/Game/G_Data/Plugins/x86_64" "$WORK/Game/BepInEx"
touch "$WORK/Game/G.exe"
cp "$FMOD_DLL" "$WORK/fmod.dll"

x86_64-w64-mingw32-gcc -w -O1 -shared FakeDriver.c -o "$WORK/driver.dll" -lwinmm -lole32 -static
x86_64-w64-mingw32-gcc -w -O1 -shared FakeStudio.c -o "$WORK/Game/G_Data/Plugins/x86_64/fmodstudio.dll" -static
build() { "$DOTNET" build -v quiet -nologo "$@" | grep -E "error|warn" | sort -u || true; }
build ../patcher -c Release
build ../ui -c Release
build ModSettings.csproj -o "$WORK/ms"
build Tests.csproj -o "$WORK/bin"

wine_run() { env -i HOME="$HOME" PATH="$PATH" WINEDEBUG=-all TEST_DIR="Z:${WORK//\//\\}" FMOD_VERSION="${FMOD_VERSION:-0x20022}" TEST_FAIL="${1:-}" timeout 150 wine "${@:2}" 2>/dev/null | tr -d '\r'; }
for n in 0 1; do
  name=$([ $n = 0 ] && echo "Voicemeeter Virtual ASIO" || echo "FLOW ASIO Driver"); id="{A000000$n-2222-3333-4444-555555555555}"
  wine_run "" reg add "HKLM\\SOFTWARE\\ASIO\\$name" /v CLSID /d "$id" /f >/dev/null
  wine_run "" reg add "HKLM\\SOFTWARE\\Classes\\CLSID\\$id\\InprocServer32" /ve /d "Z:${WORK//\//\\}\\driver.dll" /f >/dev/null
  wine_run "" reg add "HKLM\\SOFTWARE\\Classes\\CLSID\\$id\\InprocServer32" /v ThreadingModel /d Apartment /f >/dev/null
done

failed=0
run() { # name, TEST_FAIL
  rm -f "${WORK:?}"/{gone,stall,busy,fixed,nopanel}[01] "${WORK:?}"/{norate,inputs}
  local log="$WORK/$1${2:+-$2}.log"
  wine_run "${2:-}" "$WIN_DOTNET/dotnet.exe" "$WORK/bin/Tests.dll" "$1" > "$log" || true
  if grep -q "^PASSED" "$log"; then echo "passed  $1 ${2:-}"; else failed=1; echo "FAILED  $1 ${2:-}  ($log)"; grep "^  FAIL" "$log" | cut -c1-400 || true; fi
}
tests=("$@")
[ $# -gt 0 ] || mapfile -t tests < <(wine_run "" "$WIN_DOTNET/dotnet.exe" "$WORK/bin/Tests.dll")
for t in "${tests[@]}"; do
  if [ "$t" = StartFails ]; then for how in refuse nodrivers init initonce; do run StartFails $how; done; else run "$t"; fi
done
exit $failed
