#!/bin/bash
set -euo pipefail

: "${SENTRY_AUTH_TOKEN:?Set SENTRY_AUTH_TOKEN in the release workflow}"
dsyms="${1:?Pass the path to the Xcode archive}/dSYMs"
if [[ ! -d "$dsyms" ]] || [[ -z "$(find "$dsyms" -type d -name '*.dSYM' -print -quit)" ]]; then
  echo "error: The archive does not contain any dSYMs: $dsyms" >&2
  exit 1
fi

cli_dir="$(mktemp -d)"
trap 'rm -f "$cli_dir/sentry-cli"; rmdir "$cli_dir"' EXIT
cli="$cli_dir/sentry-cli"
curl --fail --silent --show-error --location --retry 3 \
  https://github.com/getsentry/sentry-cli/releases/download/3.8.4/sentry-cli-Darwin-universal \
  --output "$cli"
printf '%s  %s\n' 'b13d1efc827ba06b202e539c44e3ba3633b9b3f028e415de3392f320225ed91b' "$cli" | shasum -a 256 --check
chmod +x "$cli"
"$cli" debug-files upload --org refractored-llc --project tiny-clips-mac --type dsym --wait "$dsyms"
