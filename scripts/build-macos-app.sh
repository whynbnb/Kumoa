#!/usr/bin/env bash
# Builds a self-contained Kumoa.app bundle for macOS.
# Usage: scripts/build-macos-app.sh [osx-arm64|osx-x64]
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
if [[ $# -ge 1 ]]; then
  RID="$1"
elif [[ "$(uname -m)" == "arm64" ]]; then
  RID="osx-arm64"
else
  RID="osx-x64"
fi

VERSION="1.0"
DIST="$ROOT/dist"
PUBLISH="$DIST/publish-$RID"
APP="$DIST/Kumoa.app"
ZIP="$DIST/Kumoa-$VERSION-$RID.zip"
DMG="$DIST/Kumoa-$VERSION-$RID.dmg"

echo "==> Publishing Kumoa for $RID"
rm -rf "$PUBLISH"
dotnet publish "$ROOT/src/Kumoa/Kumoa.csproj" \
  -c Release \
  -r "$RID" \
  --self-contained true \
  -p:DebugType=None \
  -p:DebugSymbols=false \
  -o "$PUBLISH"

echo "==> Assembling $APP"
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp -R "$PUBLISH"/. "$APP/Contents/MacOS/"
cp "$ROOT/src/Kumoa/Assets/icon.icns" "$APP/Contents/Resources/icon.icns"
cp "$ROOT/LICENSE" "$APP/Contents/Resources/LICENSE"

cat > "$APP/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key>
  <string>Kumoa</string>
  <key>CFBundleDisplayName</key>
  <string>Kumoa</string>
  <key>CFBundleIdentifier</key>
  <string>me.whynbnb.Kumoa</string>
  <key>CFBundleVersion</key>
  <string>1.0</string>
  <key>CFBundleShortVersionString</key>
  <string>1.0</string>
  <key>CFBundleExecutable</key>
  <string>Kumoa</string>
  <key>CFBundleIconFile</key>
  <string>icon.icns</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleInfoDictionaryVersion</key>
  <string>6.0</string>
  <key>CFBundleDevelopmentRegion</key>
  <string>zh_CN</string>
  <key>CFBundleLocalizations</key>
  <array>
    <string>zh_CN</string>
    <string>en</string>
  </array>
  <key>LSMinimumSystemVersion</key>
  <string>12.0</string>
  <key>LSApplicationCategoryType</key>
  <string>public.app-category.productivity</string>
  <key>LSApplicationSupportsSecureRestorableState</key>
  <true/>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>NSPrincipalClass</key>
  <string>NSApplication</string>
</dict>
</plist>
PLIST

if command -v codesign >/dev/null 2>&1; then
  echo "==> Ad-hoc signing"
  codesign --force --deep --sign - "$APP" >/dev/null 2>&1 || echo "warning: ad-hoc codesign failed; the app still runs locally"
fi

echo "==> Creating $ZIP"
rm -f "$ZIP"
ditto -c -k --keepParent "$APP" "$ZIP"

echo "==> Creating $DMG"
STAGE="$DIST/dmg-$RID"
rm -rf "$STAGE"
mkdir -p "$STAGE"
cp -R "$APP" "$STAGE/Kumoa.app"
ln -s /Applications "$STAGE/Applications"
rm -f "$DMG"
hdiutil create -volname "Kumoa" -srcfolder "$STAGE" -ov -format UDZO "$DMG" >/dev/null
rm -rf "$STAGE"

echo "Done:"
echo "  App: $APP"
echo "  Zip: $ZIP"
echo "  DMG: $DMG"
