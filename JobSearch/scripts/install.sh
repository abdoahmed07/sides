#!/bin/sh
# Builds the tool into ~/.jobsearch and sets up three things:
#  - the website at http://localhost:5317, always running (starts with the Mac)
#  - a check for new jobs at 08:00, 12:00 and 17:00 (or when the Mac wakes up, if it was asleep)
#  - an email check every 30 minutes, for answers and job alerts, once the mail password is in the Keychain
# Undo with scripts/uninstall.sh.
set -e
cd "$(dirname "$0")/.."

HOME_DIR="${JOBSEARCH_HOME:-$HOME/.jobsearch}"
APP="$HOME_DIR/app"
LABEL="local.jobsearch.morning"
PLIST="$HOME/Library/LaunchAgents/$LABEL.plist"
DOTNET_DIR="$(dirname "$(readlink -f "$(command -v dotnet)")")"

WEB="$HOME_DIR/web"
WEB_LABEL="local.jobsearch.web"
WEB_PLIST="$HOME/Library/LaunchAgents/$WEB_LABEL.plist"

MAIL_LABEL="local.jobsearch.mail"
MAIL_PLIST="$HOME/Library/LaunchAgents/$MAIL_LABEL.plist"

echo "Building into $APP and $WEB"
dotnet publish src/JobSearch.Cli -c Release -o "$APP" --nologo -v quiet
dotnet publish src/JobSearch.Web -c Release -o "$WEB" --nologo -v quiet

mkdir -p "$HOME/Library/LaunchAgents"
cat > "$PLIST" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>Label</key><string>$LABEL</string>
    <key>ProgramArguments</key>
    <array>
        <string>$APP/jobs</string>
        <string>--morning</string>
    </array>
    <key>EnvironmentVariables</key>
    <dict>
        <key>DOTNET_ROOT</key><string>$DOTNET_DIR</string>
        <key>JOBSEARCH_HOME</key><string>$HOME_DIR</string>
    </dict>
    <key>StartCalendarInterval</key>
    <array>
        <dict><key>Hour</key><integer>8</integer><key>Minute</key><integer>0</integer></dict>
        <dict><key>Hour</key><integer>12</integer><key>Minute</key><integer>0</integer></dict>
        <dict><key>Hour</key><integer>17</integer><key>Minute</key><integer>0</integer></dict>
    </array>
    <key>StandardOutPath</key><string>$HOME_DIR/morning.log</string>
    <key>StandardErrorPath</key><string>$HOME_DIR/morning.log</string>
</dict>
</plist>
PLIST
plutil -lint "$PLIST" >/dev/null

cat > "$WEB_PLIST" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>Label</key><string>$WEB_LABEL</string>
    <key>ProgramArguments</key>
    <array>
        <string>$WEB/jobs-web</string>
    </array>
    <key>WorkingDirectory</key><string>$WEB</string>
    <key>EnvironmentVariables</key>
    <dict>
        <key>DOTNET_ROOT</key><string>$DOTNET_DIR</string>
        <key>JOBSEARCH_HOME</key><string>$HOME_DIR</string>
    </dict>
    <key>RunAtLoad</key><true/>
    <key>KeepAlive</key><true/>
    <key>StandardOutPath</key><string>$HOME_DIR/web.log</string>
    <key>StandardErrorPath</key><string>$HOME_DIR/web.log</string>
</dict>
</plist>
PLIST
plutil -lint "$WEB_PLIST" >/dev/null

cat > "$MAIL_PLIST" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>Label</key><string>$MAIL_LABEL</string>
    <key>ProgramArguments</key>
    <array>
        <string>$APP/jobs</string>
        <string>mail</string>
        <string>--quiet</string>
    </array>
    <key>EnvironmentVariables</key>
    <dict>
        <key>DOTNET_ROOT</key><string>$DOTNET_DIR</string>
        <key>JOBSEARCH_HOME</key><string>$HOME_DIR</string>
    </dict>
    <key>StartInterval</key><integer>1800</integer>
    <key>StandardOutPath</key><string>$HOME_DIR/mail.log</string>
    <key>StandardErrorPath</key><string>$HOME_DIR/mail.log</string>
</dict>
</plist>
PLIST
plutil -lint "$MAIL_PLIST" >/dev/null

# Stop the old ones and wait until they're gone, or starting them again fails.
for l in "$LABEL" "$WEB_LABEL" "$MAIL_LABEL"; do
    launchctl bootout "gui/$(id -u)/$l" 2>/dev/null || true
    i=0
    while launchctl print "gui/$(id -u)/$l" >/dev/null 2>&1 && [ $i -lt 50 ]; do sleep 0.2; i=$((i+1)); done
done
launchctl bootstrap "gui/$(id -u)" "$PLIST"
launchctl bootstrap "gui/$(id -u)" "$WEB_PLIST"
launchctl bootstrap "gui/$(id -u)" "$MAIL_PLIST"

echo "Done. Open http://localhost:5317 to see your jobs."
echo "It checks for new jobs at 08:00, 12:00 and 17:00 and for email every 30 minutes, and tells you with a notification."
