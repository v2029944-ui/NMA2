#!/usr/bin/env bash
# Use a separate Linux home for every test process. The unpackaged test host
# contains a file called NMA2, so the portable data directory cannot live there.
set -euo pipefail
umask 077
root=$(mktemp -d)
trap 'rm -rf -- "$root"' EXIT
export NUGET_PACKAGES="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
export HOME="$root/home" TMPDIR="$root/tmp" XDG_RUNTIME_DIR="$root/run"
export XDG_CONFIG_HOME="$HOME/.config" XDG_DATA_HOME="$HOME/.local/share"
export XDG_STATE_HOME="$HOME/.local/state" XDG_CACHE_HOME="$HOME/.cache"
export DOTNET_CLI_HOME="$HOME" DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1
mkdir -p "$HOME" "$TMPDIR" "$XDG_RUNTIME_DIR" "$XDG_CONFIG_HOME" "$XDG_DATA_HOME" "$XDG_STATE_HOME" "$XDG_CACHE_HOME"
unset NMA2_PORTABLE NEXUS_API_KEY NMA2_OAUTH_CLIENT_ID NMA2_KEYRING_LAB
unset DISPLAY WAYLAND_DISPLAY DBUS_SESSION_BUS_ADDRESS DBUS_STARTER_ADDRESS DBUS_STARTER_BUS_TYPE
unset GNOME_KEYRING_CONTROL GNOME_KEYRING_PID
export GSETTINGS_BACKEND=memory
if [[ $1 == --keyring ]]; then
    shift
    dbus-run-session -- bash -euo pipefail -c '
        printf %s "disposable-test-session" | gnome-keyring-daemon --unlock --components=secrets >/dev/null
        gnome-keyring-daemon --start --components=secrets >/dev/null
        export NMA2_KEYRING_LAB=dbus-test-session
        exec "$@"
    ' nma2-keyring "$@"
else
    "$@"
fi
