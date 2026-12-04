#!/bin/sh
# Stops the website, the morning check and the email check. Your settings and saved ads in ~/.jobsearch stay.
for LABEL in local.jobsearch.morning local.jobsearch.web local.jobsearch.mail; do
    launchctl bootout "gui/$(id -u)/$LABEL" 2>/dev/null || true
    rm -f "$HOME/Library/LaunchAgents/$LABEL.plist"
done
echo "The website, the morning check and the email check are off. Settings and saved ads are still in ~/.jobsearch."
