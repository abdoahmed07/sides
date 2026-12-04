#!/bin/sh
# Stops the calendar website and removes it from launchd.
# Your events stay in iCloud, and your settings stay in ~/.agenda. Delete that folder yourself if you want them gone.
LABEL="local.agenda.web"
launchctl bootout "gui/$(id -u)/$LABEL" 2>/dev/null || true
rm -f "$HOME/Library/LaunchAgents/$LABEL.plist"
echo "Stopped. Your settings are still in ${AGENDA_HOME:-$HOME/.agenda}."
