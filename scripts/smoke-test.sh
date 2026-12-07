#!/usr/bin/env bash
# End-to-end smoke test against a running API: register, start a match, submit, replay, read the leaderboard.
# Usage: scripts/smoke-test.sh [base-url]   (default http://localhost:8080)
set -euo pipefail

BASE="${1:-http://localhost:8080}"
NAME="smoke_$(date +%s | tail -c 7)"
JSON='Content-Type: application/json'

fail() { echo "FAIL: $*" >&2; exit 1; }
field() { python3 -c "import sys, json; print(json.load(sys.stdin)['$1'])"; }

echo "Waiting for $BASE/health"
for _ in $(seq 1 60); do
  [[ "$(curl -s "$BASE/health" || true)" == "Healthy" ]] && break
  sleep 2
done
[[ "$(curl -s "$BASE/health")" == "Healthy" ]] || fail "API never became healthy"

TOKEN=$(curl -sf -X POST "$BASE/players" -H "$JSON" -d "{\"name\":\"$NAME\"}" | field accessToken)
TICKET=$(curl -sf -X POST "$BASE/matches" -H "Authorization: Bearer $TOKEN" | field ticket)

sleep 6 # longer than the default minimum match duration (5 s)

submit() {
  curl -s -o /dev/null -w '%{http_code}' -X POST "$BASE/scores" \
    -H "Authorization: Bearer $TOKEN" -H "$JSON" -d "{\"ticket\":\"$TICKET\",\"score\":$1}"
}

[[ "$(submit 100)" == "201" ]] || fail "score was not accepted"
[[ "$(submit 100)" == "409" ]] || fail "replayed ticket was not rejected"
curl -sf "$BASE/leaderboard?limit=100" | grep -q "\"$NAME\"" || fail "player missing from leaderboard"
[[ "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/")" == "200" ]] || fail "leaderboard page not served"

echo "Smoke test passed."
