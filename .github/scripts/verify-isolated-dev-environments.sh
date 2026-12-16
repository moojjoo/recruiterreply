#!/usr/bin/env bash
# Verify that the RR-831 environments are inactive. Never print variables, secrets or tokens.
set -euo pipefail
repo=repos/moojjoo/recruiterreply

# The repo is user-owned. Reassess inherited Actions variables after any transfer.
gh api "$repo" | jq -e '.owner.type == "User" and .owner.id == 6118065' >/dev/null
gh api --paginate "$repo/actions/variables" |
  jq -se 'length > 0 and all(.[]; (.variables | type) == "array") and all(.[].variables[]; .name != "RR831_APPROVED_MAIN_SHA")' >/dev/null

for mode in provision recover; do
  target="$repo/environments/terraform-isolated-dev-$mode"
  gh api "$target" | jq -e '
    .can_admins_bypass == false and
    .deployment_branch_policy == {custom_branch_policies: true, protected_branches: false} and
    ([.protection_rules[] | select(.type == "required_reviewers") | .reviewers[] |
      [.type, .reviewer.id]] == [["User", 6118065]])' >/dev/null
  gh api "$target/deployment-branch-policies" | jq -e '
    .total_count == 1 and .branch_policies[0].type == "branch" and
    .branch_policies[0].name == "main"' >/dev/null
  for kind in variables secrets; do
    gh api "$target/$kind" | jq -e '.total_count == 0' >/dev/null
  done
  echo "Verified $mode environment: main only, owner review, no admin bypass, no variables or secrets."
done
