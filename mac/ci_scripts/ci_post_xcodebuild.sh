#!/bin/bash
set -euo pipefail

if [[ "${CI_XCODEBUILD_ACTION:-}" == archive && "${CI_XCODEBUILD_EXIT_CODE:-}" == 0 ]]; then
  bash "$(dirname "$0")/upload-sentry-dsyms.sh" "${CI_ARCHIVE_PATH:?Xcode Cloud did not provide the archive path}"
fi
