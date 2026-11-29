#!/bin/bash
# Stores the CloudFront signing PRIVATE key in Secrets Manager (run locally, once after the first apply
# and on rotation). Terraform only created the empty secret, so the key never enters Terraform state.
#
#   upload-signing-key.sh <secret-arn-or-name> <path/to/cloudfront-private.pem>
#
# Afterwards redeploy (or restart) the API: it reads the key at startup.
set -euo pipefail

SECRET_ID="${1:?usage: upload-signing-key.sh <secret-id> <private-key.pem>}"
KEY_FILE="${2:?usage: upload-signing-key.sh <secret-id> <private-key.pem>}"
REGION="${AWS_REGION:-${AWS_DEFAULT_REGION:-eu-central-1}}"

openssl rsa -in "$KEY_FILE" -check -noout >/dev/null 2>&1 || { echo "not a valid RSA private key: $KEY_FILE" >&2; exit 1; }
bits="$(openssl rsa -in "$KEY_FILE" -noout -text 2>/dev/null | sed -n 's/.*Private-Key: (\([0-9]*\) bit.*/\1/p')"
[ "${bits:-0}" -ge 2048 ] || { echo "CloudFront requires an RSA key of at least 2048 bits" >&2; exit 1; }

aws secretsmanager put-secret-value --region "$REGION" \
  --secret-id "$SECRET_ID" \
  --secret-string "file://${KEY_FILE}" \
  --query 'VersionId' --output text >/dev/null

echo "Private key stored in ${SECRET_ID}. Keep the local file offline or delete it securely."
echo "The matching public key must be the Terraform variable cloudfront_public_key_pem."
