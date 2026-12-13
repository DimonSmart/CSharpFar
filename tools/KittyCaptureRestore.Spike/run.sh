#!/usr/bin/env bash
set -euo pipefail
out="$(mkdir -p "$1"; cd "$1"; pwd)"
here="$(cd "$(dirname "$0")"; pwd)"
export LC_ALL=en_US.UTF-8
export LIBGL_ALWAYS_SOFTWARE=1
tmp="$(mktemp -d)"
chmod 700 "$tmp"
pid=""
cleanup() {
  if [[ -n "$pid" ]]; then kill "$pid" 2>/dev/null || true; wait "$pid" 2>/dev/null || true; fi
  rm -rf "$tmp"
}
trap cleanup EXIT
{
  uname -a
  kitty --version
  dotnet --info
  echo "DISPLAY=$DISPLAY"
} > "$out/environment.txt" 2>&1
options=()
if [[ "$(uname)" == Linux ]]; then options+=(-o linux_display_server=x11); fi
status=0
for size in 80x24 120x40 200x60; do
  cols="${size%x*}"; rows="${size#*x}"
  dir="$out/$size"; mkdir -p "$dir"
  sock="$tmp/k-$size"
  export SPIKE_SOCKET="$sock" SPIKE_OUTPUT="$dir" SPIKE_COLS="$cols" SPIKE_ROWS="$rows"
  kitty --config NONE "${options[@]}" -o allow_remote_control=socket-only \
    -o "initial_window_width=${cols}c" -o "initial_window_height=${rows}c" \
    -o remember_window_size=no -o font_family="DejaVu Sans Mono" -o font_size=11 \
    -o window_padding_width=0 -o window_margin_width=0 -o cursor_blink_interval=0 \
    -o scrollback_lines=2000 -o foreground=#dddddd -o background=#101010 \
    -o shell_integration=disabled --listen-on "unix:$sock" \
    dotnet "$here/bin/Release/net10.0/KittyCaptureRestore.Spike.dll" \
    > "$dir/kitty.log" 2>&1 &
  pid=$!
  ready=0
  for ((i=0;i<100;i++)); do
    if [[ -f "$dir/exit-code" ]]; then ready=1; break; fi
    if [[ -S "$sock" ]] && kitten @ --to "unix:$sock" ls > "$dir/windows.json" 2>/dev/null; then ready=1; break; fi
    kill -0 "$pid" 2>/dev/null || break
    sleep .1
  done
  if [[ "$ready" != 1 ]]; then echo "ERROR: Kitty remote control never became ready" >> "$dir/kitty.log"; status=1
  else
    for ((i=0;i<2400;i++)); do
      [[ -f "$dir/exit-code" ]] && break
      kill -0 "$pid" 2>/dev/null || break
      sleep .1
    done
    if [[ ! -f "$dir/exit-code" ]] || [[ "$(cat "$dir/exit-code")" != 0 ]]; then status=1; fi
  fi
  kill "$pid" 2>/dev/null || true; wait "$pid" 2>/dev/null || true; pid=""
done
exit "$status"
