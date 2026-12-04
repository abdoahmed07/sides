#!/bin/sh
# Stops the inbox website and removes it from launchd.
# Your settings and saved email in ~/.inbox stay. Delete that folder yourself if you want them gone.
LABEL="local.inbox.web"
launchctl bootout "gui/$(id -u)/$LABEL" 2>/dev/null || true
rm -f "$HOME/Library/LaunchAgents/$LABEL.plist"
echo "Stopped. Your email and settings are still in ${INBOX_HOME:-$HOME/.inbox}."
