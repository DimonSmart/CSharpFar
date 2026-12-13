#!/usr/bin/env bash
set -euo pipefail
out="$(mkdir -p "$1"; cd "$1"; pwd)"
here="$(cd "$(dirname "$0")"; pwd)"
export LC_ALL=en_US.UTF-8
if [[ "$(uname)" == Linux ]]; then
  export LIBGL_ALWAYS_SOFTWARE=1
  font="DejaVu Sans Mono"
else
  unset LIBGL_ALWAYS_SOFTWARE || true
  font="Menlo"
fi
tmp="$(mktemp -d)"
chmod 700 "$tmp"
if [[ "$(uname)" == Darwin ]]; then
  swiftc -O "$here/MacVisualEvidence.swift" -o "$tmp/mac-visual-evidence"
  export SPIKE_VISUAL_TOOL="$tmp/mac-visual-evidence"
fi
pid=""
stop_kitty() {
  if [[ -n "$pid" ]]; then
    kill "$pid" 2>/dev/null || true
    for ((k=0;k<20;k++)); do
      kill -0 "$pid" 2>/dev/null || break
      sleep .1
    done
    kill -KILL "$pid" 2>/dev/null || true
    wait "$pid" 2>/dev/null || true
    pid=""
  fi
}
cleanup() { stop_kitty; rm -rf "$tmp"; }
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
{
  echo "kernel=$(uname -s) $(uname -r) $(uname -m)"
  echo "architecture=$(uname -m)"
  if [[ "$(uname)" == Darwin ]]; then
    sw_vers
    system_profiler SPHardwareDataType 2>/dev/null | rg 'Model Name:|Chip:|Total Number of Cores:|Memory:'
    system_profiler SPDisplaysDataType 2>/dev/null | rg 'Chipset Model:|Total Number of Cores:|Metal:' || true
    "$SPIKE_VISUAL_TOOL" display-info
    echo "kitty_path=$(command -v kitty)"
    echo "kitten_path=$(command -v kitten)"
    echo "font=Menlo; size=11pt"
  else
    echo "DISPLAY=${DISPLAY:-}"
    echo "kitty_path=$(command -v kitty)"
    echo "kitten_path=$(command -v kitten)"
    echo "font=DejaVu Sans Mono; size=11pt"
  fi
  kitty --version
  kitten --version
  dotnet --info
} > "$out/environment.txt" 2>&1
kitty_args=(--config NONE)
if [[ "$(uname)" == Linux ]]; then kitty_args+=(-o linux_display_server=x11); fi
status=0
shift
if [[ $# == 0 ]]; then set -- 80x24 120x40 200x60; fi
for size in "$@"; do
  cols="${size%x*}"; rows="${size#*x}"
  dir="$out/$size"; rm -rf "$dir"; mkdir -p "$dir"
  rm -f "$dir/exit-code" "$dir/progress.log"
  sock="$tmp/k-$size"
  export SPIKE_SOCKET="$sock" SPIKE_OUTPUT="$dir" SPIKE_COLS="$cols" SPIKE_ROWS="$rows"
  echo "Starting Kitty $size"
  kitty "${kitty_args[@]}" -o allow_remote_control=socket-only \
    -o "initial_window_width=${cols}c" -o "initial_window_height=${rows}c" \
    -o remember_window_size=no -o "font_family=$font" -o font_size=11 \
    -o window_padding_width=0 -o window_margin_width=0 -o cursor_blink_interval=0 \
    -o scrollback_lines=2000 -o foreground=#dddddd -o background=#101010 \
    -o shell_integration=disabled --listen-on "unix:$sock" \
    dotnet "$here/bin/Release/net10.0/KittyCaptureRestore.Spike.dll" \
    > "$dir/kitty.log" 2>&1 &
  pid=$!
  start=$SECONDS
  limit="${SPIKE_MAX_SECONDS:-120}"
  # The child checks the targeted remote-control connection itself.
  # No unbounded kitten subprocess or wait for a live GUI process.
  while [[ ! -f "$dir/exit-code" ]] && kill -0 "$pid" 2>/dev/null && (( SECONDS-start < limit )); do
    sleep .25
  done
  if [[ ! -f "$dir/exit-code" ]]; then
    echo "ERROR: Kitty $size exited early or exceeded ${limit}s" | tee -a "$dir/progress.log"
    printf '\n**ERROR:** probe did not finish within watchdog budget or Kitty exited early.\n' >> "$dir/report.md"
    status=1
  elif [[ "$(cat "$dir/exit-code")" != 0 ]]; then
    status=1
  fi
  stop_kitty
  if [[ -f "$dir/progress.log" ]]; then tail -n 40 "$dir/progress.log"; fi
  if [[ -f "$dir/report.md" ]]; then cat "$dir/report.md"; fi
  tail -n 20 "$dir/kitty.log"
done
exit "$status"
