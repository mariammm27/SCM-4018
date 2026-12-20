#!/bin/bash
b64() { openssl base64 -A | tr '+/' '-_' | tr -d '='; }
role=${1:-user}
exp=$(( $(date +%s) + ${2:-3600} ))
header=$(printf '{"alg":"HS256","typ":"JWT"}' | b64)
payload=$(printf '{"sub":"demo","role":"%s","iss":"scm-4018","aud":"scm-4018-api","exp":%s}' "$role" "$exp" | b64)
sig=$(printf '%s' "$header.$payload" | openssl dgst -sha256 -hmac "$JWT_KEY" -binary | b64)
echo "$header.$payload.$sig"
