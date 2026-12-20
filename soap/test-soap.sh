#!/bin/bash
URL=${SOAP_URL:-http://localhost:5001/soap}
DIR="$(cd "$(dirname "$0")" && pwd)"
call() {
  curl -s -w "\nHTTP status: %{http_code}\n" -X POST "$URL" \
    -H 'Content-Type: text/xml; charset=utf-8' \
    -H 'SOAPAction: "urn:scm-4018:GetAvailability"' \
    --data @"$DIR/$1"
}
echo "=== Valid request (4018-R1) ==="; call get-availability-valid.xml
echo; echo "=== Invalid request (4018-R999) ==="; call get-availability-invalid.xml
