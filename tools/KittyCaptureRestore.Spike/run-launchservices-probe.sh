#!/usr/bin/env bash
set -euo pipefail
out="$(mkdir -p "$1"; cd "$1"; pwd)"
here="$(cd "$(dirname "$0")"; pwd)"
rm -f "$out/kitty-pty-env.txt" "$out/pty-control-result.json" "$out/kitty-launchservices.log"
/usr/bin/open -n -g -a /Applications/Kitty.app --args \
  --config NONE -o allow_remote_control=no -o remember_window_size=no \
  -o font_family=Menlo -o font_size=11 -o initial_window_width=80c \
  -o initial_window_height=24c -o shell_integration=disabled \
  /bin/bash "$here/pty-remote-probe.sh" "$out"
for ((i=0;i<100;i++)); do
  [[ -f "$out/pty-control-result.json" ]] && break
  sleep .1
done
if [[ ! -f "$out/pty-control-result.json" ]]; then
  echo "ERROR: LaunchServices Kitty probe did not finish" | tee "$out/kitty-launchservices.log"
  exit 1
fi
cat "$out/kitty-pty-env.txt"
cat "$out/pty-control-result.json"
parent_pid="$(sed -n 's/^KITTY_PARENT_PID=//p' "$out/kitty-pty-env.txt")"
parent_process="$(sed -n 's/^KITTY_PARENT_PROCESS=//p' "$out/kitty-pty-env.txt")"
if [[ "$parent_process" == *kitty* ]] && kill -0 "$parent_pid" 2>/dev/null; then
  kill "$parent_pid" 2>/dev/null || true
fi
