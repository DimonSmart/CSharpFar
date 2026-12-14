#!/usr/bin/env bash
set -euo pipefail
out="$(mkdir -p "$1"; cd "$1"; pwd)"
size="$2"
cols="$(cut -dx -f1 <<< "$size")"
rows="$(cut -dx -f2 <<< "$size")"
mkdir -p "$out/$size"
out="$out/$size"
tmp="$(mktemp -d /tmp/csf-kitty.XXXXXX)"
chmod 700 "$tmp"
pid=""
cleanup() {
  if [[ -n "$pid" ]]; then
    kill "$pid" 2>/dev/null || true
    for _ in {1..20}; do kill -0 "$pid" 2>/dev/null || break; sleep .1; done
    kill -KILL "$pid" 2>/dev/null || true
    wait "$pid" 2>/dev/null || true
  fi
  rm -rf "$tmp"
}
trap cleanup EXIT
export CSF_KITTY_SYNTHETIC=1 CSF_KITTY_TEST_OUTPUT="$out"
export CSF_KITTY_TEST_SOCKET="$tmp/kitty.sock" CSF_KITTY_TEST_COLS="$cols" CSF_KITTY_TEST_ROWS="$rows"
rm -f "$out/exit-code" "$out/report.md"
export KITTY_CONFIG_DIRECTORY="$tmp/config"
mkdir -p "$KITTY_CONFIG_DIRECTORY"
cp tools/KittyCaptureRestore.Integration/csharpfar_viewport.py "$KITTY_CONFIG_DIRECTORY/"
args=(--config NONE -o pixel_scroll=no)
font="Menlo"
if [[ "$(uname)" == Linux ]]; then
  args+=(-o linux_display_server=x11)
  font="DejaVu Sans Mono"
fi
kitty "${args[@]}" -o allow_remote_control=socket-only -o remember_window_size=no \
  -o "initial_window_width=${cols}c" -o "initial_window_height=${rows}c" \
  -o "font_family=$font" -o font_size=11 -o window_padding_width=0 -o window_margin_width=0 \
  -o cursor_blink_interval=0 -o shell_integration=disabled \
  --listen-on "unix:$CSF_KITTY_TEST_SOCKET" \
  dotnet tools/KittyCaptureRestore.Integration/bin/Release/net10.0/KittyCaptureRestore.Integration.dll \
  >"$out/kitty.log" 2>&1 &
pid=$!
for ((i=0;i<1200;i++)); do
  if [[ -f "$out/exit-code" ]]; then
    cat "$out/report.md"
    exit "$(cat "$out/exit-code")"
  fi
  if ! kill -0 "$pid" 2>/dev/null; then break; fi
  sleep .1
done
echo "Integration did not produce an exit code" >&2
exit 1
