#!/bin/bash
# SCM-4018 executable tests (Task 7a)
# Covers: JWT rejection, role restrictions, REST CRUD, business-rule boundaries,
#         insufficient capacity, duplicate cancel, SOAP response/fault,
#         WebSocket notifications, gRPC failure, and "failed operations leave state unchanged".
#
# Usage (from the repo root):
#   export JWT_KEY=$(cat ~/.scm-jwt-key)
#   BASE_URL=http://localhost:5001 ./Tests/api-tests.sh
# Optional (enables the "Service B is down" test):
#   B_STOP='<command that stops Service B>'  B_START='<command that starts it again>'
# WARNING: this script calls POST /api/reset, so it wipes the data. Development use only.

BASE="${BASE_URL:-http://localhost:5001}"
SOAP="${SOAP_URL:-$BASE/soap}"
WS="${WS_URL:-${BASE/http:/ws:}/ws}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"

export JWT_KEY="${JWT_KEY:-$(cat "$HOME/.scm-jwt-key" 2>/dev/null)}"
if [ -z "$JWT_KEY" ]; then echo "JWT_KEY is not set and ~/.scm-jwt-key was not found"; exit 2; fi

PASS=0; FAIL=0
ok()       { PASS=$((PASS+1)); echo "  PASS  $1"; }
bad()      { FAIL=$((FAIL+1)); echo "  FAIL  $1   ($2)"; }
section()  { echo; echo "== $1 =="; }
check()    { if [ "$2" = "$3" ]; then ok "$1"; else bad "$1" "expected $2, got '$3'"; fi; }
check_in() { case " $2 " in *" $3 "*) ok "$1";; *) bad "$1" "expected one of: $2, got '$3'";; esac; }
contains() { case "$3" in *"$2"*) ok "$1";; *) bad "$1" "missing: $2";; esac; }
lacks()    { case "$3" in *"$2"*) bad "$1" "unexpected: $2";; *) ok "$1";; esac; }

# api METHOD PATH TOKEN [JSON]  -> sets CODE (HTTP status) and BODY
api() {
  local m="$1" p="$2" t="$3" d="${4:-}" r
  local args=(-s --max-time 15 -w "\n%{http_code}" -X "$m" "$BASE$p")
  [ -n "$t" ] && args+=(-H "Authorization: Bearer $t")
  [ -n "$d" ] && args+=(-H "Content-Type: application/json" -d "$d")
  r=$(curl "${args[@]}")
  CODE=$(printf '%s' "$r" | tail -n 1)
  BODY=$(printf '%s' "$r" | sed '$d')
}
json_id()  { printf '%s' "$1" | sed -n -E 's/.*"id":"([^"]+)".*/\1/p'; }
json_rem() { printf '%s' "$1" | sed -n -E 's/.*"remaining":([0-9]+).*/\1/p'; }

soap_req() {
  printf '<?xml version="1.0" encoding="utf-8"?><soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/" xmlns:s="urn:scm-4018"><soap:Body><s:GetAvailability><s:resourceId>%s</s:resourceId></s:GetAvailability></soap:Body></soap:Envelope>' "$1"
}
soap_call() {
  curl -s --max-time 15 -w "\n%{http_code}" -X POST "$SOAP" \
    -H 'Content-Type: text/xml; charset=utf-8' -H 'SOAPAction: "urn:scm-4018:GetAvailability"' \
    --data "$(soap_req "$1")"
}
soap_remaining() { soap_call "$1" | sed -n 's/.*<Remaining>\([0-9]*\)<\/Remaining>.*/\1/p'; }

echo "SCM-4018 test run  $(date)"
echo "REST/SOAP base: $BASE    WebSocket: $WS"

USER_T=$("$ROOT/make-token.sh" user)
ADMIN_T=$("$ROOT/make-token.sh" admin)
EXPIRED_T=$("$ROOT/make-token.sh" user -3600)                 # expired one hour ago
BADSIG_T=$(JWT_KEY="not-the-real-key" "$ROOT/make-token.sh" user)   # signed with the wrong key

# ---------------------------------------------------------------
section "0. Preflight and reset"
api POST /api/reset "$ADMIN_T"
if [ "$CODE" != "204" ]; then
  echo "  Cannot reset (HTTP $CODE). Is Service A running at $BASE, and is JWT_KEY the same key the service uses?"
  exit 2
