#!/bin/sh
# Builds the dashboard into ~/.dashboard and keeps it running at
# http://localhost:5300 (it starts with the Mac). It shows the jobs, email,
# calendar and Hifz apps in one window. Undo with scripts/uninstall-dashboard.sh.
set -e
cd "$(dirname "$0")/.."

HOME_DIR="${DASHBOARD_HOME:-$HOME/.dashboard}"
WEB="$HOME_DIR/web"
LABEL="local.dashboard.web"
PLIST="$HOME/Library/LaunchAgents/$LABEL.plist"
DOTNET_DIR="$(dirname "$(readlink -f "$(command -v dotnet)")")"

echo "Building into $WEB"
dotnet publish src/Dashboard.Web -c Release -o "$WEB" --nologo -v quiet

mkdir -p "$HOME/Library/LaunchAgents"
cat > "$PLIST" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>Label</key><string>$LABEL</string>
    <key>ProgramArguments</key>
    <array>
        <string>$WEB/dashboard-web</string>
    </array>
    <key>WorkingDirectory</key><string>$WEB</string>
    <key>EnvironmentVariables</key>
    <dict>
        <key>DOTNET_ROOT</key><string>$DOTNET_DIR</string>
        <key>DASHBOARD_HOME</key><string>$HOME_DIR</string>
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

echo "Done. Open http://localhost:5300. In Safari, File > Add to Dock makes it an app."
