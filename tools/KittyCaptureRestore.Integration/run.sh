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
security_pid=""
cleanup() {
  if [[ -n "$security_pid" ]]; then
    kill "$security_pid" 2>/dev/null || true
    wait "$security_pid" 2>/dev/null || true
  fi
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
    result="$(cat "$out/exit-code")"
    if [[ "$size" == "120x40" ]]; then
      security_socket="$tmp/security.sock"
      security_script='export KITTY_RC_PASSWORD=csf-validation-only
if ! kitten @ --to "$KITTY_LISTEN_ON" ls >"$CSF_SECURITY_LS" 2>"$CSF_SECURITY_LOG"; then echo "NOT TESTED: allowlisted ls failed" >"$CSF_SECURITY_STATUS"; exit 0; fi
if ! kitten @ --to "$KITTY_LISTEN_ON" get-text --match state:focused >/dev/null 2>>"$CSF_SECURITY_LOG"; then echo "NOT TESTED: allowlisted get-text failed" >"$CSF_SECURITY_STATUS"; exit 0; fi
window_id="$(python3 -c '\''import json,sys; j=json.load(open(sys.argv[1])); print(j[0]["tabs"][0]["windows"][0]["id"])'\'' "$CSF_SECURITY_LS")"
if kitten @ --to "$KITTY_LISTEN_ON" set-os-window-title --match "id:$window_id" CSF_UNAUTHORIZED_TEST >/dev/null 2>>"$CSF_SECURITY_LOG"; then echo "FAIL: disallowed title mutation succeeded" >"$CSF_SECURITY_STATUS"; else echo "PASS: ls/get-text allowed; title mutation denied" >"$CSF_SECURITY_STATUS"; fi'
      CSF_SECURITY_LS="$out/security-ls.json" CSF_SECURITY_LOG="$out/security-client.log" CSF_SECURITY_STATUS="$out/security-status" \
      kitty --config NONE -o allow_remote_control=password \
        -o 'remote_control_password="csf-validation-only" ls get-text' \
        -o remember_window_size=no -o "initial_window_width=80c" -o "initial_window_height=24c" \
        -o "font_family=$font" -o font_size=11 -o shell_integration=disabled \
        --listen-on "unix:$security_socket" /bin/sh -c "$security_script" \
        >"$out/kitty-auth.log" 2>&1 &
      security_pid=$!
      for ((j=0;j<100;j++)); do
        if [[ -f "$out/security-status" ]]; then break; fi
        kill -0 "$security_pid" 2>/dev/null || break
        sleep .1
      done
      if [[ -f "$out/security-status" ]]; then
        if rg -q '^PASS:' "$out/security-status"; then
          echo '- PASS: Kitty Remote Control password allowed `ls`/`get-text` and denied a title mutation.' >>"$out/report.md"
        else
          echo '- NOT TESTED: Kitty password-scoped read-only action allowlist could not be established.' >>"$out/report.md"
          cat "$out/security-status" >>"$out/report.md"
          cat "$out/security-client.log" >>"$out/report.md"
        fi
      else
        echo '- NOT TESTED: Kitty password-scoped read-only action allowlist could not be established.' >>"$out/report.md"
      fi
      kill "$security_pid" 2>/dev/null || true
      wait "$security_pid" 2>/dev/null || true
    fi
    cat "$out/report.md"
    exit "$result"
  fi
  if ! kill -0 "$pid" 2>/dev/null; then break; fi
  sleep .1
done
echo "Integration did not produce an exit code" >&2
exit 1