fi
ok "admin reset returns 204"
for pair in "4018-R1 4038" "4018-R2 4043" "4018-R3 4048"; do
  set -- $pair
  check "seed capacity $1 = $2 (read via SOAP -> gRPC)" "$2" "$(soap_remaining "$1")"
done

# ---------------------------------------------------------------
section "1. JWT: missing, invalid and expired tokens"
api POST /api/bookings "" '{"resourceId":"4018-R1","seats":1}';            check "POST without token -> 401" 401 "$CODE"
api GET  /api/bookings/x "";                                               check "GET without token -> 401" 401 "$CODE"
api POST /api/bookings "$EXPIRED_T" '{"resourceId":"4018-R1","seats":1}';  check "expired token -> 401" 401 "$CODE"
api POST /api/bookings "$BADSIG_T" '{"resourceId":"4018-R1","seats":1}';   check "token with wrong signature -> 401" 401 "$CODE"
api POST /api/bookings "garbage.token.value" '{"resourceId":"4018-R1","seats":1}'; check "malformed token -> 401" 401 "$CODE"
check "rejected requests changed nothing (R1 still 4038)" 4038 "$(soap_remaining 4018-R1)"

# ---------------------------------------------------------------
section "2. Roles: PUT and DELETE are admin only"
api PUT    /api/bookings/x "$USER_T" '{"resourceId":"4018-R1","seats":1}'; check "user PUT -> 403" 403 "$CODE"
api DELETE /api/bookings/x "$USER_T";                                      check "user DELETE -> 403" 403 "$CODE"
api POST   /api/reset "$USER_T";                                           check "user reset -> 403" 403 "$CODE"
api DELETE /api/bookings/x "$ADMIN_T";                                     check "admin DELETE passes security (unknown id -> 404)" 404 "$CODE"

# ---------------------------------------------------------------
section "3. REST create, read and validation"
api POST /api/bookings "$USER_T" '{"resourceId":"4018-R1","seats":2}'
check "POST create (2 seats) -> 201" 201 "$CODE"
ID=$(json_id "$BODY")
check "create returns remaining 4036" 4036 "$(json_rem "$BODY")"
api GET "/api/bookings/$ID" "$USER_T"
check "GET by id -> 200" 200 "$CODE"
contains "GET shows status Active" '"status":"Active"' "$BODY"
api GET /api/bookings/does-not-exist "$USER_T";   check "GET unknown id -> 404" 404 "$CODE"

api POST /api/bookings "$USER_T" '{"resourceId":"4018-R2","seats":3}'
check "boundary: exactly 3 seats (the limit) -> 201" 201 "$CODE"
check "R2 remaining 4040 after 3 seats" 4040 "$(soap_remaining 4018-R2)"
api POST /api/bookings "$USER_T" '{"resourceId":"4018-R1","seats":4}';   check "boundary: 4 seats (over limit) -> 400" 400 "$CODE"
api POST /api/bookings "$USER_T" '{"resourceId":"4018-R1","seats":0}';   check "0 seats -> 400" 400 "$CODE"
api POST /api/bookings "$USER_T" '{"resourceId":"4018-R1","seats":-1}';  check "negative seats -> 400" 400 "$CODE"
api POST /api/bookings "$USER_T" '{"seats":1}';                          check "missing resourceId -> 400" 400 "$CODE"
api POST /api/bookings "$USER_T" '{"resourceId":"4018-R999","seats":1}'; check_in "unknown resource rejected" "404 400" "$CODE"
check "rejected creates left R1 unchanged (4036)" 4036 "$(soap_remaining 4018-R1)"
check "rejected creates left R2 unchanged (4040)" 4040 "$(soap_remaining 4018-R2)"

# ---------------------------------------------------------------
section "4. REST update (admin)"
api PUT "/api/bookings/$ID" "$ADMIN_T" '{"resourceId":"4018-R1","seats":3}'
check "PUT 2 -> 3 seats -> 200" 200 "$CODE"
check "update returns remaining 4035" 4035 "$(json_rem "$BODY")"
api PUT "/api/bookings/$ID" "$ADMIN_T" '{"resourceId":"4018-R1","seats":4}'
check "PUT over the 3-seat limit -> 400" 400 "$CODE"
check "rejected update left R1 unchanged (4035)" 4035 "$(soap_remaining 4018-R1)"
api PUT /api/bookings/nope "$ADMIN_T" '{"resourceId":"4018-R1","seats":1}'
check "PUT unknown id -> 404" 404 "$CODE"

