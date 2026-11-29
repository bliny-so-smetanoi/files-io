#!/bin/bash
# Publishes the Angular build to the private frontend bucket and invalidates only the entry files.
#
#   deploy-frontend.sh <dist-browser-dir> <bucket> <distribution-id> <api-base-url> [max-file-size-bytes]
#
# Order: hashed assets first (immutable, long cache), then config.json and index.html (no-cache),
# so a user never gets an index.html that references assets not uploaded yet.
# Old assets are NOT deleted: pages cached in browsers may still reference them (see docs/deployment.md).
set -euo pipefail

DIST="${1:?usage: deploy-frontend.sh <dist> <bucket> <distribution-id> <api-base-url> [max-bytes]}"
BUCKET="${2:?missing bucket}"
DISTRIBUTION_ID="${3:?missing distribution id}"
API_BASE_URL="${4:?missing api base url}"
MAX_FILE_SIZE="${5:-41943040}"

[ -f "${DIST}/index.html" ] || { echo "no index.html in ${DIST}" >&2; exit 1; }
[[ "$API_BASE_URL" =~ ^https://[^/]+$ ]] || { echo "api base url must be https://host" >&2; exit 1; }

printf '{\n  "apiBaseUrl": "%s",\n  "maxFileSizeBytes": %s\n}\n' "$API_BASE_URL" "$MAX_FILE_SIZE" > "${DIST}/config.json"

echo "uploading hashed assets"
aws s3 sync "$DIST" "s3://${BUCKET}/" \
  --exclude "index.html" --exclude "config.json" --exclude "favicon.ico" \
  --cache-control "public, max-age=31536000, immutable" \
  --only-show-errors

if [ -f "${DIST}/favicon.ico" ]; then
  aws s3 cp "${DIST}/favicon.ico" "s3://${BUCKET}/favicon.ico" \
    --cache-control "public, max-age=86400" --content-type image/x-icon --only-show-errors
fi

echo "uploading config.json and index.html"
aws s3 cp "${DIST}/config.json" "s3://${BUCKET}/config.json" \
  --cache-control "no-cache, max-age=0" --content-type application/json --only-show-errors
aws s3 cp "${DIST}/index.html" "s3://${BUCKET}/index.html" \
  --cache-control "no-cache, max-age=0" --content-type "text/html; charset=utf-8" --only-show-errors

echo "invalidating entry files"
# SPA routes are rewritten to /index.html before the cache lookup, so these paths cover every route.
INVALIDATION_ID="$(aws cloudfront create-invalidation --distribution-id "$DISTRIBUTION_ID" \
  --paths "/index.html" "/config.json" "/" --query 'Invalidation.Id' --output text)"
aws cloudfront wait invalidation-completed --distribution-id "$DISTRIBUTION_ID" --id "$INVALIDATION_ID"
echo "frontend deployed"
