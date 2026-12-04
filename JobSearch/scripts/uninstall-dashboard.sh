#!/bin/sh
# Stops the dashboard and removes it from launchd.
# The other apps keep running. Its settings stay in ~/.dashboard.
LABEL="local.dashboard.web"
launchctl bootout "gui/$(id -u)/$LABEL" 2>/dev/null || true
rm -f "$HOME/Library/LaunchAgents/$LABEL.plist"
echo "Stopped. Its settings are still in ${DASHBOARD_HOME:-$HOME/.dashboard}."