# ---------------------------------------------------------------
section "5. Cancel, and no duplicate release"
api DELETE "/api/bookings/$ID" "$ADMIN_T"
check "DELETE (cancel) -> 200" 200 "$CODE"
check "cancel returns the seats (R1 back to 4038)" 4038 "$(soap_remaining 4018-R1)"
api DELETE "/api/bookings/$ID" "$ADMIN_T"
check "second cancel -> 409" 409 "$CODE"
check "duplicate cancel did not release again (R1 still 4038)" 4038 "$(soap_remaining 4018-R1)"
api PUT "/api/bookings/$ID" "$ADMIN_T" '{"resourceId":"4018-R1","seats":1}'
check "update of a cancelled booking -> 409" 409 "$CODE"
api GET "/api/bookings/$ID" "$USER_T"
contains "GET shows status Cancelled" '"status":"Cancelled"' "$BODY"

# ---------------------------------------------------------------
section "6. SOAP: valid response reflecting REST, and a SOAP Fault"
curl -s --max-time 15 "$SOAP?wsdl" > /tmp/scm-wsdl.xml
contains "WSDL is served" "definitions" "$(cat /tmp/scm-wsdl.xml)"
out=$(soap_call 4018-R2); scode=$(printf '%s' "$out" | tail -n 1); sbody=$(printf '%s' "$out" | sed '$d')
check "SOAP valid request -> 200" 200 "$scode"
contains "SOAP response has Remaining" "<Remaining>" "$sbody"
before=$(soap_remaining 4018-R2)
api POST /api/bookings "$USER_T" '{"resourceId":"4018-R2","seats":1}'
check "REST booking on R2 -> 201" 201 "$CODE"
check "SOAP reflects the REST booking (one seat fewer)" $((before-1)) "$(soap_remaining 4018-R2)"
out=$(soap_call 4018-R999); scode=$(printf '%s' "$out" | tail -n 1); sbody=$(printf '%s' "$out" | sed '$d')
check "SOAP invalid resource -> HTTP 500" 500 "$scode"
contains "SOAP Fault returned" "Fault" "$sbody"
contains "Fault is a client fault" "Client" "$sbody"
contains "Fault names the resource" "4018-R999" "$sbody"

# ---------------------------------------------------------------
section "7. WebSocket: subscribe, acknowledgement, validation, notifications"
TMP=$(mktemp -d)
if dotnet build "$ROOT/TestClient/TestClient.csproj" -o "$TMP/tc" -v q --nologo >/dev/null 2>&1; then
  ok "TestClient builds"
  WSPID=""
  ws_start() { WS_URL="$WS" dotnet "$TMP/tc/TestClient.dll" "$2" "$3" > "$1" 2>&1 & WSPID=$!; }
  ws_stop()  { { kill "$WSPID"; wait "$WSPID"; } 2>/dev/null; }

  ws_start "$TMP/ws-ok.txt" 4018-R2 "$USER_T"; sleep 3
  api POST /api/bookings "$USER_T" '{"resourceId":"4018-R2","seats":1}'; WSID=$(json_id "$BODY"); sleep 1
  api PUT "/api/bookings/$WSID" "$ADMIN_T" '{"resourceId":"4018-R2","seats":2}'; sleep 1
  api DELETE "/api/bookings/$WSID" "$ADMIN_T"; sleep 2
  ws_stop
  WSOUT=$(cat "$TMP/ws-ok.txt")
  contains "subscribe is acknowledged" '"type":"ack"' "$WSOUT"
  contains "created event received" '"eventType":"created"' "$WSOUT"
  contains "updated event received" '"eventType":"updated"' "$WSOUT"
  contains "cancelled event received" '"eventType":"cancelled"' "$WSOUT"
  contains "event carries the transaction id" "\"transactionId\":\"$WSID\"" "$WSOUT"
  contains "event carries the resource id" '"resourceId":"4018-R2"' "$WSOUT"
  contains "event carries remaining capacity" '"remaining":' "$WSOUT"

  ws_start "$TMP/ws-other.txt" 4018-R3 "$USER_T"; sleep 3
  api POST /api/bookings "$USER_T" '{"resourceId":"4018-R2","seats":1}'; sleep 2
  ws_stop
  lacks "subscribers of R3 are not notified about R2" '"eventType"' "$(cat "$TMP/ws-other.txt")"

  ws_start "$TMP/ws-bad.txt" FAKE-RESOURCE "$USER_T"; sleep 3; ws_stop
  contains "unknown resource gets a validation error" "Unknown resourceId" "$(cat "$TMP/ws-bad.txt")"

  ws_start "$TMP/ws-tok.txt" 4018-R2 "$BADSIG_T"; sleep 3; ws_stop
  contains "handshake with an invalid token is rejected (401)" "401" "$(cat "$TMP/ws-tok.txt")"
