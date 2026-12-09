#!/bin/sh
# Builds the Hifz tracker (../HifzTracker) for the dashboard and keeps it running
# at http://127.0.0.1:5320/apps/hifz (it starts with the Mac). The dashboard shows
# it from its own address, so the phone keeps you signed in to Hifz. A site from
# another address inside the dashboard loses its sign-in on the iPhone.
# Run it again after changing HifzTracker. Undo with scripts/uninstall-hifz.sh.
set -e
cd "$(dirname "$0")/.."

SRC="$(cd ../HifzTracker && pwd)"
HOME_DIR="${HIFZ_HOME:-$HOME/.hifz}"
BUILD="$HOME_DIR/build"
APP="$HOME_DIR/app"
LABEL="local.hifz.web"
PLIST="$HOME/Library/LaunchAgents/$LABEL.plist"
NODE="$(command -v node)"

# A copy of the source, so building never touches the HifzTracker folder.
echo "Copying $SRC"
mkdir -p "$BUILD"
rsync -a --delete --exclude node_modules --exclude .next --exclude out --exclude .git \
  --exclude recordings --exclude tsconfig.tsbuildinfo "$SRC/" "$BUILD/"

echo "Building into $APP"
cd "$BUILD"
# A fresh build each time: Turbopack's cache has kept old CSS after globals.css changed.
rm -rf .next
pnpm install --frozen-lockfile --prefer-offline --silent
HIFZ_BASE_PATH=/apps/hifz pnpm build >"$HOME_DIR/build.log" 2>&1 || { tail -30 "$HOME_DIR/build.log"; exit 1; }

# The standalone server needs its static files and public folder next to it.
SERVER="$(find .next/standalone -name server.js -not -path '*/node_modules/*' | head -1)"
rm -rf "$APP"
cp -R "$(dirname "$SERVER")" "$APP"
cp -R .next/static "$APP/.next/static"
cp -R public "$APP/public"
[ -f .env.local ] && cp .env.local "$APP/.env.local"

mkdir -p "$HOME/Library/LaunchAgents"
cat > "$PLIST" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>Label</key><string>$LABEL</string>
    <key>ProgramArguments</key>
    <array>
        <string>$NODE</string>
        <string>$APP/server.js</string>
    </array>
    <key>WorkingDirectory</key><string>$APP</string>
    <key>EnvironmentVariables</key>
    <dict>
        <key>PORT</key><string>5320</string>
        <key>HOSTNAME</key><string>127.0.0.1</string>
        <key>NODE_ENV</key><string>production</string>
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

echo "Done. In ~/.dashboard/settings.json, Hifz's url is http://127.0.0.1:5320/apps/hifz"
