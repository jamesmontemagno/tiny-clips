#!/bin/sh
set -eu

cd "$(dirname "$0")/.."

require_stopped_app() {
    if pgrep -u "$(id -u)" -x TinyClips >/dev/null; then
        echo "TinyClips is already running. Finish any recording, save your work, and quit TinyClips before using Run macOS again (including any installed copy)." >&2
        exit 1
    else
        status=$?
        if [ "$status" -ne 1 ]; then
            echo "Could not check whether TinyClips is running (pgrep exited with $status)." >&2
            exit "$status"
        fi
    fi
}

# Sign with the local certificate from scripts/setup-dev.sh when it exists, so Screen Recording
# permission survives rebuilds; otherwise sign ad hoc.
signing_identity() {
    if security find-identity -p codesigning 2>/dev/null | grep -F '"TinyClips Local Dev"' >/dev/null; then
        echo "TinyClips Local Dev"
    else
        echo "-"
    fi
}

require_stopped_app
identity=$(signing_identity)
if [ "$identity" = "-" ]; then
    echo "Signing ad hoc: Screen Recording permission resets on every rebuild. Run scripts/setup-dev.sh once to keep it." >&2
fi
xcodebuild build -project mac/TinyClips.xcodeproj -scheme TinyClips \
    -configuration Debug -derivedDataPath .build/copilot-macos \
    CODE_SIGN_IDENTITY="$identity" CODE_SIGN_STYLE=Manual
require_stopped_app
open .build/copilot-macos/Build/Products/Debug/TinyClips.app
