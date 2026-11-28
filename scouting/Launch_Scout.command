#!/usr/bin/env bash
set -euo pipefail

SCOUT_DIR="$(cd "$(dirname "$0")" && pwd)"
REPO_DIR="$(cd "$SCOUT_DIR/.." && pwd)"
HOST="127.0.0.1"
PORT="8727"
URL="http://${HOST}:${PORT}"
LOG_FILE="/tmp/fm27_moneyball_server.log"

show_error() {
  local msg="$1"
  echo "FM27 Moneyball Scout launch error: ${msg}" >&2
  if command -v osascript >/dev/null 2>&1; then
    osascript - "$msg" <<'OSA' >/dev/null 2>&1 || true
on run argv
  display alert "FM27 Moneyball Scout Launch Failed" message (item 1 of argv) as critical
end run
OSA
  fi
}

if [ -x "$REPO_DIR/.venv/bin/python" ]; then
  PYTHON_BIN="$REPO_DIR/.venv/bin/python"
elif [ -x "$HOME/.local/share/fmsave-venv/bin/python" ]; then
  PYTHON_BIN="$HOME/.local/share/fmsave-venv/bin/python"
else
  PYTHON_BIN="python3"
fi

if ! command -v "$PYTHON_BIN" >/dev/null 2>&1; then
  show_error "Python interpreter not found (${PYTHON_BIN})."
  exit 1
fi

check_api_status() {
  "$PYTHON_BIN" - <<'PY' >/dev/null 2>&1
import urllib.request
with urllib.request.urlopen("http://127.0.0.1:8727/api/status", timeout=1.0) as r:
    raise SystemExit(0 if r.status == 200 else 1)
PY
}

if nc -z "$HOST" "$PORT" 2>/dev/null; then
  if ! check_api_status; then
    show_error "Port ${PORT} is already in use by another process (not Moneyball Scout)."
    exit 1
  fi
else
  if ! "$PYTHON_BIN" -c "import fmsave" >/dev/null 2>&1; then
    show_error "Missing 'fmsave' package in ${PYTHON_BIN}. Create .venv or install fmsave first."
    exit 1
  fi

  nohup "$PYTHON_BIN" "$SCOUT_DIR/server.py" --host "$HOST" --port "$PORT" >"$LOG_FILE" 2>&1 &
  SERVER_PID=$!

  READY=0
  for _ in $(seq 1 40); do
    if check_api_status; then
      READY=1
      break
    fi
    if ! kill -0 "$SERVER_PID" 2>/dev/null; then
      break
    fi
    sleep 0.25
  done

  if [ "$READY" -ne 1 ]; then
    TAIL_MSG=""
    if [ -f "$LOG_FILE" ]; then
      TAIL_MSG="$(tail -n 12 "$LOG_FILE" | tr '\n' ' ' | sed 's/[[:space:]]\+/ /g')"
    fi
    show_error "Server failed to become ready on ${URL}. ${TAIL_MSG:-See $LOG_FILE}"
    exit 1
  fi
fi

open "${URL}/?auto_refresh=1"
