#!/usr/bin/env bash
# Run EC2 backend image retention through SSM and verify its structured summary.
#
# Usage: run-image-retention.sh MODE STRICT REPO [ENVIRONMENT SHA DIGEST]
#   MODE    preview | apply
#   STRICT  true: a refused apply, removal failure or SSM failure fails the step.
#           false: the same conditions only warn (used after a healthy deploy).
# Requires EC2_INSTANCE_ID, RETENTION_POLICY_B64, GH_TOKEN and AWS credentials.
set -euo pipefail

MODE="${1:?mode}"
STRICT="${2:?strict}"
shift 2
[[ "$MODE" == preview || "$MODE" == apply ]] || { echo "::error::invalid mode $MODE"; exit 1; }
[[ "$STRICT" == true || "$STRICT" == false ]] || { echo "::error::invalid strict $STRICT"; exit 1; }
: "${EC2_INSTANCE_ID:?EC2_INSTANCE_ID is required}"

problem() {
  if [[ "$STRICT" == true ]]; then
    echo "::error::$1"
    exit 1
  fi
  echo "::warning::$1"
  exit 0
}

ARGS=()
[[ "$MODE" == apply ]] && ARGS+=(--apply)
COMMANDS_JSON=$(python3 scripts/retention_evidence.py "${ARGS[@]}" "$@")

COMMAND_ID=$(aws ssm send-command \
  --instance-ids "$EC2_INSTANCE_ID" \
  --document-name AWS-RunShellScript \
  --comment "RecruiterReply backend image retention: $MODE" \
  --parameters "$COMMANDS_JSON" \
  --query 'Command.CommandId' \
  --output text)

# The lock wait plus removals can exceed the 100 s limit of `aws ssm wait`.
STATUS=Pending
for _ in $(seq 1 120); do
  STATUS=$(aws ssm get-command-invocation --command-id "$COMMAND_ID" \
    --instance-id "$EC2_INSTANCE_ID" --query Status --output text 2>/dev/null || echo Pending)
  case "$STATUS" in
    Success|Failed|Cancelled|TimedOut) break ;;
  esac
  sleep 10
done

INVOCATION_JSON=$(aws ssm get-command-invocation --command-id "$COMMAND_ID" --instance-id "$EC2_INSTANCE_ID")
STATUS=$(jq -r '.Status' <<< "$INVOCATION_JSON")
STDOUT=$(jq -r '.StandardOutputContent' <<< "$INVOCATION_JSON")
STDERR=$(jq -r '.StandardErrorContent' <<< "$INVOCATION_JSON")
echo "$STDOUT"
[[ -z "$STDERR" || "$STDERR" == null ]] || echo "$STDERR"

[[ "$STATUS" == Success ]] || problem "Image retention $MODE finished with status $STATUS (command: $COMMAND_ID)"

SUMMARY=$(grep -m1 '^SUMMARY ' <<< "$STDOUT" | cut -d' ' -f2- || true)
[[ -n "$SUMMARY" ]] || problem "Image retention $MODE did not emit its structured summary"
REPORTED=$(jq -r '.mode' <<< "$SUMMARY")

if [[ "$MODE" == preview ]]; then
  [[ "$REPORTED" == preview ]] || problem "Image retention preview reported mode $REPORTED"
  exit 0
fi
if [[ "$REPORTED" != apply ]]; then
  REASON=$(jq -r '.apply_refused // "unknown"' <<< "$SUMMARY")
  problem "Image retention removed nothing: $REASON"
fi
jq -r '"Removed \(.removed_refs) references from \(.candidate_images) candidates. Disk \(.before.root_used_percent)% -> \(.after.root_used_percent)%"' <<< "$SUMMARY"
