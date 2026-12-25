#!/bin/sh
# Stops Jarvis and removes it from launchd. The dashboard's home page then only shows the day.
# Your notes, thoughts and websites stay in ~/.jarvis. Delete that folder yourself if you want them gone.
LABEL="local.jarvis.web"
launchctl bootout "gui/$(id -u)/$LABEL" 2>/dev/null || true
rm -f "$HOME/Library/LaunchAgents/$LABEL.plist"
echo "Stopped. Your notes and settings are still in ${JARVIS_HOME:-$HOME/.jarvis}."
