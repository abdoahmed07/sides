#!/bin/sh
# Builds the calendar into ~/.agenda and keeps its website running at
# http://localhost:5319 (it starts with the Mac). It looks for calendar emails
# from your phone every couple of minutes. Undo with scripts/uninstall-agenda.sh.
set -e
cd "$(dirname "$0")/.."

HOME_DIR="${AGENDA_HOME:-$HOME/.agenda}"
WEB="$HOME_DIR/web"
LABEL="local.agenda.web"
PLIST="$HOME/Library/LaunchAgents/$LABEL.plist"
DOTNET_DIR="$(dirname "$(readlink -f "$(command -v dotnet)")")"

echo "Building into $WEB"
dotnet publish src/Agenda.Web -c Release -o "$WEB" --nologo -v quiet

mkdir -p "$HOME/Library/LaunchAgents"
cat > "$PLIST" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>Label</key><string>$LABEL</string>
    <key>ProgramArguments</key>
    <array>
        <string>$WEB/agenda-web</string>
    </array>
    <key>WorkingDirectory</key><string>$WEB</string>
    <key>EnvironmentVariables</key>
    <dict>
        <key>DOTNET_ROOT</key><string>$DOTNET_DIR</string>
        <key>AGENDA_HOME</key><string>$HOME_DIR</string>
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

echo "Done. Open http://localhost:5319 to see your calendar."
