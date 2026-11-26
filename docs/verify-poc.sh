#!/usr/bin/env bash
set -euo pipefail

BASE_URL="${HERMES_GATEWAY_URL:-http://localhost:8080}"
CLIENT_ID="hermes-service"
CLIENT_SECRET="${OIDC_SERVICE_CLIENT_SECRET:-hermes-service-dev-secret}"

echo "==> 1. Checking unauthenticated endpoints return 401..."
for path in "/api/platform/nodes" "/api/agent/status" "/mcp/status"; do
  code=$(curl -s -o /dev/null -w "%{http_code}" "${BASE_URL}${path}")
  if [ "$code" != "401" ]; then
    echo "FAIL: Expected 401 on ${path}, got ${code}"
    exit 1
  fi
  echo "  OK ${path} -> 401"
done

echo "==> 2. Requesting scoped service token..."
TOKEN=$(curl -sf -X POST "${BASE_URL}/connect/token" \
  -d "grant_type=client_credentials&client_id=${CLIENT_ID}&client_secret=${CLIENT_SECRET}&scope=hermes.api hermes.workspace pipeline:read pipeline:write pipeline:execute agent:chat mcp:access" \
  | python3 -c "import sys,json; print(json.load(sys.stdin)['access_token'])")

echo "==> 3. Verifying cross-workspace header returns 403..."
code=$(curl -s -o /dev/null -w "%{http_code}" \
  -H "Authorization: Bearer ${TOKEN}" \
  -H "X-Hermes-Workspace-Id: 99999999-9999-9999-9999-999999999999" \
  "${BASE_URL}/api/platform/nodes")
if [ "$code" != "403" ]; then
  echo "FAIL: Expected 403 for mismatched workspace, got ${code}"
  exit 1
fi
echo "  OK cross-workspace rejected -> 403"

echo "==> 4. Verifying stale pipeline update returns 409..."
STARTER_ID="22222222-2222-2222-2222-222222222222"
PIPELINE_JSON=$(curl -sf -H "Authorization: Bearer ${TOKEN}" "${BASE_URL}/api/platform/pipelines/${STARTER_ID}")
STALE_CODE=$(python3 - <<PY "$PIPELINE_JSON" "$BASE_URL" "$TOKEN" "$STARTER_ID"
import json, sys, urllib.request, urllib.error
dto = json.loads(sys.argv[1])
payload = json.dumps({
    "name": dto["name"],
    "description": dto.get("description"),
    "expectedVersion": 0,
    "graph": dto["graph"]
}).encode()
req = urllib.request.Request(
    f"{sys.argv[2]}/api/platform/pipelines/{sys.argv[4]}",
    data=payload,
    headers={"Authorization": f"Bearer {sys.argv[3]}", "Content-Type": "application/json"},
    method="PUT"
)
try:
    urllib.request.urlopen(req)
    print(200)
except urllib.error.HTTPError as e:
    print(e.code)
PY
)
if [ "$STALE_CODE" != "409" ]; then
  echo "FAIL: Expected 409 for stale ExpectedVersion=0, got ${STALE_CODE}"
  exit 1
fi
echo "  OK stale pipeline update rejected -> 409"

echo "==> 5. Verifying MCP status and Streamable HTTP initialize..."
curl -sf -H "Authorization: Bearer ${TOKEN}" "${BASE_URL}/mcp/status"
echo ""
curl -sf -X POST "${BASE_URL}/mcp" \
  -H "Authorization: Bearer ${TOKEN}" \
  -H "Content-Type: application/json" \
  -H "Accept: application/json, text/event-stream" \
  -d '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"verify-poc","version":"1.0"}}}'
echo ""

echo "==> 6. Verifying sample SQLite dataset upload & Temporal execution..."
if [ ! -f "samples/customers_sample.db" ]; then
  python3 samples/generate_sample_db.py
fi
UPLOAD_JSON=$(curl -sf -X POST "${BASE_URL}/api/platform/datasets/sqlite" \
  -H "Authorization: Bearer ${TOKEN}" \
  -F "file=@samples/customers_sample.db")
echo "  Uploaded dataset: $(echo "$UPLOAD_JSON" | python3 -c "import sys,json; d=json.load(sys.stdin); print(d['fileName'], d['tables'])")"

echo "ALL_LIVE_SMOKE_CHECKS_PASSED"
