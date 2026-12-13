#!/usr/bin/env bash
set -euo pipefail
out="$1"
{
  printf 'KITTY_WINDOW_ID=%s\n' "${KITTY_WINDOW_ID:-<unset>}"
  printf 'KITTY_LISTEN_ON=%s\n' "${KITTY_LISTEN_ON:-<unset>}"
  printf 'TERM=%s\n' "${TERM:-<unset>}"
  printf 'KITTY_PARENT_PID=%s\n' "$PPID"
  printf 'KITTY_PARENT_PROCESS=%s\n' "$(ps -p "$PPID" -o comm= | tr -d '[:space:]')"
} > "$out/kitty-pty-env.txt"
python3 - "$out/pty-control-result.json" <<'PYTHON'
import json, subprocess, sys
try:
    result = subprocess.run(["kitten", "@", "ls"], stdin=subprocess.DEVNULL,
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                            timeout=3, check=False)
    record = {"outcome": "accepted" if result.returncode == 0 else "rejected",
              "exit_code": result.returncode,
              "stdout_bytes": len(result.stdout),
              "stderr_bytes": len(result.stderr)}
except subprocess.TimeoutExpired as error:
    record = {"outcome": "timeout", "stdout_bytes": len(error.stdout or b""),
              "stderr_bytes": len(error.stderr or b"")}
with open(sys.argv[1], "w", encoding="utf-8") as target:
    json.dump(record, target, indent=2)
    target.write("\n")
PYTHON
