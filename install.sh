#!/usr/bin/env bash
# Installs Orbit and orbitx on macOS for the current user, and the orbitx skill for Claude Code.
#   - App:          ~/Applications/Orbit.app   (orbitx is inside it, in Contents/MacOS)
#   - orbitx:       ~/.local/bin/orbitx        (a link; add ~/.local/bin to your PATH if it isn't)
#   - Claude skill: ~/.claude/skills/orbitx
# Your tags live in ~/Library/Application Support/Orbit/tags.db and are never touched by installing or reinstalling.
# Re-run after changing the code to update. Needs the .NET 10 SDK (https://dot.net).
#
# The app isn't signed: the first time, open it with right-click > Open (or allow it in System Settings > Privacy &
# Security), as for any app from outside the App Store.
set -euo pipefail

src="$(cd "$(dirname "$0")" && pwd)"
app="$HOME/Applications/Orbit.app"
case "$(uname -m)" in
  arm64) rid=osx-arm64 ;;
  *) rid=osx-x64 ;;
esac

if [[ "$(uname)" != "Darwin" ]]; then
  echo "This installs Orbit on macOS. On Windows, run install.ps1." >&2
  exit 1
fi

# A running Orbit would keep the old files busy.
if pgrep -x Orbit.Desktop >/dev/null || pgrep -x Orbit >/dev/null; then
  echo "Quitting the running Orbit ..."
  osascript -e 'tell application "Orbit" to quit' >/dev/null 2>&1 || true
  sleep 2
fi

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

echo "Building for $rid ..."
dotnet publish "$src/src/Orbit.Desktop/Orbit.Desktop.csproj" -c Release -r "$rid" --self-contained false \
  -o "$work/out" --nologo -v q -p:ArtifactsPath="$work/build"
dotnet publish "$src/src/orbitx/orbitx.csproj" -c Release -r "$rid" --self-contained false \
  -o "$work/out" --nologo -v q -p:ArtifactsPath="$work/build"

echo "Making $app ..."
rm -rf "$work/Orbit.app"
mkdir -p "$work/Orbit.app/Contents/MacOS" "$work/Orbit.app/Contents/Resources"
cp -R "$work/out/." "$work/Orbit.app/Contents/MacOS/"
# macOS starts the bundle's executable by the name in Info.plist.
mv "$work/Orbit.app/Contents/MacOS/Orbit.Desktop" "$work/Orbit.app/Contents/MacOS/Orbit"

# The icon, from the 1024 px source: every size iconutil wants.
set="$work/Orbit.iconset"
mkdir -p "$set"
for s in 16 32 128 256 512; do
  sips -z $s $s "$src/assets/icon-source.png" --out "$set/icon_${s}x${s}.png" >/dev/null
  sips -z $((s * 2)) $((s * 2)) "$src/assets/icon-source.png" --out "$set/icon_${s}x${s}@2x.png" >/dev/null
done
iconutil -c icns "$set" -o "$work/Orbit.app/Contents/Resources/Orbit.icns"

version="$(git -C "$src" describe --tags --always 2>/dev/null || echo 1.0)"
cat > "$work/Orbit.app/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
  <key>CFBundleName</key><string>Orbit</string>
  <key>CFBundleDisplayName</key><string>Orbit</string>
  <key>CFBundleIdentifier</key><string>com.orbit.desktop</string>
  <key>CFBundleExecutable</key><string>Orbit</string>
  <key>CFBundleIconFile</key><string>Orbit</string>
  <key>CFBundlePackageType</key><string>APPL</string>
  <key>CFBundleShortVersionString</key><string>${version}</string>
  <key>CFBundleVersion</key><string>${version}</string>
  <key>LSMinimumSystemVersion</key><string>12.0</string>
  <key>NSHighResolutionCapable</key><true/>
  <key>NSAppleEventsUsageDescription</key><string>Orbit asks Finder to show the Get Info window for the files you choose.</string>
  <key>LSApplicationCategoryType</key><string>public.app-category.productivity</string>
  <key>NSHumanReadableCopyright</key><string>Orbit: a file explorer with tags</string>
</dict>
</plist>
PLIST

# Ad-hoc signature: Apple silicon refuses to run unsigned code at all.
codesign --force --deep --sign - "$work/Orbit.app" >/dev/null 2>&1 || true

mkdir -p "$HOME/Applications"
rm -rf "$app"
mv "$work/Orbit.app" "$app"

# orbitx on PATH
mkdir -p "$HOME/.local/bin"
ln -sf "$app/Contents/MacOS/orbitx" "$HOME/.local/bin/orbitx"
case ":$PATH:" in
  *":$HOME/.local/bin:"*) ;;
  *) echo "Add ~/.local/bin to your PATH to use 'orbitx' anywhere (for zsh: echo 'export PATH=\"\$HOME/.local/bin:\$PATH\"' >> ~/.zshrc)." ;;
esac

# Claude Code skill
mkdir -p "$HOME/.claude/skills/orbitx"
cp "$src/skills/orbitx/SKILL.md" "$HOME/.claude/skills/orbitx/"

echo
echo "Installed."
echo "  App:    ~/Applications/Orbit.app (Spotlight: Orbit)"
echo "  Agent:  'orbitx --help'; Claude Code picks up the orbitx skill in new sessions"
echo
echo "  AI apps (Claude Desktop, ChatGPT desktop, Cursor...): add Orbit as an MCP server in the app's settings:"
cat <<JSON
{ "mcpServers": { "orbit": { "command": "$app/Contents/MacOS/orbitx", "args": ["mcp"] } } }
JSON
open "$app"
