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

# Whisper large-v3-turbo on the Mac's graphics chip (whisper.cpp), at 127.0.0.1:5321: a second opinion on
# each phrase, alongside the letter model below. A word either of them heard right counts as right (a room
# with other voices confuses each in different places). About 900 MB, downloaded once.
WHISPER_PORT=5321
WHISPER_MODEL="$HOME_DIR/whisper/ggml-large-v3-turbo-q8_0.bin"
WHISPER_LABEL="local.hifz.whisper"
WHISPER_PLIST="$HOME/Library/LaunchAgents/$WHISPER_LABEL.plist"
command -v whisper-server >/dev/null || brew install whisper.cpp
if [ ! -s "$WHISPER_MODEL" ]; then
  echo "Downloading Whisper (about 900 MB, once)"
  mkdir -p "$(dirname "$WHISPER_MODEL")"
  curl -fL --progress-bar -o "$WHISPER_MODEL.part" \
    https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo-q8_0.bin
  mv "$WHISPER_MODEL.part" "$WHISPER_MODEL"
fi

mkdir -p "$HOME/Library/LaunchAgents"
# Interactive (here and for the letter model): launchd otherwise runs agents as background daemons, at
# about half the speed (the letter model took 1.6 s for a 12 s phrase instead of 0.83 s).
cat > "$WHISPER_PLIST" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>Label</key><string>$WHISPER_LABEL</string>
    <key>ProgramArguments</key>
    <array>
        <string>$(command -v whisper-server)</string>
        <string>-m</string><string>$WHISPER_MODEL</string>
        <string>--host</string><string>127.0.0.1</string>
        <string>--port</string><string>$WHISPER_PORT</string>
        <string>-l</string><string>ar</string>
        <string>-nt</string>
    </array>
    <key>RunAtLoad</key><true/>
    <key>KeepAlive</key><true/>
    <key>ProcessType</key><string>Interactive</string>
    <key>StandardOutPath</key><string>$HOME_DIR/whisper.log</string>
    <key>StandardErrorPath</key><string>$HOME_DIR/whisper.log</string>
</dict>
</plist>
PLIST
plutil -lint "$WHISPER_PLIST" >/dev/null
launchctl bootout "gui/$(id -u)/$WHISPER_LABEL" 2>/dev/null || true
i=0
while launchctl print "gui/$(id -u)/$WHISPER_LABEL" >/dev/null 2>&1 && [ $i -lt 50 ]; do sleep 0.2; i=$((i+1)); done
launchctl bootstrap "gui/$(id -u)" "$WHISPER_PLIST"

# The Quran model for Recite: a letter model (wav2vec2 trained on Quran recitation) on the Mac's CPU, at
# 127.0.0.1:5322, which checks each word against the page, run by HifzTracker/scripts/hear-server.mjs. The app reaches it through its own /api/hear.
# About 240 MB, downloaded once, with onnxruntime-node next to it. Each phrase you recite is kept in
# ~/.hifz/heard (audio and what was heard), and what was marked in each recitation, to make the checking
# better on your own voice. It stays on this Mac; delete the folder any time.
HEAR_PORT=5322
HEAR="$HOME_DIR/ctc"
HEAR_LABEL="local.hifz.hear"
HEAR_PLIST="$HOME/Library/LaunchAgents/$HEAR_LABEL.plist"
HEAR_FROM=https://huggingface.co/mostafanewir70/quran-recitation-ctc-onnx/resolve/main
mkdir -p "$HEAR/onnx"
for f in vocab.json onnx/model_q4.onnx; do
  if [ ! -s "$HEAR/$f" ]; then
    echo "Downloading the Quran model: $f (about 240 MB in all, once)"
    curl -fL --progress-bar -C - -o "$HEAR/$f.part" "$HEAR_FROM/$f"
    mv "$HEAR/$f.part" "$HEAR/$f"
  fi
done
if [ ! -d "$HEAR/node_modules/onnxruntime-node" ]; then
  [ -f "$HEAR/package.json" ] || echo '{ "private": true }' >"$HEAR/package.json"
  (cd "$HEAR" && pnpm add onnxruntime-node@1.30.0 --prefer-offline --silent)
fi
cp "$SRC/scripts/hear-server.mjs" "$HEAR/hear-server.mjs"

mkdir -p "$HOME/Library/LaunchAgents"
cat > "$HEAR_PLIST" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>Label</key><string>$HEAR_LABEL</string>
    <key>ProgramArguments</key>
    <array>
        <string>$NODE</string>
        <string>$HEAR/hear-server.mjs</string>
        <string>$HEAR</string>
        <string>$HEAR_PORT</string>
    </array>
    <key>RunAtLoad</key><true/>
    <key>KeepAlive</key><true/>
    <key>ProcessType</key><string>Interactive</string>
    <key>StandardOutPath</key><string>$HOME_DIR/hear.log</string>
    <key>StandardErrorPath</key><string>$HOME_DIR/hear.log</string>
</dict>
</plist>
PLIST
plutil -lint "$HEAR_PLIST" >/dev/null
launchctl bootout "gui/$(id -u)/$HEAR_LABEL" 2>/dev/null || true
i=0
while launchctl print "gui/$(id -u)/$HEAR_LABEL" >/dev/null 2>&1 && [ $i -lt 50 ]; do sleep 0.2; i=$((i+1)); done
launchctl bootstrap "gui/$(id -u)" "$HEAR_PLIST"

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
        <key>HIFZ_HEAR_URL</key><string>http://127.0.0.1:$HEAR_PORT</string>
        <key>HIFZ_WHISPER_URL</key><string>http://127.0.0.1:$WHISPER_PORT</string>
        <key>HIFZ_HEARD_DIR</key><string>$HOME_DIR/heard</string>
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
