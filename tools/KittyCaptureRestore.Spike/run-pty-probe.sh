#!/usr/bin/env bash
set -euo pipefail
out="$(mkdir -p "$1"; cd "$1"; pwd)"
here="$(cd "$(dirname "$0")"; pwd)"
rm -f "$out/kitty-pty-env.txt" "$out/pty-control-result.json" "$out/kitty-pty.log"
tmp="$(mktemp -d)"
chmod 700 "$tmp"
pid=""
cleanup() {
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
  rm -rf "$tmp"
}
trap cleanup EXIT
kitty --config NONE -o allow_remote_control=no -o remember_window_size=no \
  -o font_family=Menlo -o font_size=11 -o initial_window_width=80c \
  -o initial_window_height=24c -o shell_integration=disabled \
  /bin/bash "$here/pty-remote-probe.sh" "$out" > "$out/kitty-pty.log" 2>&1 &
pid=$!
for ((k=0;k<100;k++)); do
  [[ -f "$out/pty-control-result.json" ]] && break
  kill -0 "$pid" 2>/dev/null || break
  sleep .1
done
if [[ ! -f "$out/pty-control-result.json" ]]; then
  echo "ERROR: private PTY-only probe did not finish" >> "$out/kitty-pty.log"
  exit 1
fi
cat "$out/kitty-pty-env.txt"
cat "$out/pty-control-result.json"
