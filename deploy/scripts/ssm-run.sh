#!/bin/bash
# Runs a repository script on the API host through SSM Run Command (no SSH), waits for it and
# prints its output. Used by GitHub Actions (backend workflow) and by operators.
#
#   ssm-run.sh <instance-id> [--file <local-path>]... <local-script> [script-args...]
#
# --file copies a file to /opt/files-io/<basename> on the host before the script runs.
# Requires: aws CLI v2, base64, jq; credentials with ssm:SendCommand on the instance.
set -euo pipefail

INSTANCE_ID="${1:?usage: ssm-run.sh <instance-id> [--file path]... <script> [args...]}"
shift
REGION="${AWS_REGION:-${AWS_DEFAULT_REGION:-eu-central-1}}"

commands=()
while [ "${1:-}" = "--file" ]; do
  path="${2:?--file needs a path}"
  commands+=("echo '$(base64 -w0 "$path")' | base64 -d > /opt/files-io/$(basename "$path")")
  shift 2
done

SCRIPT="${1:?missing script}"
shift
args=""
for a in "$@"; do args+=" $(printf '%q' "$a")"; done

commands+=("set -euo pipefail")
commands+=("echo '$(base64 -w0 "$SCRIPT")' | base64 -d > /opt/files-io/$(basename "$SCRIPT")")
commands+=("bash /opt/files-io/$(basename "$SCRIPT")${args}")

params="$(jq -n --args '{commands: $ARGS.positional, executionTimeout: ["900"]}' "${commands[@]}")"

COMMAND_ID="$(aws ssm send-command \
  --region "$REGION" \
  --instance-ids "$INSTANCE_ID" \
  --document-name AWS-RunShellScript \
  --comment "FilesIO $(basename "$SCRIPT")" \
  --parameters "$params" \
  --timeout-seconds 600 \
  --query 'Command.CommandId' --output text)"

echo "SSM command ${COMMAND_ID} sent to ${INSTANCE_ID}"

# `wait` exits non-zero when the command fails; still print the output in that case.
status=0
aws ssm wait command-executed --region "$REGION" --command-id "$COMMAND_ID" --instance-id "$INSTANCE_ID" || status=$?

aws ssm get-command-invocation --region "$REGION" --command-id "$COMMAND_ID" --instance-id "$INSTANCE_ID" \
  --query '[Status, StandardOutputContent, StandardErrorContent]' --output text

final="$(aws ssm get-command-invocation --region "$REGION" --command-id "$COMMAND_ID" --instance-id "$INSTANCE_ID" --query Status --output text)"
if [ "$final" != "Success" ]; then
  echo "SSM command finished with status ${final}" >&2
  exit 1
fi
exit "$status"
