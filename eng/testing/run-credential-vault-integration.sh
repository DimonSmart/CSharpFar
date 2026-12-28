#!/usr/bin/env bash
# Disposable Linux CI runner only; never uses the desktop's existing keyring.
set -euo pipefail
root="$(mktemp -d)"
trap 'rm -rf "$root"' EXIT
if ! command -v gnome-keyring-daemon >/dev/null || ! command -v dbus-run-session >/dev/null ||
   ! command -v gdbus >/dev/null || ! ldconfig -p | grep "libsecret-1.so.0" >/dev/null; then
    sudo apt-get update -qq
    sudo apt-get install -y gnome-keyring dbus libsecret-1-0 libglib2.0-bin
fi
export HOME="$root/home" XDG_DATA_HOME="$root/data" XDG_CONFIG_HOME="$root/config"
export XDG_RUNTIME_DIR="$root/run" XDG_CACHE_HOME="$root/cache"
mkdir -p "$HOME" "$XDG_DATA_HOME" "$XDG_CONFIG_HOME" "$XDG_RUNTIME_DIR" "$XDG_CACHE_HOME"
chmod 700 "$XDG_RUNTIME_DIR"
unset GNOME_KEYRING_CONTROL DBUS_SESSION_BUS_ADDRESS
# Test the unavailable-service scenario in a separate test process.
DBUS_SESSION_BUS_ADDRESS="unix:path=$root/nonexistent-bus" CSHARPFAR_CREDENTIAL_UNAVAILABLE=1 \
    dotnet test tests/CSharpFar.Tests/CSharpFar.Tests.csproj --configuration Release --no-build \
    --filter FullyQualifiedName~LinuxNativeUnavailableVaultDoesNotReturnOrCreatePlaintext
# The test keyring's unlock password is synthetic; no real login/keyring is used.
dbus-run-session -- bash -euc '
    printf "temporary-integration-keyring" | gnome-keyring-daemon --unlock --components=secrets --foreground &
    daemon=$!
    trap "kill $daemon 2>/dev/null || true; wait $daemon 2>/dev/null || true" EXIT
    gdbus wait --session --timeout 15 org.freedesktop.secrets
    # --unlock creates the login keyring. Make it the default in this isolated
    # test session if the distribution did not set the alias automatically.
    for attempt in {1..10}; do
        if gdbus call --session --dest org.freedesktop.secrets \
            --object-path /org/freedesktop/secrets --method org.freedesktop.Secret.Service.SetAlias \
            default /org/freedesktop/secrets/collection/login; then
            break
        fi
        if [[ "$attempt" == 10 ]]; then exit 1; fi
        sleep 1
    done
    CSHARPFAR_CREDENTIAL_INTEGRATION=1 \
        dotnet test tests/CSharpFar.Tests/CSharpFar.Tests.csproj --configuration Release --no-build \
        --filter FullyQualifiedName~NativeVaultRoundtripAndLegacyMigration
'
