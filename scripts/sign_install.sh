#!/bin/bash
# Sign a port with YOUR certificate and provisioning profile, then (optionally) install it over the cable.
#   scripts/sign_install.sh --profile <file.mobileprovision> [--p12 <file.p12>] [--device UDID | --no-install]
#                           [--app-dir <folder with the built .app>] [--out <signed .ipa>]
# The certificate comes from your login keychain. If it is not there yet, the .p12 next to the profile is
# imported: macOS asks YOU for its password in its own dialog. Nothing leaves this Mac.
set -euo pipefail
cd "$(dirname "$0")/.."
ROOT="$PWD"
PROFILE=""; P12=""; DEVICE=""; INSTALL=1; OUT=""; APPDIR=""
while [ $# -gt 0 ]; do case "$1" in
  --profile) PROFILE="$2"; shift 2;; --p12) P12="$2"; shift 2;; --device) DEVICE="$2"; shift 2;;
  --out) OUT="$2"; shift 2;; --app-dir) APPDIR="$2"; shift 2;;
  --ipa) shift;; --no-install) INSTALL=0; shift;; *) echo "unknown: $1"; exit 2;; esac; done
[ -n "$PROFILE" ] && [ -f "$PROFILE" ] || { echo "need --profile <file.mobileprovision>"; exit 2; }
[ -n "$DEVICE" ] || INSTALL=0
[ -n "$P12" ] || P12="$(ls "$(dirname "$PROFILE")"/*.p12 2>/dev/null | head -1 || true)"

if [ -z "$APPDIR" ]; then
  APPDIR="$(ls -dt build/work/*/DerivedData/Build/Products/Release-iphoneos 2>/dev/null | head -1 || true)"
fi
SRC_APP="$(ls -d "$APPDIR"/*.app 2>/dev/null | head -1 || true)"
[ -n "$SRC_APP" ] || { echo "STOP: no built app in ${APPDIR:-build/work} (build the port first)"; exit 3; }
[ -n "$OUT" ] || OUT="$ROOT/build/output/$(basename "$SRC_APP" .app)-signed.ipa"
echo "== app: $SRC_APP"
W="$(mktemp -d)"; trap 'rm -rf "$W"' EXIT

# --- profile -------------------------------------------------------------------------------
security cms -D -i "$PROFILE" > "$W/profile.plist"
read -r TEAM BUNDLE EXP NAME < <(python3 - "$W/profile.plist" <<'P'
import plistlib, sys
d = plistlib.load(open(sys.argv[1], "rb")); t = d["TeamIdentifier"][0]
print(t, d["Entitlements"]["application-identifier"][len(t) + 1:], d["ExpirationDate"].strftime("%Y-%m-%d"), d["Name"])
P
)
echo "== profile: $NAME  team $TEAM  app id $BUNDLE  valid until $EXP"

# --- identity (import the .p12 once if needed) -----------------------------------------------
find_identity() {
  python3 - "$W/profile.plist" <<'P' | while read -r sha; do security find-identity -v -p codesigning | grep -q "$sha" && { echo "$sha"; break; }; done
import plistlib, sys, hashlib
for c in plistlib.load(open(sys.argv[1], "rb"))["DeveloperCertificates"]:
    print(hashlib.sha1(c).hexdigest().upper())
P
}
IDENTITY="$(find_identity || true)"
if [ -z "$IDENTITY" ]; then
  [ -n "$P12" ] && [ -f "$P12" ] || { echo "STOP: certificate not in keychain and no .p12 found next to the profile (pass --p12)"; exit 3; }
  echo "== importing $P12 into your login keychain: macOS will ask for the .p12 password"
  security import "$P12" -k "$HOME/Library/Keychains/login.keychain-db" -T /usr/bin/codesign -T /usr/bin/security
  IDENTITY="$(find_identity || true)"
  [ -n "$IDENTITY" ] || { echo "STOP: imported, but no valid signing identity matches the profile"; security find-identity -v -p codesigning; exit 3; }
fi
echo "== identity: $(security find-identity -v -p codesigning | grep "$IDENTITY" | sed 's/^ *[0-9]*) //')"

# --- entitlements: only what the game needs (profiles from cert services list many, some with "*") ---
python3 - "$W/profile.plist" "$W/ent.plist" <<'P'
import plistlib, sys
src = plistlib.load(open(sys.argv[1], "rb"))["Entitlements"]
keep = ["application-identifier", "com.apple.developer.team-identifier", "get-task-allow",
        "com.apple.developer.kernel.increased-memory-limit", "com.apple.developer.kernel.extended-virtual-addressing"]
out = {k: src[k] for k in keep if k in src}
plistlib.dump(out, open(sys.argv[2], "wb"))
print("== signing entitlements: " + ", ".join(out))
P

# --- copy (APFS clone: instant), set bundle ID, embed profile, sign inside-out -----------------
mkdir -p "$W/Payload"; APP="$W/Payload/$(basename "$SRC_APP")"
cp -Rc "$SRC_APP" "$APP" 2>/dev/null || ditto "$SRC_APP" "$APP"
/usr/libexec/PlistBuddy -c "Set :CFBundleIdentifier $BUNDLE" "$APP/Info.plist"
cp "$PROFILE" "$APP/embedded.mobileprovision"
rm -rf "$APP/_CodeSignature"
find "$APP" \( -name "*.dylib" -o -name "*.framework" -o -name "*.appex" \) -print0 | sort -rz | while IFS= read -r -d '' f; do
  codesign -f -s "$IDENTITY" --timestamp=none --generate-entitlement-der "$f" >/dev/null
done
codesign -f -s "$IDENTITY" --entitlements "$W/ent.plist" --timestamp=none --generate-entitlement-der "$APP"
codesign --verify --deep --strict "$APP"
echo "== signature ok ($BUNDLE)"
echo "$BUNDLE" > "$ROOT/build/last-bundle-id.txt"

mkdir -p "$(dirname "$OUT")"; rm -f "$OUT"
(cd "$W" && zip -qr -1 -y "$OUT" Payload); echo "== signed ipa: $OUT"
if [ "$INSTALL" = 1 ]; then
  echo "== installing on $DEVICE (iPhone unlocked, cable connected)"
  xcrun devicectl device install app --device "$DEVICE" "$APP"
  echo "== installed. Crash? run: scripts/device_logs.sh"
fi
