#!/bin/sh
# Prepares this machine for running TinyClips from source. On Windows, run it from Git Bash.
#
# macOS: creates a self-signed code-signing certificate, "TinyClips Local Dev", in the login
# keychain. macOS remembers Screen Recording permission for an app's code signature. An ad-hoc
# signed build gets a new signature on every rebuild, so the permission is lost each time and the
# old entries pile up in System Settings. Signed with this certificate, every local build keeps the
# same signature, and the permission you grant once stays. The certificate is only used to sign
# builds on this Mac and is not trusted for anything, so creating it needs no password.
#
# Windows: checks the prerequisites in windows/README.md and changes nothing. `dotnet run`
# registers the Debug app with package identity, so Windows needs no signing certificate.
set -eu

cd "$(dirname "$0")/.."

IDENTITY="TinyClips Local Dev"
BUNDLE_ID="com.tinyclips.app"

usage() {
    cat <<EOF
Usage: scripts/setup-dev.sh [--remove] [--reset-permissions]

macOS:
  (no option)          Create the "$IDENTITY" signing certificate if it is missing.
  --remove             Delete the certificate and its key from the login keychain.
  --reset-permissions  Clear Screen Recording entries for $BUNDLE_ID, so the next launch asks
                       again. Use it once to clean up entries left by ad-hoc signed builds.

Windows (Git Bash): checks the prerequisites; it takes no options.
EOF
}

# --- macOS -------------------------------------------------------------------------------------

has_identity() {
    security find-identity -p codesigning 2>/dev/null | grep -F "\"$IDENTITY\"" >/dev/null
}

create_identity() {
    if has_identity; then
        echo "The \"$IDENTITY\" signing certificate already exists."
        return
    fi

    work=$(mktemp -d)
    trap 'rm -rf "$work"' EXIT
    cat >"$work/cert.cnf" <<EOF
[req]
distinguished_name = dn
x509_extensions = ext
prompt = no
[dn]
CN = $IDENTITY
[ext]
basicConstraints = critical,CA:false
keyUsage = critical,digitalSignature
extendedKeyUsage = critical,codeSigning
EOF
    # The system LibreSSL writes a PKCS#12 file that `security import` can read; newer OpenSSL
    # releases default to an encryption it rejects.
    /usr/bin/openssl req -x509 -newkey rsa:2048 -nodes -days 3650 \
        -keyout "$work/key.pem" -out "$work/cert.pem" -config "$work/cert.cnf" 2>/dev/null
    password=$(/usr/bin/openssl rand -hex 16)
    /usr/bin/openssl pkcs12 -export -name "$IDENTITY" -inkey "$work/key.pem" -in "$work/cert.pem" \
        -out "$work/identity.p12" -passout "pass:$password"
    # Let codesign use the key without asking on each build.
    security import "$work/identity.p12" -k "$HOME/Library/Keychains/login.keychain-db" \
        -P "$password" -T /usr/bin/codesign -T /usr/bin/security >/dev/null

    if ! has_identity; then
        echo "The certificate was imported, but codesign cannot find \"$IDENTITY\"." >&2
        exit 1
    fi
    echo "Created the \"$IDENTITY\" signing certificate in the login keychain (valid 10 years)."
}

remove_identity() {
    if ! has_identity; then
        echo "There is no \"$IDENTITY\" signing certificate."
        return
    fi
    security delete-identity -c "$IDENTITY" "$HOME/Library/Keychains/login.keychain-db" >/dev/null
    echo "Removed the \"$IDENTITY\" signing certificate."
}

setup_macos() {
    remove=false
    reset=false
    for argument in "$@"; do
        case "$argument" in
            --remove) remove=true ;;
            --reset-permissions) reset=true ;;
            *) usage >&2; exit 2 ;;
        esac
    done

    if $remove; then
        remove_identity
    else
        create_identity
    fi
    if $reset; then
        tccutil reset ScreenCapture "$BUNDLE_ID" >/dev/null
        echo "Cleared Screen Recording permission for $BUNDLE_ID; the next launch asks again."
    fi
    if ! $remove; then
        cat <<EOF

scripts/run-macos.sh now signs builds with "$IDENTITY". Grant Screen Recording once when
TinyClips asks, then quit and reopen it; later rebuilds keep the permission.
EOF
    fi
}

# --- Windows -----------------------------------------------------------------------------------

missing=0

report() { # report ok|missing|optional name [fix]
    case "$1" in
        ok) echo "[ok]      $2" ;;
        optional) echo "[missing] $2 (optional): $3" ;;
        *) echo "[missing] $2: $3"; missing=$((missing + 1)) ;;
    esac
}

setup_windows() {
    [ $# -eq 0 ] || { usage >&2; exit 2; }

    # The .NET SDK that global.json selects. Run from the repository root, `dotnet --version`
    # resolves it with global.json's roll-forward rules and fails when no installed SDK matches.
    sdk=$(sed -n 's/.*"version": *"\([^"]*\)".*/\1/p' global.json | head -n 1)
    major=${sdk%%.*}
    if command -v dotnet >/dev/null && resolved=$(dotnet --version 2>/dev/null); then
        report ok ".NET SDK $resolved (global.json: $sdk)"
    else
        report missing ".NET SDK $sdk or a later ${sdk%??}xx patch (global.json)" \
            "install it from https://dotnet.microsoft.com/download/dotnet/$major.0"
    fi

    # Developer Mode, for registering the Debug app with package identity. Keep Git Bash from
    # turning reg.exe's /v switch into a path.
    if MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' reg.exe query \
        'HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock' \
        /v AllowDevelopmentWithoutDevLicense 2>/dev/null | grep -q '0x1'; then
        report ok "Developer Mode"
    else
        report missing "Developer Mode" "turn it on in Settings > System > For developers"
    fi

    # The Windows SDK the projects target. NuGet packages cover `dotnet build`, `dotnet run` and
    # the tests; the installed SDK is only for native and packaging tools.
    program_files_x86=$(printenv 'ProgramFiles(x86)' 2>/dev/null || echo 'C:\Program Files (x86)')
    kits="$(cygpath -u "$program_files_x86")/Windows Kits/10/Include/10.0.26100.0"
    if [ -d "$kits" ]; then
        report ok "Windows SDK 10.0.26100"
    else
        report optional "Windows SDK 10.0.26100" \
            "not needed to build, run or test; for native and packaging tools, install it with Visual Studio Installer or \`winget install Microsoft.WindowsSDK.10.0.26100\`"
    fi

    # The winapp CLI, for packaging and signing MSIX builds.
    if command -v winapp >/dev/null; then
        report ok "winapp CLI"
    else
        report optional "winapp CLI" "\`winget install Microsoft.winappcli --source winget\`"
    fi

    if [ "$missing" -gt 0 ]; then
        echo
        echo "$missing prerequisite(s) missing; see windows/README.md."
        exit 1
    fi
    cat <<EOF

Ready. Run the app with:
  dotnet run --project windows/src/TinyClips.App/TinyClips.App.csproj -c Debug -p:Platform=x64
(use -p:Platform=ARM64 on ARM64 machines)
EOF
}

# -----------------------------------------------------------------------------------------------

case "${1:-}" in
    -h | --help) usage; exit 0 ;;
esac

case "$(uname -s)" in
    Darwin) setup_macos "$@" ;;
    MINGW* | MSYS* | CYGWIN*) setup_windows "$@" ;;
    *) echo "Nothing to set up on $(uname -s)." ;;
esac
