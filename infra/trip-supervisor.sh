#!/bin/sh
# ACA Sandboxes start the entrypoint once and never restart it, so this loop keeps the trip API alive.
[ "$1" = "--check-config" ] && exec /usr/share/dotnet/dotnet /app/Trip.dll "$@"
LOG_DIR="${TRIP_LOG_DIR:-/opt/data/logs}"
mkdir -p "$LOG_DIR"
delay=5
child=
trap '[ -n "$child" ] && kill -TERM "$child" 2>/dev/null; wait "$child" 2>/dev/null; exit 0' TERM INT
while :; do
  # A previous run may leave an orphaned Hermes gateway holding the loopback port.
  pkill -u "$(id -u)" -f "gateway run --no-supervise" 2>/dev/null && sleep 2
  started=$(date +%s)
  /usr/share/dotnet/dotnet /app/Trip.dll "$@" &
  child=$!
  wait "$child"
  code=$?
  ran=$(( $(date +%s) - started ))
  [ "$ran" -ge 300 ] && delay=5
  echo "$(date -u +%Y-%m-%dT%H:%M:%SZ) Trip exited with code $code after ${ran}s; restarting in ${delay}s" >> "$LOG_DIR/supervisor.log"
  sleep "$delay"
  delay=$(( delay * 2 ))
  [ "$delay" -gt 120 ] && delay=120
done