#!/bin/sh
# Packs a published macOS build into MatDo.app, a zip (for the update of installed versions) and a disk image
# (for the first installation: drag MatDo into "Programme").
#
#   scripts/package-macos.sh <publish folder> <rid: osx-arm64|osx-x64> <version> <build number> <output folder>
#
# Out: MatDo-macOS-<arch>.zip and MatDo-macOS-<arch>.dmg.
#
# Runs on macOS (iconutil, codesign, ditto, hdiutil). The app has a window and a Dock icon and keeps a menu bar icon.
# Without an Apple Developer ID the app is signed ad hoc (needed on Apple Silicon); Gatekeeper then asks once
# (right click > Öffnen, or System Settings > Privacy & Security). A library in a protected folder (Pictures, Desktop, Documents,
# external and network volumes) asks for access once; "Festplattenvollzugriff" lets MatDo reach everything.
set -eu

publish="$1"
rid="$2"
version="$3"
build="$4"
out="$5"

root="$(cd "$(dirname "$0")/.." && pwd)"
arch="${rid#osx-}"
major=$(sed -n 's:.*<MatDoMajor>\(.*\)</MatDoMajor>.*:\1:p' "$root/Directory.Build.props")
minor=$(sed -n 's:.*<MatDoMinor>\(.*\)</MatDoMinor>.*:\1:p' "$root/Directory.Build.props")
work="$(mktemp -d)"
app="$work/MatDo.app"

mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources" "$out"
cp -R "$publish/." "$app/Contents/MacOS/"
chmod +x "$app/Contents/MacOS/MatDo"

# App icon from the rendered branding (tools/render-icons.js): the macOS variant keeps Apple's margin around the tile.
iconset="$work/MatDo.iconset"
mkdir -p "$iconset"
for size in 16 32 128 256 512; do
  cp "$root/branding/png/matdo-mac-${size}.png" "$iconset/icon_${size}x${size}.png"
  double=$((size * 2))
  cp "$root/branding/png/matdo-mac-${double}.png" "$iconset/icon_${size}x${size}@2x.png"
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/MatDo.icns"

cat > "$app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleIdentifier</key>
  <string>info.schmoldt.matdo.desktop</string>
  <key>CFBundleName</key>
  <string>MatDo</string>
  <key>CFBundleDisplayName</key>
  <string>MatDo</string>
  <key>LSHasLocalizedDisplayName</key>
  <true/>
  <key>CFBundleExecutable</key>
  <string>MatDo</string>
  <key>CFBundleIconFile</key>
  <string>MatDo</string>
  <key>CFBundlePackageType</key>
  <string>APPL</string>
  <key>CFBundleShortVersionString</key>
  <string>${major}.${minor}.${build}</string>
  <key>CFBundleVersion</key>
  <string>${build}</string>
  <key>CFBundleGetInfoString</key>
  <string>MatDo Desktop ${version}</string>
  <key>NSHumanReadableCopyright</key>
  <string>© Matthias Schmoldt</string>
  <key>LSMinimumSystemVersion</key>
  <string>13.0</string>
  <key>LSApplicationCategoryType</key>
  <string>public.app-category.productivity</string>
  <key>NSHighResolutionCapable</key>
  <true/>
  <key>CFBundleDevelopmentRegion</key>
  <string>de</string>
  <key>NSDesktopFolderUsageDescription</key>
  <string>MatDo liest und schreibt Bibliotheken und Belege auf deinem Schreibtisch.</string>
  <key>NSDocumentsFolderUsageDescription</key>
  <string>MatDo liest und schreibt Bibliotheken, PDFs und Belege in deinen Dokumenten.</string>
  <key>NSDownloadsFolderUsageDescription</key>
  <string>MatDo nimmt auf Wunsch Belege aus deinen Downloads.</string>
  <key>NSRemovableVolumesUsageDescription</key>
  <string>MatDo öffnet Bibliotheken auf externen Laufwerken.</string>
  <key>NSNetworkVolumesUsageDescription</key>
  <string>MatDo öffnet Bibliotheken auf Netzwerkfreigaben und der NAS (SMB).</string>
</dict>
</plist>
PLIST

# The bundle stays MatDo.app (updates and the launcher find it there, Matthix.Apps docs/NAMING.md §5); Finder, Dock and Launchpad show
# the name of the product through the localized display name.
for lang in de en Base; do
  mkdir -p "$app/Contents/Resources/$lang.lproj"
  printf '"CFBundleDisplayName" = "MatDo";\n"CFBundleName" = "MatDo";\n' > "$app/Contents/Resources/$lang.lproj/InfoPlist.strings"
done

# A UUID of its own, before signing: with the one of every .NET program macOS takes the app for another one and never asks for "Lokales Netzwerk" (Apple TN3179).
perl "$root/scripts/macho-uuid.pl" "$app/Contents/MacOS/MatDo" "info.schmoldt.matdo.desktop/$rid"

# Ad-hoc signature: Apple Silicon runs only signed code. A Developer ID signature + notarization can replace it later.
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"

# Update package (MacAppBundle unpacks it with ditto) and disk image for the first installation.
ditto -c -k --keepParent "$app" "$out/MatDo-macOS-${arch}.zip"

dmg_root="$work/dmg"
mkdir -p "$dmg_root"
cp -R "$app" "$dmg_root/"
ln -s /Applications "$dmg_root/Programme"
# hdiutil fails now and then with "Resource busy" on the CI runners (Spotlight, a disk image of the run before): try again a few times
for attempt in 1 2 3 4 5; do
  if hdiutil create -volname "MatDo" -srcfolder "$dmg_root" -ov -format UDZO "$out/MatDo-macOS-${arch}.dmg" >/dev/null; then
    break
  fi
  if [ "$attempt" = 5 ]; then
    echo "hdiutil create failed five times" >&2
    exit 1
  fi
  echo "hdiutil create failed (attempt $attempt), trying again" >&2
  sleep $((attempt * 5))
done

rm -rf "$work"
ls -l "$out"
