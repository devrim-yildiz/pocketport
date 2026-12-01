#!/bin/bash
# Collects everything needed to diagnose a crash on the iPhone, into build/device-logs/:
#   apps.txt      installed apps matching the game (finds the bundle ID your signer used)
#   console.txt   the app's own output (Unity + IL2CPP + Steam) while launching it once
#   crashes/      the device's crash reports (.ips)
#   syslog.txt    the system log around the launch (dyld, sandbox, memory kills)
# Usage: scripts/device_logs.sh [--seconds N] [DEVICE-UDID] [search-word]   (iPhone unlocked, connected to this Mac)
#   --seconds N: how long to record while you play (default 45)
set -u
cd "$(dirname "$0")/.."
SECS=45
trap 'echo; echo "== stopped early: collecting logs"' INT
if [ "${1:-}" = "--seconds" ]; then SECS="$2"; shift 2; fi
DEV="${1:-}"
# No device given: the only paired iPhone/iPad, else stop with the list.
if [ -z "$DEV" ]; then
  DEV="$(python3 -c 'from pocketport import signing; d=signing.devices(); print(d[0]["id"] if len(d)==1 else "")')"
  [ -n "$DEV" ] || { echo "several or no devices paired: pass one (python3 -m pocketport doctor lists them)"; exit 2; }
fi; WORD="${2:-nscryption}"
OUT="build/device-logs/$(date +%Y%m%d-%H%M%S)"; mkdir -p "$OUT/crashes"
echo "== device $DEV -> $OUT"

xcrun devicectl device info apps --device "$DEV" > "$OUT/apps-all.txt" 2>&1
grep -i "$WORD\|recomp" "$OUT/apps-all.txt" > "$OUT/apps.txt"
cat "$OUT/apps.txt"
BID="$(cat build/last-bundle-id.txt 2>/dev/null || true)"
grep -q "${BID:-@@none@@}" "$OUT/apps-all.txt" || BID=""
[ -n "$BID" ] || BID="$(grep -i "$WORD" "$OUT/apps-all.txt" | grep -oE '[A-Za-z0-9_-]+(\.[A-Za-z0-9_-]+)+' | grep -v '^[0-9.]*$' | head -1)"
echo "== bundle id: ${BID:-NOT FOUND}"

# System log stream in the background (Mac side, from the device), 45 s
( xcrun devicectl device info syslog --device "$DEV" > "$OUT/syslog-raw.txt" 2>&1 & P=$!; sleep "$SECS"; kill $P 2>/dev/null ) &

if [ -n "${BID:-}" ]; then
  echo "== launching with console attached ($SECS s, play meanwhile)..."
  ( xcrun devicectl device process launch --console --terminate-existing --device "$DEV" "$BID" > "$OUT/console.txt" 2>&1 & P=$!; sleep "$SECS"; kill $P 2>/dev/null ) 
fi
wait
grep -i "$WORD\|unity\|il2cpp\|dyld\|crash\|jetsam\|sandbox\|recomp\|steam\|exception" "$OUT/syslog-raw.txt" 2>/dev/null > "$OUT/syslog.txt"

echo "== crash reports"
xcrun devicectl device copy from --device "$DEV" --domain-type systemCrashLogs --source / --destination "$OUT/crashes" > "$OUT/copy.txt" 2>&1 \
  || echo "(devicectl copy failed, see copy.txt)"
# keep only this game's reports
find "$OUT/crashes" -type f ! -iname "*$WORD*" ! -iname "*Unity*" -delete 2>/dev/null
ls -la "$OUT/crashes" | tail -5
echo "== the port's own log (Steam, license, perf): Library/Logs/recomp.log"
if [ -n "${BID:-}" ]; then
  for f in recomp.log recomp.log.1; do
    xcrun devicectl device copy from --device "$DEV" --domain-type appDataContainer --domain-identifier "$BID" \
      --source "Library/Logs/$f" --destination "$OUT/$f" >> "$OUT/copy.txt" 2>&1 || echo "($f not copied, see copy.txt)"
  done
  grep -h "steam\|license" "$OUT"/recomp.log* 2>/dev/null | tail -25
  echo "== perf"; grep -h "\[recomp\] perf" "$OUT"/recomp.log* 2>/dev/null | tail -12
fi
echo "== console (last 40 lines)"; tail -40 "$OUT/console.txt" 2>/dev/null
echo "== done: $PWD/$OUT"
