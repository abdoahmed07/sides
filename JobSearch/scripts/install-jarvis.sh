#!/bin/sh
# Builds Jarvis into ~/.jarvis and keeps it running at http://localhost:5330
# (it starts with the Mac). It has no page of its own: you talk to it on the
# dashboard's home page. Undo with scripts/uninstall-jarvis.sh.
set -e
cd "$(dirname "$0")/.."

HOME_DIR="${JARVIS_HOME:-$HOME/.jarvis}"
WEB="$HOME_DIR/web"
LABEL="local.jarvis.web"
PLIST="$HOME/Library/LaunchAgents/$LABEL.plist"
DOTNET_DIR="$(dirname "$(readlink -f "$(command -v dotnet)")")"

echo "Building into $WEB"
dotnet publish src/Jarvis.Web -c Release -o "$WEB" --nologo -v quiet

# Notes and thoughts are private, so only my own user on this Mac can open them.
chmod 700 "$HOME_DIR"

mkdir -p "$HOME/Library/LaunchAgents"
cat > "$PLIST" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>Label</key><string>$LABEL</string>
    <key>ProgramArguments</key>
    <array>
        <string>$WEB/jarvis-web</string>
    </array>
    <key>WorkingDirectory</key><string>$WEB</string>
    <key>EnvironmentVariables</key>
    <dict>
        <key>DOTNET_ROOT</key><string>$DOTNET_DIR</string>
        <key>JARVIS_HOME</key><string>$HOME_DIR</string>
    </dict>
    <key>RunAtLoad</key><true/>
    <key>KeepAlive</key><true/>
    <key>StandardOutPath</key><string>$HOME_DIR/web.log</string>
    <key>StandardErrorPath</key><string>$HOME_DIR/web.log</string>
</dict>
</plist>
PLIST
plutil -lint "$PLIST" >/dev/null

# Stop the old one and wait until it's gone, or starting it again fails.
launchctl bootout "gui/$(id -u)/$LABEL" 2>/dev/null || true
i=0
while launchctl print "gui/$(id -u)/$LABEL" >/dev/null 2>&1 && [ $i -lt 50 ]; do sleep 0.2; i=$((i+1)); done
launchctl bootstrap "gui/$(id -u)" "$PLIST"

# The dashboard shows Jarvis when it's in its list of apps.
LIST="${DASHBOARD_HOME:-$HOME/.dashboard}/settings.json"
if [ -f "$LIST" ] && ! grep -q '"kind": *"jarvis"' "$LIST"; then
    echo "Add this line to the apps in $LIST, then run scripts/install-dashboard.sh again:"
    echo '    { "id": "jarvis", "name": "Jarvis", "url": "http://localhost:5330", "kind": "jarvis" }'
fi
echo "Done. To let it look things up and build websites, sign in to Claude once: claude auth login"
