#!/usr/bin/env bash
# A self-test of a read-only AppImage must leave an existing Linux profile alone.
set -euo pipefail
umask 077
packages=$(realpath "${1:-artifacts/linux/packages}")
work=$(mktemp -d /tmp/nma2-profile-check.XXXXXXXX)
trap 'rm -rf -- "$work"' EXIT
export HOME="$work/home" TMPDIR="$work/temp"
export XDG_DATA_HOME="$HOME/data" XDG_CONFIG_HOME="$HOME/config"
export XDG_CACHE_HOME="$HOME/cache" XDG_STATE_HOME="$HOME/state" XDG_RUNTIME_DIR="$HOME/run"
export NMA2_PORTABLE=1
unset NEXUS_API_KEY NMA2_OAUTH_CLIENT_ID DISPLAY WAYLAND_DISPLAY
mkdir -p "$TMPDIR" "$XDG_RUNTIME_DIR"
for base in "$XDG_DATA_HOME" "$XDG_CONFIG_HOME" "$XDG_CACHE_HOME" "$XDG_STATE_HOME" "$HOME/.local/share"; do
    mkdir -p "$base/NMA2"
    printf 'existing profile\n' > "$base/NMA2/marker"
done
printf 'existing session\n' > "$XDG_RUNTIME_DIR/NMA2-sync_file.sync"

snapshot() {
    (cd "$HOME" && find . \( -name 'NMA2*' -o -path '*/NMA2/*' \) -print0 |
        LC_ALL=C sort -z | while IFS= read -r -d '' entry; do
            if [[ -f "$entry" ]]; then sha256sum "$entry"; else printf '%s\n' "$entry"; fi
        done)
}

cd "$packages"
sha256sum --check SHA256SUMS
snapshot > "$work/before"
timeout 120s xvfb-run -a -s "-screen 0 1280x800x24" ./NMA2-*-linux-x64.AppImage --appimage-extract-and-run --self-test
snapshot > "$work/after"
diff -u "$work/before" "$work/after"
shopt -s nullglob
remaining=("$TMPDIR"/nma2-self-test-*)
[[ ${#remaining[@]} -eq 0 ]]
echo 'AppImage self-test left all five profile markers and the session file intact. No temporary profile remains.'
