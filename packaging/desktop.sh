#!/usr/bin/env bash
# Baut die Desktop-App als eigenständiges Programm nach dist/<system>/.
set -euo pipefail

system=${1:-}
case $system in
  osx-arm64 | osx-x64 | win-x64 | linux-x64) ;;
  *)
    echo "Aufruf: $0 <osx-arm64 | osx-x64 | win-x64 | linux-x64>" >&2
    exit 2
    ;;
esac
if [[ $system == osx-* && $(uname) != Darwin ]]; then
  echo "Die App für den Mac lässt sich nur auf einem Mac bauen: sie braucht codesign und iconutil." >&2
  exit 1
fi

# Avalonia meldet sonst bei jedem Bauen anonyme Nutzungsdaten.
export AVALONIA_TELEMETRY_OPTOUT=1

cd "$(dirname "$0")/.."
target=dist/$system
rm -rf "$target"

publish() {
  dotnet publish src/Toolbox.Desktop -c Release -r "$system" --self-contained \
    -p:PublishSingleFile=true -p:DebugType=none -o "$1"
}

if [[ $system != osx-* ]]; then
  publish "$target"
  # Unter Windows liegen den Bibliotheken 100 MB Angaben zur Fehlersuche bei.
  rm -f "$target"/*.pdb
  echo "Fertig: $target"
  exit
fi

app=$target/Toolbox.app
mkdir -p "$app/Contents/Resources"
publish "$app/Contents/MacOS"

iconset=$(mktemp -d)/toolbox.iconset
trap 'rm -rf "$(dirname "$iconset")"' EXIT
mkdir "$iconset"
for size in 16 32 128 256; do
  sips -z $size $size src/Toolbox.Desktop/Assets/icon.png --out "$iconset/icon_${size}x$size.png" >/dev/null
  sips -z $((size * 2)) $((size * 2)) src/Toolbox.Desktop/Assets/icon.png \
    --out "$iconset/icon_${size}x$size@2x.png" >/dev/null
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/toolbox.icns"

# LSUIElement: nur in der Menüleiste, nicht im Dock.
cat >"$app/Contents/Info.plist" <<'PLIST'
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key>
  <string>toolbox.desktop</string>
  <key>CFBundleName</key>
  <string>Toolbox</string>
  <key>CFBundleExecutable</key>
  <string>toolbox-desktop</string>
  <key>CFBundleIconFile</key>
  <string>toolbox</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleDevelopmentRegion</key>
  <string>en</string>
  <key>CFBundleLocalizations</key>
  <array>
    <string>en</string>
    <string>de</string>
  </array>
  <key>CFBundleShortVersionString</key>
  <string>1.0</string>
  <key>CFBundleVersion</key>
  <string>1</string>
  <key>LSMinimumSystemVersion</key>
  <string>14.0</string>
  <key>LSUIElement</key>
  <true/>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>NSLocalNetworkUsageDescription</key>
  <string>The app connects to your Toolbox when it is on your own network.</string>
</dict>
</plist>
PLIST
mkdir "$app/Contents/Resources/de.lproj"
cat > "$app/Contents/Resources/de.lproj/InfoPlist.strings" <<'STRINGS'
NSLocalNetworkUsageDescription = "Die App verbindet sich mit deiner Toolbox, wenn sie im eigenen Netz steht.";
STRINGS

# Ad hoc, also ohne Entwicklerzertifikat. Zuerst die Bibliotheken, dann das Paket.
codesign --force --sign - "$app"/Contents/MacOS/*.dylib
codesign --force --sign - "$app"
codesign --verify --strict --deep "$app"
echo "Fertig: $app"
