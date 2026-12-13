#!/usr/bin/env bash
set -euo pipefail
out="$(realpath -m "$1")"
size="$2"
cols="$(cut -dx -f1 <<< "$size")"
rows="$(cut -dx -f2 <<< "$size")"
mkdir -p "$out/$size"
out="$out/$size"
tmp="$(mktemp -d /tmp/csf-kitty.XXXXXX)"
chmod 700 "$tmp"
pid=""
cleanup() {
  if [[ -n "$pid" ]]; then kill "$pid" 2>/dev/null || true; wait "$pid" 2>/dev/null || true; fi
  rm -rf "$tmp"
}
trap cleanup EXIT
export CSF_KITTY_SYNTHETIC=1 CSF_KITTY_TEST_OUTPUT="$out"
export CSF_KITTY_TEST_SOCKET="$tmp/kitty.sock" CSF_KITTY_TEST_COLS="$cols" CSF_KITTY_TEST_ROWS="$rows"
rm -f "$out/exit-code"
kitty --config NONE -o allow_remote_control=socket-only -o remember_window_size=no \
  -o "initial_window_width=$cols"c -o "initial_window_height=$rows"c \
  --listen-on "unix:$CSF_KITTY_TEST_SOCKET" \
  dotnet tools/KittyCaptureRestore.Integration/bin/Release/net10.0/KittyCaptureRestore.Integration.dll \
  >"$out/kitty.log" 2>&1 &
pid=$!
for ((i=0;i<1200;i++)); do
  if [[ -f "$out/exit-code" ]]; then exit "$(cat "$out/exit-code")"; fi
  if ! kill -0 "$pid" 2>/dev/null; then break; fi
  sleep .1
done
echo "Integration did not produce an exit code" >&2
exit 1
