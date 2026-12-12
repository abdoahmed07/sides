#!/bin/sh
# Stops the Hifz tracker that the dashboard shows and removes it from launchd.
# Your Hifz progress isn't here: it's on your phone and in your Hifz account.
for LABEL in local.hifz.web local.hifz.hear local.hifz.whisper; do
  launchctl bootout "gui/$(id -u)/$LABEL" 2>/dev/null || true
  rm -f "$HOME/Library/LaunchAgents/$LABEL.plist"
done
rm -rf "${HIFZ_HOME:-$HOME/.hifz}"
echo "Stopped and removed."
