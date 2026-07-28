#!/usr/bin/env bash
set -euo pipefail

APP_KEY="${1:?Usage: download-from-design.sh <appKey> [workspaceKey] [designUrl]}"
WORKSPACE="${2:-default}"
DESIGN_URL="${3:-http://localhost:8888}"
KEYCLOAK_URL="${KEYCLOAK_URL:-http://localhost:8180}"
CLIENT_ID="${DESIGN_CLIENT_ID:-flowable-design}"
CLIENT_SECRET="${DESIGN_CLIENT_SECRET:-flowable-design-secret}"

# "Downloading" means creating a new revision of the app: CustomAppPublishListener reacts to
# the PackageRevisionCreatedEvent by exporting the app's current models into
# model-repository/runtime/ (and any in-flight test models into model-repository/tests/) and
# committing the result into model-repository's own git repo.

echo "Fetching Bearer token for client '$CLIENT_ID' ..."
TOKEN=$(curl -s \
    -d "grant_type=client_credentials" \
    -d "client_id=$CLIENT_ID" \
    -d "client_secret=$CLIENT_SECRET" \
    "$KEYCLOAK_URL/realms/juice-bar/protocol/openid-connect/token" \
    | grep -o '"access_token":"[^"]*"' | sed 's/"access_token":"//;s/"$//')

if [ -z "$TOKEN" ]; then
    echo "Failed to obtain a Bearer token from Keycloak."
    exit 1
fi

REVISION_KEY="$(date -u +%Y%m%dT%H%M%SZ)"
ENDPOINT="$DESIGN_URL/design-api/workspaces/$WORKSPACE/apps/$APP_KEY/revisions"

echo "Creating revision '$REVISION_KEY' for app '$APP_KEY' in workspace '$WORKSPACE' ..."
HTTP_STATUS=$(curl -s -o /tmp/design_download_response.json -w "%{http_code}" \
    -H "Authorization: Bearer $TOKEN" \
    -H "Content-Type: application/json" \
    -X POST \
    -d "{\"key\":\"$REVISION_KEY\",\"description\":\"Downloaded via download-from-design.sh\"}" \
    "$ENDPOINT")

cat /tmp/design_download_response.json
if [ "$HTTP_STATUS" -ge 400 ]; then
    echo "Revision creation failed with HTTP $HTTP_STATUS"
    exit 1
fi
echo ""
echo "Done. Check model-repository/ for the new commit (the revision-created event triggers"
echo "the download + git commit asynchronously inside flowable-design; if the commit isn't"
echo "there yet, check 'docker compose logs flowable-design' for the CustomAppPublishListener)."
