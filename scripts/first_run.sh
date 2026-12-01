#!/bin/bash
# One command for the first real build. Picks your team and iPhone if there is exactly one of each,
# runs doctor, scan and the build, and writes everything to build/first-run.log so it can be read afterwards.
#   scripts/first_run.sh                      # build and install on your only paired iPhone
#   scripts/first_run.sh --team ABCDE12345 --device <UDID>      # when you have several
#   scripts/first_run.sh --profile <x.mobileprovision>  # unsigned build, then sign with your cert + install
#   scripts/first_run.sh --ipa-only           # unsigned .ipa in build/output/ (sign it yourself)
#   scripts/first_run.sh --folder ~/Dev/Inscryption-Port      # a folder holding your own Inscryption.app
set -uo pipefail
export PYTHONUNBUFFERED=1  # live output through tee (otherwise it only shows at the end)
cd "$(dirname "$0")/.."
mkdir -p build
LOG="build/first-run.log"
TEAM=""; DEVICE=""; IPA_ONLY=0; FOLDERS=(); PROFILE=""
while [ $# -gt 0 ]; do case "$1" in
  --team) TEAM="$2"; shift 2;; --device) DEVICE="$2"; shift 2;; --ipa-only) IPA_ONLY=1; shift;; --profile) PROFILE="$2"; IPA_ONLY=1; shift 2;; --folder) FOLDERS+=(--folder "$2"); shift 2;; *) echo "unknown: $1"; exit 2;; esac; done
{
  echo "== $(date) on $(sw_vers -productVersion 2>/dev/null) $(uname -m)"
  echo "== python: $(python3 --version)   xcode: $(xcodebuild -version 2>&1 | head -1)   dotnet: $(dotnet --version 2>&1 | head -1)"
  python3 -m pocketport doctor
  [ -n "$TEAM" ] || TEAM="$(python3 -c 'from pocketport import signing; t=signing.teams(); print(t[0]["id"] if len(t)==1 else "")')"
  [ -n "$DEVICE" ] || DEVICE="$(python3 -c 'from pocketport import signing; d=signing.devices(); print(d[0]["id"] if len(d)==1 else "")')"
  echo "== team: ${TEAM:-NONE}  device: ${DEVICE:-NONE}"
  python3 -m pocketport scan ${FOLDERS[@]+"${FOLDERS[@]}"}
  if [ "$IPA_ONLY" = 1 ]; then
    python3 -m pocketport build Inscryption ${FOLDERS[@]+"${FOLDERS[@]}"}
    RC=$?; echo "== build exit: $RC"
    if [ "$RC" = 0 ] && [ -n "$PROFILE" ]; then
      echo "== sign with your profile and install"
      scripts/sign_install.sh --profile "$PROFILE" ${DEVICE:+--device "$DEVICE"}
      SRC=$?; echo "== sign/install exit: $SRC"
      if [ "$SRC" = 0 ]; then
        echo "== starting the game on the iPhone and recording ${PLAY_SECONDS:-600} s while you play (Ctrl+C ends early)"
        scripts/device_logs.sh --seconds "${PLAY_SECONDS:-600}" ${DEVICE:+"$DEVICE"}
      fi
    fi
    exit 0
  fi
  if [ -z "$TEAM" ]; then echo "STOP: no single team found. Sign in to Xcode (Settings > Accounts) or pass --team."; exit 3; fi
  MODE=(); [ "$IPA_ONLY" = 0 ] && [ -n "$DEVICE" ] && MODE=(--device "$DEVICE" --install)
  python3 -m pocketport build Inscryption ${FOLDERS[@]+"${FOLDERS[@]}"} --team "$TEAM" ${MODE[@]+"${MODE[@]}"}
  echo "== exit: $?"
} 2>&1 | tee "$LOG"
echo; echo "Log saved to $PWD/$LOG"
