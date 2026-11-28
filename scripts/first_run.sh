#!/bin/bash
# One command for the first real build. Picks your team and iPhone if there is exactly one of each,
# runs doctor, scan and the build, and writes everything to build/first-run.log so it can be read afterwards.
#   scripts/first_run.sh                      # build and install on your only paired iPhone
#   scripts/first_run.sh --team ABCDE12345 --device <UDID>      # when you have several
#   scripts/first_run.sh --ipa-only
#   scripts/first_run.sh --folder ~/Games      # a folder holding your own copy of the game
set -uo pipefail
cd "$(dirname "$0")/.."
mkdir -p build
LOG="build/first-run.log"
TEAM=""; DEVICE=""; IPA_ONLY=0; FOLDERS=()
while [ $# -gt 0 ]; do case "$1" in
  --team) TEAM="$2"; shift 2;; --device) DEVICE="$2"; shift 2;; --ipa-only) IPA_ONLY=1; shift;; --folder) FOLDERS+=(--folder "$2"); shift 2;; *) echo "unknown: $1"; exit 2;; esac; done
{
  echo "== $(date) on $(sw_vers -productVersion 2>/dev/null) $(uname -m)"
  echo "== python: $(python3 --version)   xcode: $(xcodebuild -version 2>&1 | head -1)   dotnet: $(dotnet --version 2>&1 | head -1)"
  python3 -m portkit doctor
  [ -n "$TEAM" ] || TEAM="$(python3 -c 'from portkit import signing; t=signing.teams(); print(t[0]["id"] if len(t)==1 else "")')"
  [ -n "$DEVICE" ] || DEVICE="$(python3 -c 'from portkit import signing; d=signing.devices(); print(d[0]["id"] if len(d)==1 else "")')"
  echo "== team: ${TEAM:-NONE}  device: ${DEVICE:-NONE}"
  python3 -m portkit scan ${FOLDERS[@]+"${FOLDERS[@]}"}
  if [ -z "$TEAM" ]; then echo "STOP: no single team found. Sign in to Xcode (Settings > Accounts) or pass --team."; exit 3; fi
  MODE=(); [ "$IPA_ONLY" = 0 ] && [ -n "$DEVICE" ] && MODE=(--device "$DEVICE" --install)
  python3 -m portkit build Inscryption ${FOLDERS[@]+"${FOLDERS[@]}"} --team "$TEAM" ${MODE[@]+"${MODE[@]}"}
  echo "== exit: $?"
} 2>&1 | tee "$LOG"
echo; echo "Log saved to $PWD/$LOG"
