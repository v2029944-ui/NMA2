#!/usr/bin/env bash
# Run the application's existing --self-test in two fresh, disposable installs.
set -euo pipefail
base=$(realpath "${1:-artifacts/linux/packages}")
work=$(mktemp -d)
export HOME="$work/home"
export XDG_CONFIG_HOME="$HOME/.config"
export XDG_DATA_HOME="$HOME/.local/share"
export XDG_CACHE_HOME="$HOME/.cache"
export XDG_STATE_HOME="$HOME/.local/state"
export XDG_RUNTIME_DIR="$work/run"
mkdir -p -m 700 "$HOME" "$XDG_RUNTIME_DIR" "$work/unpacked"
unset NEXUS_API_KEY NMA2_OAUTH_CLIENT_ID DISPLAY WAYLAND_DISPLAY
cd "$base"
sha256sum --check SHA256SUMS
unzip -q NMA2-*-linux-x64.zip -d "$work/unpacked"
cd "$work/unpacked"
./runtimes/linux-x64/native/7zz i > "$work/7zip.txt"
timeout 120s xvfb-run -a -s "-screen 0 1280x800x24" ./nma2-app --self-test

# Avalonia 11 presents X11 windows on Wayland via XWayland.
export WAYLAND_DISPLAY=nma2-wayland
weston --backend=headless-backend.so --socket="$WAYLAND_DISPLAY" --idle-time=0 \
    --width=1280 --height=800 --log="$work/weston.log" &
compositor=$!
xserver=''
finish() {
    if [[ -n $xserver ]]; then kill "$xserver" 2>/dev/null || true; fi
    kill "$compositor" 2>/dev/null || true
}
trap finish EXIT
for ((n=0; n<100; n++)); do
    [[ -S $XDG_RUNTIME_DIR/$WAYLAND_DISPLAY ]] && break
    sleep .1
done
if [[ ! -S $XDG_RUNTIME_DIR/$WAYLAND_DISPLAY ]]; then
    cat "$work/weston.log"
    exit 1
fi
Xwayland -displayfd 3 -noreset -nolisten tcp 3>"$work/display" &
xserver=$!
for ((n=0; n<100; n++)); do
    [[ -s $work/display ]] && break
    sleep .1
done
[[ -s $work/display ]]
DISPLAY=":$(<"$work/display")"
export DISPLAY
cd "$work"
timeout 120s "$base"/NMA2-*-linux-x64.AppImage --appimage-extract-and-run --self-test
