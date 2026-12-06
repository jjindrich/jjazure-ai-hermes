#!/bin/sh
# ACA Sandboxes run the entrypoint once and never restart it, so this script
# supervises both processes: Hermes API server (loopback only) and Open WebUI.
set -u
umask 077
DATA="${HERMES_HOME:-/opt/data}"
LOG_DIR="$DATA/logs"
WEBUI_DIR="$DATA/openwebui"
mkdir -p "$LOG_DIR" "$WEBUI_DIR" "$DATA/skills/travel"

# Repository-owned Hermes configuration, persona and skill win over image defaults on every start.
cp /app/hermes/config.yaml "$DATA/config.yaml"
cp /app/hermes/SOUL.md "$DATA/SOUL.md"
rm -rf "$DATA/skills/travel/trip-planner"
cp -R /app/skills/travel/trip-planner "$DATA/skills/travel/trip-planner"

# Generated once inside the sandbox; the Hermes key never leaves the instance.
secret() {
  [ -s "$1" ] || head -c 32 /dev/urandom | od -An -tx1 | tr -d ' \n' > "$1"
  cat "$1"
}
HERMES_KEY=$(secret "$DATA/.hermes_api_key")
WEBUI_KEY=$(secret "$WEBUI_DIR/.webui_secret_key")
COPILOT="${TRIP_COPILOT_TOKEN:-${COPILOT_GITHUB_TOKEN:-}}"
unset TRIP_COPILOT_TOKEN COPILOT_GITHUB_TOKEN

supervise() {
  name=$1
  shift
  delay=5
  while :; do
    started=$(date +%s)
    "$@"
    code=$?
    ran=$(( $(date +%s) - started ))
    [ "$ran" -ge 300 ] && delay=5
    echo "$(date -u +%Y-%m-%dT%H:%M:%SZ) $name exited with code $code after ${ran}s; restarting in ${delay}s" >> "$LOG_DIR/supervisor.log"
    sleep "$delay"
    delay=$(( delay * 2 ))
    [ "$delay" -gt 120 ] && delay=120
  done
}

run_hermes() {
  # A previous run may leave an orphaned gateway holding the loopback port.
  pkill -u "$(id -u)" -f "gateway run --no-supervise" 2>/dev/null && sleep 2
  (
    unset WEBUI_ADMIN_EMAIL WEBUI_ADMIN_PASSWORD
    export COPILOT_GITHUB_TOKEN="$COPILOT" API_SERVER_ENABLED=true API_SERVER_HOST=127.0.0.1 \
      API_SERVER_PORT=8642 API_SERVER_KEY="$HERMES_KEY"
    cd "$DATA" && exec hermes gateway run --no-supervise --external-supervisor
  ) >> "$LOG_DIR/hermes.log" 2>&1
}

run_webui() {
  (
    export DATA_DIR="$WEBUI_DIR" HF_HOME="$WEBUI_DIR/hf" WEBUI_SECRET_KEY="$WEBUI_KEY" \
      OPENAI_API_BASE_URL=http://127.0.0.1:8642/v1 OPENAI_API_KEY="$HERMES_KEY"
    cd "$WEBUI_DIR" && exec /opt/openwebui/bin/open-webui serve --host 0.0.0.0 --port 8080
  ) >> "$LOG_DIR/openwebui.log" 2>&1
}

trap 'trap - TERM INT; kill 0; exit 0' TERM INT
supervise hermes run_hermes &
supervise openwebui run_webui &
wait
