#!/usr/bin/env bash
# Only the SHA-pinned, protected audit job supplies the restricted session.
set -euo pipefail
umask 077
export TF_IN_AUTOMATION=1 TF_WORKSPACE=default
work=$(mktemp -d "${RUNNER_TEMP:?}/pilot.XXXXXXXX")
trap 'rm -f -- "$work/plan" "$work/log"; rmdir "$work"' EXIT

require_empty_prefix() {
  local count
  if ! count=$(aws s3api list-objects-v2 \
    --bucket recruiterreply-terraform-state-178522450316 \
    --expected-bucket-owner 178522450316 \
    --prefix recruiterreply/isolated-dev/ --max-keys 1 --no-paginate \
    --query KeyCount --output text 2>>"$work/log"); then
    echo "::error::Unable to verify the isolated prefix and bucket owner."
    exit 1
  fi
  if [[ "$count" != 0 ]]; then
    echo "::error::Pilot state prefix must be empty, including locks."
    exit 1
  fi
}

require_empty_prefix
if ! terraform init -input=false -lockfile=readonly -migrate-state=false \
  -backend-config=workspace_key_prefix=recruiterreply/isolated-dev/workspaces \
  >"$work/log" 2>&1; then
  echo "::error::Isolated read-only initialization failed."
  exit 1
fi

code=0
terraform plan -input=false -lock=false -detailed-exitcode -no-color \
  -var-file=pilot.tfvars -out="$work/plan" >>"$work/log" 2>&1 || code=$?
if [[ "$code" != 2 ]]; then
  echo "::error::Expected a non-empty pilot plan (Terraform exit $code)."
  exit 1
fi

if ! summary=$(terraform show -json "$work/plan" 2>>"$work/log" |
  jq -ser --arg mode remote -f review/check-plan.jq 2>>"$work/log"); then
  echo "::error::Pilot plan failed the complete, create-only review."
  exit 1
fi
# No lock is acquired. Reject a state or lock object appearing during review.
require_empty_prefix
digest=$(sha256sum "$work/plan" | cut -d' ' -f1)
{
  echo '### Isolated Dev pilot review'
  echo "- Reviewed main commit: $GITHUB_SHA"
  echo "- Plan SHA-256: $digest"
  echo "- $summary"
  echo '- No apply, state migration, lock or retained plan.'
} >>"${GITHUB_STEP_SUMMARY:?}"
