#!/usr/bin/env bash
# Smoke tests of the portable (Linux) build, run by the ubuntu job of .github/workflows/build.yml, and
# by hand on Ubuntu 24.04:
#
#   tools/ci/ubuntu-smoke.sh BIN PUBLISH OUT
#
#   BIN      build folder with OpenIrisProcess.dll (bin/net10.0/x64/Debug)
#   PUBLISH  published OpenIrisHost (dotnet publish source/OpenIrisHost ... -o PUBLISH)
#   OUT      empty folder for the outputs (data, logs, a HOME for the host)
#
# 1. OpenIrisProcess processes 300 frames of both sample videos.
# 2. OpenIrisHost plays them with the Simulation system, from outside the source tree: tracking advances,
#    both eye images are JPEGs, a recording with an event and raw videos is written, and SIGTERM stops it
#    cleanly. The web port is the default, 9001.
set -euo pipefail

BIN=$(realpath "$1"); PUBLISH=$(realpath "$2"); OUT=$(realpath -m "$3")
REPO=$(cd "$(dirname "$0")/../.." && pwd)
API=http://localhost:9001/api
mkdir -p "$OUT"

HOST=; HOSTLOG="$OUT/host.log"
stop_host() { [ -n "$HOST" ] && kill -TERM "$HOST" 2>/dev/null || true; }
# On a failure: stop the host (if it runs) and show the end of its log.
fail() {
  echo "FAILED: $*" >&2
  if [ -n "$HOST" ]; then
    stop_host
    echo "--- errors in the host log" >&2; grep -m 5 'ERROR' "$HOSTLOG" >&2 || true
    echo "--- host log (end)" >&2; tail -40 "$HOSTLOG" >&2 || true
  fi
  exit 1
}
trap 'fail "command failed at line $LINENO"' ERR
json() { python3 -c "import json,sys; d=json.load(sys.stdin); print($1)"; }

echo "== 1. OpenIrisProcess, frames 0-299 of both sample videos"
(cd "$OUT" && dotnet "$BIN/OpenIrisProcess.dll" --range 0-299 --output "$OUT/cli data" \
  "$REPO/sample-videos/JorgeLeft.mp4" "$REPO/sample-videos/JorgeRight.mp4") || fail "OpenIrisProcess exited with $?"
data=$(find "$OUT/cli data" -name '*.txt' ! -name '*-calibrated.txt' ! -name '*-events.txt' ! -name '*-videoframes.txt' | head -1)
[ -n "$data" ] || fail "no data file in $OUT/cli data"
rows=$(($(wc -l < "$data") - 1))
[ "$rows" -eq 300 ] || fail "$rows data rows, expected 300 ($data)"
echo "   $rows rows in $data"

echo "== 2. OpenIrisHost with the Simulation system"
(cd "$OUT" && HOME="$OUT/home" exec dotnet "$PUBLISH/OpenIrisHost.dll" --verbose) > "$HOSTLOG" 2>&1 &
HOST=$!

# Ready: tracking, polled so it doesn't depend on the speed of the machine.
for i in $(seq 1 120); do
  status=$(curl -s -m 2 "$API/status" || true)
  [ -n "$status" ] && [ "$(echo "$status" | json "d['Tracking']")" = True ] && break
  kill -0 "$HOST" 2>/dev/null || fail "the host exited while starting"
  sleep 0.5
done
[ "$(curl -s "$API/status" | json "d['Tracking']")" = True ] || fail "not tracking after 60 s"
echo "   $(curl -s "$API/status" | json "d['GrabberStatus']")"

frame() { curl -s "$API/data" | json "d['FrameNumber']"; }
first=$(frame); sleep 2; second=$(frame)
[ "$second" -gt "$first" ] || fail "frames don't advance ($first, then $second)"
echo "   frames advance: $first -> $second"

for eye in left right; do
  curl -s -f -o "$OUT/$eye.jpg" "$API/images/$eye" || fail "no $eye image"
  python3 - "$OUT/$eye.jpg" <<'EOF' || fail "$eye image isn't a JPEG"
import sys
b = open(sys.argv[1], 'rb').read()
sys.exit(0 if len(b) > 2000 and b[:2] == b'\xff\xd8' and b[-2:] == b'\xff\xd9' else 1)
EOF
done
echo "   both eye images are JPEGs"

put() { curl -s -f -o /dev/null -X PUT -H 'Content-Type: application/json' -d "$2" "$API/settings/$1" || fail "setting $1"; }
# Explicitly: a published folder keeps the settings (and so the data folder) of its earlier runs.
RECORDINGS="$OUT/recordings"
put DataFolder "\"$RECORDINGS\""
put SessionName '"CiSmoke"'
put RecordVideo true
curl -s -f -o /dev/null -X POST "$API/recording/start" || fail "start recording"
sleep 1.5
curl -s -f -o /dev/null -X POST -d 'ci event' "$API/events" || fail "event"
sleep 1
curl -s -f -o /dev/null -X POST "$API/recording/stop" || fail "stop recording"
for i in $(seq 1 60); do [ "$(curl -s "$API/status" | json "d['Recording']")" = False ] && break; sleep 0.5; done

# A second recording, stopped by SIGTERM: the host must still write it completely.
put SessionName '"CiShutdown"'
curl -s -f -o /dev/null -X POST "$API/recording/start" || fail "start the second recording"
sleep 1.5
stop_host
for i in $(seq 1 60); do kill -0 "$HOST" 2>/dev/null || break; sleep 0.5; done
kill -0 "$HOST" 2>/dev/null && fail "the host didn't stop within 30 s of SIGTERM"
code=0; wait "$HOST" || code=$?
HOST=
[ "$code" -eq 0 ] || fail "the host exited with $code after SIGTERM"
echo "   stopped cleanly by SIGTERM"

for session in CiSmoke CiShutdown; do
  folder=$(find "$RECORDINGS" -maxdepth 1 -type d -name "$session-*" | head -1)
  [ -n "$folder" ] || fail "no $session recording in $RECORDINGS"
  log=$(ls "$folder"/*-log.log)
  grep -q 'Data files: .*none lost' <(tr -s ' ' < "$log") || fail "$session: data frames lost or log unfinished ($log)"
  grep -q 'Raw videos: .*none lost' <(tr -s ' ' < "$log") || fail "$session: video frames lost ($log)"
  for eye in Left Right; do [ -s "$(ls "$folder"/*-"$eye".avi)" ] || fail "$session: no $eye video"; done
  echo "   $session: $(grep 'Data files' "$log" | tr -s ' ')"
done
grep -q 'Message=ci event' "$(ls "$RECORDINGS"/CiSmoke-*/*-events.txt)" || fail "the event isn't in the events file"

echo "All smoke tests passed."
