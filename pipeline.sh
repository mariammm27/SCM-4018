#!/bin/bash
# SCM-4018 pipeline: build -> test -> docker build -> kind load -> deploy
# Run from the repo root:  ./pipeline.sh     (manual trigger, stops on first failure)
set -euo pipefail
cd "$(dirname "$0")"

LOG="evidence/task6c-pipeline-log.txt"
exec > >(tee "$LOG") 2>&1
trap 'echo; echo "PIPELINE FAILED near line $LINENO"' ERR

NS="scm-4018"
BOOKING_IMG=$(awk '/image:/{print $2; exit}' k8s/booking.yaml)
TICKET_IMG=$(awk '/image:/{print $2; exit}' k8s/ticket.yaml)
export JWT_KEY="${JWT_KEY:-$(cat "$HOME/.scm-jwt-key")}"

echo "=== SCM-4018 pipeline started $(date) ==="
echo "Commit: $(git rev-parse --short HEAD)"
git status --short || true

echo; echo "--- Stage 1: build ---"
dotnet build -c Release --nologo -v q

echo; echo "--- Stage 2: unit tests ---"
dotnet test Tests -c Release --nologo -v q

echo; echo "--- Stage 3: API tests against local services (ports 6001/6002) ---"
PIDS=""
cleanup() { for p in $PIDS; do kill "$p" 2>/dev/null || true; done; }
trap cleanup EXIT

(cd TicketService && exec dotnet bin/Release/net10.0/TicketService.dll --urls http://localhost:6002) &
PIDS="$PIDS $!"
for i in $(seq 1 30); do nc -z localhost 6002 2>/dev/null && break; sleep 1; done

(cd BookingService && TicketService__Url=http://localhost:6002 exec dotnet bin/Release/net10.0/BookingService.dll --urls http://localhost:6001) &
PIDS="$PIDS $!"
for i in $(seq 1 30); do curl -s -o /dev/null http://localhost:6001/api/bookings/x && break; sleep 1; done

BASE_URL=http://localhost:6001 ./Tests/api-tests.sh | tee /tmp/scm-api-tests.txt
grep -q ", 0 failed" /tmp/scm-api-tests.txt
cleanup; PIDS=""

echo; echo "--- Stage 4: build Docker images ---"
[ -f BookingService/Dockerfile ] && [ -f TicketService/Dockerfile ] || { echo "Dockerfile not found in BookingService/ or TicketService/"; exit 1; }
docker build -q -f BookingService/Dockerfile -t "$BOOKING_IMG" .
docker build -q -f TicketService/Dockerfile -t "$TICKET_IMG" .

echo; echo "--- Stage 5: load images into kind ---"
CLUSTER=$(kind get clusters | head -1)
kubectl config use-context "kind-$CLUSTER"
kind load docker-image "$BOOKING_IMG" --name "$CLUSTER"
kind load docker-image "$TICKET_IMG" --name "$CLUSTER"

echo; echo "--- Stage 6: deploy to Kubernetes ---"
SECRET_NAME=$(grep -A3 secretKeyRef k8s/booking.yaml | awk '/name:/{print $2; exit}')
SECRET_KEY=$(grep -A3 secretKeyRef k8s/booking.yaml | awk '/key:/{print $2; exit}')
[ -n "$SECRET_NAME" ] && [ -n "$SECRET_KEY" ] || { echo "Could not read the secret name/key from k8s/booking.yaml"; exit 1; }
kubectl apply -f k8s/namespace.yaml
kubectl -n "$NS" create secret generic "$SECRET_NAME" --from-literal="$SECRET_KEY=$JWT_KEY" --dry-run=client -o yaml | kubectl apply -f -
kubectl apply -f k8s/ticket.yaml
kubectl apply -f k8s/booking.yaml
kubectl -n "$NS" rollout status deployment/ticket --timeout=120s
kubectl -n "$NS" rollout status deployment/booking --timeout=120s
kubectl -n "$NS" get pods

echo; echo "=== PIPELINE SUCCEEDED $(date) ==="
