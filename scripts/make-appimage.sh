#!/bin/bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
PROJECT_ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"

PUBLISH_DIR="$PROJECT_ROOT/publish/linux-x64"
OUTPUT_DIR="$PROJECT_ROOT/releases"
CHANNEL="${1:-stable}"
[[ "$CHANNEL" =~ ^(alpha|beta|stable)$ ]] || exit 2

echo "=== Creating AppImage for $CHANNEL ==="

WORK="$(mktemp -d /tmp/evelens-appimage.XXXXXXXXXX)"
trap 'rm -rf -- "$WORK"' EXIT
mkdir -p "$OUTPUT_DIR"
mkdir -p "$WORK/AppDir/usr/bin"
mkdir -p "$WORK/AppDir/usr/share/icons/hicolor/256x256/apps"

cp -r "$PUBLISH_DIR"/* "$WORK/AppDir/usr/bin/"
chmod +x "$WORK/AppDir/usr/bin/EveLens"

cat > "$WORK/AppDir/EveLens.desktop" << 'EOF'
[Desktop Entry]
Name=EveLens
Comment=Character Intelligence for EVE Online
Exec=EveLens
Icon=evelens
Type=Application
Categories=Game;Utility;
EOF

cat > "$WORK/AppDir/AppRun" << 'EOF'
#!/bin/bash
HERE="$(dirname "$(readlink -f "${0}")")"
exec "$HERE/usr/bin/EveLens" "$@"
EOF
chmod +x "$WORK/AppDir/AppRun"

# Copy the real 256x256 icon
cp "$PROJECT_ROOT/installer/icons/evelens-256.png" "$WORK/AppDir/evelens.png"
cp "$PROJECT_ROOT/installer/icons/evelens-256.png" "$WORK/AppDir/usr/share/icons/hicolor/256x256/apps/evelens.png"

# Verify both inputs before invoking the tool. Its default runtime download
# would otherwise be independent of the version of appimagetool.
TOOL="$WORK/appimagetool"
RUNTIME="$WORK/runtime-x86_64"
curl -fsSL --proto '=https' --proto-redir '=https' --max-time 180 --retry 2 \
    https://github.com/AppImage/appimagetool/releases/download/1.9.1/appimagetool-x86_64.AppImage -o "$TOOL"
curl -fsSL --proto '=https' --proto-redir '=https' --max-time 180 --retry 2 \
    -H 'Accept: application/octet-stream' https://api.github.com/repos/AppImage/type2-runtime/releases/assets/657374641 -o "$RUNTIME"
printf '%s  %s\n' ed4ce84f0d9caff66f50bcca6ff6f35aae54ce8135408b3fa33abfc3cb384eb0 "$TOOL" \
    617aa77314d57c8b8e4fae9c3f0b35af7b30d5529cb69e98f64f92510ed98a46 "$RUNTIME" | sha256sum --check --strict -
chmod 700 "$TOOL"

cd "$WORK"
APPIMAGE_EXTRACT_AND_RUN=1 ARCH=x86_64 "$TOOL" --no-appstream --runtime-file "$RUNTIME" AppDir "EveLens-${CHANNEL}-linux-x86_64.AppImage"

cp "EveLens-${CHANNEL}-linux-x86_64.AppImage" "$OUTPUT_DIR/"
ls -lh "$OUTPUT_DIR/EveLens-${CHANNEL}-linux-x86_64.AppImage"
echo "=== AppImage created ==="
