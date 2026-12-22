# GitHub Actions workflow inventory

Reviewed for issue #607 on 2026-11-08 against the workflows in `.github/workflows/`, repository references, and recent GitHub Actions runs.

## Disposition

All 21 repository workflow files have an active purpose. No workflow file met the evidence threshold for removal or disabling.

| Workflow | Trigger or caller | Disposition | Evidence |
| --- | --- | --- | --- |
| `build.yml` | Push to main, pull request targeting main, manual dispatch | Retain | Verify/build/Dev deployment path |
| `codeql.yml` | Push, pull request | Retain | Required security gate; recent successful runs |
| `check-dev-production-candidate.yml` | Manual dispatch | Retain | Read-only check that a Dev SHA is eligible for Production |
| `cognito-edge-tests.yml` | Push, pull request, manual dispatch | Retain | Cognito edge regression checks |
| `consent-audit-integration.yml` | Pull request, manual dispatch | Retain | Recent successful pull-request runs |
| `dev-issue-reconciliation-report.yml` | Schedule, manual dispatch | Retain | Scheduled read-only reconciliation reports |
| `ecr-image-retention.yml` | Manual dispatch | Retain | Backend ECR retention operation |
| `dev-production-candidate-tests.yml` | Pull request | Retain | Unit tests for the Production candidate collector |
| `dispatch-lower-acceptance.yml` | Reusable workflow caller | Retain | Starts Dev browser acceptance and dispatches reconciliation with both run IDs and the deployed SHA. Only this promotion step needs `actions: write`. |
| `email-forwarding.yml` | Pull request, manual dispatch | Retain | Plan/apply/acceptance workflow with protected inputs |
| `execute-pr-automation.yml` | Review, comment, workflow run | Retain | Protected merge and Dev execution automation; workflow token uses required repository Contents write permission |
| `frontend-seo.yml` | Pull request, manual dispatch | Retain | Frontend SEO validation |
| `image-retention.yml` | Manual dispatch | Retain | EC2 image retention operation |
| `issue-reconciliation-audit.yml` | Schedule, manual dispatch, workflow run | Retain | Read-only issue reconciliation audit |
| `lighthouse-baseline.yml` | Pull request, manual dispatch | Retain | Lighthouse performance baseline |
| `playwright-authenticated.yml` | Manual dispatch (from `dispatch-lower-acceptance.yml`) | Retain | Exact-release Dev acceptance that gates Production |
| `playwright.yml` | Push, pull request | Retain | Browser regression checks |
| `pr-automation-signal.yml` | Pull request | Retain | Unprivileged signal that makes `execute-pr-automation.yml` reevaluate a changed PR |
| `pr-readiness-tests.yml` | Push, pull request, manual dispatch | Retain | Required PR readiness contract tests |
| `private-environment-lockdown.yml` | Push, pull request, manual dispatch | Retain | Private environment guard |
| `promote-prod.yml` | Manual dispatch | Retain | Explicit Dev → Production promotion boundary; gated on exact-release Dev acceptance (#800) |
| `promote.yml` | Reusable workflow caller | Retain | Called by Dev and Production promotion paths |
| `reconcile-dev-acceptance.yml` | Bot `workflow_dispatch` on `main` from `dispatch-lower-acceptance.yml`, owner issue label | Retain | A read-only job waits for the exact acceptance run. The writer verifies current release evidence on both automatic completion and owner retry. |
| `rollback-prod.yml` | Manual dispatch | Retain | Guarded application rollback path |
| `terraform-readonly-audit.yml` | Manual dispatch | Retain | Protected read-only Terraform audit |
| `terraform-readonly-dev-app-pool.yml` | Manual dispatch | Retain | Protected read-only Dev Cognito app pool plan (#709) |

The two files shown in the historical generated reports were not repository workflows:

- `.github/workflows/workflows/codeql.yml` is a nonexistent path caused by the old heuristic report.
- The generated reports themselves were stale, included build output and dependency files, and were not authoritative workflow inventories.

## Removed (#886)

- `dev-delegation-contract.yml`: a disabled placeholder for a delegated Dev App identity (#704). It ran on every issue comment and never did anything. Its policy script, config, tests and design doc were removed with it; they remain in Git history.

## Merge candidates (not yet merged)

- `issue-reconciliation-audit.yml`, `dev-issue-reconciliation-report.yml` and `reconcile-dev-acceptance.yml` all report or reconcile issues against Dev deployments; the two daily reports could become one.
- `image-retention.yml` (EC2) and `ecr-image-retention.yml` (ECR) could be one manual retention workflow.
- `pr-readiness-tests.yml`, `dev-production-candidate-tests.yml`, `cognito-edge-tests.yml` and `private-environment-lockdown.yml` are small Node test jobs that could run as one policy-tests workflow.
- `frontend-seo.yml` and `lighthouse-baseline.yml` both run frontend SEO checks on every PR.

## Dependency checks

- `promote.yml` is referenced by `build.yml`, `promote-prod.yml`, and `rollback-prod.yml`.
- `dispatch-lower-acceptance.yml` is referenced by `build.yml` only. `promote-test.yml` was removed when Test was retired (#831).
- A caller must grant every permission a reusable workflow requests, including those of jobs whose `if` is false. Otherwise GitHub rejects the run at startup. `reusable-workflow-permissions.test.cjs` checks this for every caller.
- The active workflow names and required checks are referenced by repository documentation and contract tests.
- Recent Actions history confirms use of the CI, security, SEO, reconciliation, promotion, rollback, retention, and audit paths.
- No workflow run history or audit evidence was deleted.

## Protected merge permission contract (issue #647)

`execute-pr-automation.yml` runs from trusted `main` and uses the GitHub Actions
workflow token for its protected SHA-bound REST merge. The token explicitly
grants `contents: write` because GitHub's merge endpoint requires repository
Contents write permission. It also grants `actions: write` solely to dispatch
the existing `build.yml` on `main` after a successful merge; a merge performed
with `GITHUB_TOKEN` does not trigger another Actions workflow. These are the
minimum permissions needed for the two operations; they do not bypass required
reviews, required checks, merge queues, branch protection, or environment rules.
No personal access token is used. A rejected merge remains a reported blocker,
and a failed Dev dispatch is reported separately after the merge succeeds.

## Label cleanup

The repository had six default labels with no issue or pull-request usage: `duplicate`, `good first issue`, `help wanted`, `invalid`, `question`, and `wontfix`. They are removed as unused. Labels with historical issue usage, pull-request usage, execution automation, phases, priorities, security, or GitHub Actions classification are retained.

## Rollback

This audit is documentation-only at the workflow-file level. Reverting the issue-linked PR restores the removed generated reports. Label restoration, if needed, is a repository-settings operation and does not affect workflow execution or run history.
