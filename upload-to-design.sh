#!/usr/bin/env bash
set -euo pipefail

FILE="${1:?Usage: upload-to-design.sh <file> [workspaceKey] [designUrl]}"
WORKSPACE="${2:-default}"
DESIGN_URL="${3:-http://localhost:8888}"
KEYCLOAK_URL="${KEYCLOAK_URL:-http://localhost:8180}"
CLIENT_ID="${DESIGN_CLIENT_ID:-flowable-design}"
CLIENT_SECRET="${DESIGN_CLIENT_SECRET:-flowable-design-secret}"

ext="${FILE##*.}"
case "$ext" in
    bpmn|xml)  MODEL_TYPE="bpmn"     ;;
    cmmn)      MODEL_TYPE="cmmn"     ;;
    form)      MODEL_TYPE="form"     ;;
    dmn)       MODEL_TYPE="dmn"      ;;
    app|zip)   MODEL_TYPE="app"      ;;
    service)   MODEL_TYPE="service"  ;;
    tpl)       MODEL_TYPE="template" ;;
    *)         echo "Unknown model type for extension '.$ext'"; exit 1 ;;
esac

MODEL_KEY="${FILE##*/}"
MODEL_KEY="${MODEL_KEY%.*}"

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

if [ "$MODEL_TYPE" = "app" ]; then
    # Apps must be imported/updated as a self-contained zip bundle (all referenced models +
    # the .app manifest, flat at the zip root) via a dedicated endpoint, and the multipart
    # part's Content-Type must literally be application/zip — application/octet-stream is
    # rejected. curl's `-F 'file=@path;type=application/zip'` modifier is unreliable in some
    # environments, so the multipart body is built by hand here instead.
    ENDPOINT="$DESIGN_URL/design-api/workspaces/$WORKSPACE/import-app"
    BOUNDARY="----------------------------$(date +%s%N)"
    BODY_FILE="$(mktemp)"
    trap 'rm -f "$BODY_FILE"' EXIT

    {
        printf -- '--%s\r\n' "$BOUNDARY"
        printf 'Content-Disposition: form-data; name="file"; filename="%s"\r\n' "$(basename "$FILE")"
        printf 'Content-Type: application/zip\r\n\r\n'
        cat "$FILE"
        printf '\r\n--%s--\r\n' "$BOUNDARY"
    } > "$BODY_FILE"

    echo "Uploading app zip '$FILE' to workspace '$WORKSPACE' ..."
    HTTP_STATUS=$(curl -s -o /tmp/design_upload_response.json -w "%{http_code}" \
        -H "Authorization: Bearer $TOKEN" \
        -H "Content-Type: multipart/form-data; boundary=$BOUNDARY" \
        --data-binary "@$BODY_FILE" \
        -X POST "$ENDPOINT")
else
    # Try to update an existing model first; fall back to initial import if it doesn't exist yet.
    UPDATE_ENDPOINT="$DESIGN_URL/design-api/workspaces/$WORKSPACE/models/$MODEL_TYPE/$MODEL_KEY/import"
    IMPORT_ENDPOINT="$DESIGN_URL/design-api/workspaces/$WORKSPACE/import-$MODEL_TYPE"

    echo "Uploading '$FILE' as $MODEL_TYPE (key=$MODEL_KEY) to workspace '$WORKSPACE' ..."
    HTTP_STATUS=$(curl -s -o /tmp/design_upload_response.json -w "%{http_code}" \
        -H "Authorization: Bearer $TOKEN" \
        -X POST \
        -F "file=@$FILE" \
        "$UPDATE_ENDPOINT")

    if [ "$HTTP_STATUS" = "404" ] || [ "$HTTP_STATUS" = "405" ]; then
        echo "Model not found, doing initial import ..."
        HTTP_STATUS=$(curl -s -o /tmp/design_upload_response.json -w "%{http_code}" \
            -H "Authorization: Bearer $TOKEN" \
            -F "file=@$FILE" \
            "$IMPORT_ENDPOINT")
    fi
fi

cat /tmp/design_upload_response.json
if [ "$HTTP_STATUS" -ge 400 ]; then
    echo "Upload failed with HTTP $HTTP_STATUS"
    exit 1
fi
echo ""
echo "Done."
