#!/bin/bash
# Builds Pocketport.app: the SwiftUI front end (app/) with the command line and engine inside it.
#   scripts/build_app.sh            -> build/app/Pocketport.app
#   scripts/build_app.sh --zip      -> also build/app/Pocketport-<version>-macOS.zip for a GitHub release
# Needs Xcode (for swift build). The finished app needs, on the Mac that runs it: Xcode, Python 3 and the .NET SDK.
set -euo pipefail
cd "$(dirname "$0")/.."
ROOT="$PWD"
VERSION="$(python3 -c 'import pocketport; print(pocketport.__version__)')"
OUT="$ROOT/build/app"
APP="$OUT/Pocketport.app"

echo "== swift build (release)"
(cd app && swift build -c release --arch arm64 --arch x86_64 2>/dev/null || swift build -c release)
BIN="$(cd app && swift build -c release --show-bin-path)/Pocketport"

echo "== assemble $APP"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources/pocketport"
cp "$BIN" "$APP/Contents/MacOS/Pocketport"
rsync -a --exclude "__pycache__" --exclude "*.pyc" --exclude ".DS_Store" \
  pocketport engine modules scripts LICENSE README.md "$APP/Contents/Resources/pocketport/"
if [ -f app/Resources/AppIcon.icns ]; then cp app/Resources/AppIcon.icns "$APP/Contents/Resources/AppIcon.icns"; fi
cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Pocketport</string>
  <key>CFBundleDisplayName</key><string>Pocketport</string>
  <key>CFBundleIdentifier</key><string>io.github.pocketport.app</string>
  <key>CFBundleExecutable</key><string>Pocketport</string>
  <key>CFBundleIconFile</key><string>AppIcon</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>$VERSION</string>
  <key>CFBundleVersion</key><string>$VERSION</string>
  <key>LSMinimumSystemVersion</key><string>14.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSPrincipalClass</key><string>NSApplication</string>
</dict>
</plist>
PLIST
codesign --force --deep -s - "$APP" >/dev/null 2>&1 || true
echo "== built $APP"

if [ "${1:-}" = "--zip" ]; then
  ZIP="$OUT/Pocketport-$VERSION-macOS.zip"
  rm -f "$ZIP"
  (cd "$OUT" && ditto -c -k --keepParent Pocketport.app "$ZIP")
  echo "== $ZIP"
fi