else
  bad "TestClient builds" "dotnet build failed"
fi

# ---------------------------------------------------------------
section "8. Insufficient capacity and exact exhaustion (R3)"
r=$(soap_remaining 4018-R3)
n=$((r/3)); left=$((r-3*n))
echo "  filling R3: $n bookings of 3 seats, leaving $left (takes a minute)..."
fails=0
for i in $(seq 1 "$n"); do
  c=$(curl -s -o /dev/null -w "%{http_code}" --max-time 10 -X POST "$BASE/api/bookings" \
      -H "Authorization: Bearer $USER_T" -H "Content-Type: application/json" -d '{"resourceId":"4018-R3","seats":3}')
  [ "$c" = "201" ] || fails=$((fails+1))
  [ $((i % 300)) -eq 0 ] && echo "    ... $i/$n"
done
check "all $n filling bookings accepted" 0 "$fails"
check "R3 has $left seat(s) left" "$left" "$(soap_remaining 4018-R3)"
api POST /api/bookings "$USER_T" "{\"resourceId\":\"4018-R3\",\"seats\":$((left+1))}"
check "booking more than remaining -> 409" 409 "$CODE"
check "insufficient capacity left R3 unchanged" "$left" "$(soap_remaining 4018-R3)"
if [ "$left" -ge 1 ]; then
  api POST /api/bookings "$USER_T" "{\"resourceId\":\"4018-R3\",\"seats\":$left}"
  check "booking exactly the remaining seats -> 201" 201 "$CODE"
  check "R3 is now sold out (0)" 0 "$(soap_remaining 4018-R3)"
  api POST /api/bookings "$USER_T" '{"resourceId":"4018-R3","seats":1}'
  check "booking when sold out -> 409" 409 "$CODE"
fi

# ---------------------------------------------------------------
section "9. gRPC failure: Service B down"
if [ -n "${B_STOP:-}" ] && [ -n "${B_START:-}" ]; then
  eval "$B_STOP" >/dev/null 2>&1; sleep 3
  api POST /api/bookings "$USER_T" '{"resourceId":"4018-R1","seats":1}'
  check "REST create while Service B is down -> 503" 503 "$CODE"
  lacks "no successful booking is returned" '"booking"' "$BODY"
  out=$(soap_call 4018-R1); scode=$(printf '%s' "$out" | tail -n 1); sbody=$(printf '%s' "$out" | sed '$d')
  check "SOAP while Service B is down -> fault 500" 500 "$scode"
  contains "SOAP fault says the capacity service is unavailable" "unavailable" "$sbody"
  eval "$B_START" >/dev/null 2>&1
  for i in $(seq 1 30); do [ -n "$(soap_remaining 4018-R1)" ] && break; sleep 2; done
  api POST /api/reset "$ADMIN_T"
  check "reset after Service B restart -> 204" 204 "$CODE"
  check "system recovered (R1 back to 4038)" 4038 "$(soap_remaining 4018-R1)"
else
  echo "  SKIPPED (set B_STOP and B_START to run this test)"
fi

# ---------------------------------------------------------------
section "10. Cleanup"
api POST /api/reset "$ADMIN_T"
check "final reset -> 204" 204 "$CODE"
rm -rf "$TMP"

echo
echo "RESULT: $PASS passed, $FAIL failed"
[ "$FAIL" -eq 0 ]
