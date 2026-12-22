# Phone-first Planning → GitHub Issues → Feature Branches → Pull Requests

## What is an Issue versus a branch?

- **GitHub Issue:** describes a feature, bug or documentation task. It is the planning and discussion record; creating one does **not** change code.
- **Feature branch:** an isolated line of development created from `main` for the approved issue. Example: `feature_42_gmail_filtering`.
- **Pull request (PR):** proposes merging branch changes into `main`; provides a reviewable diff and CI results.

## Recommended solo-developer workflow

1. **Android / ChatGPT:** describe the idea; ask ChatGPT to inspect the latest GitHub files and existing issues before planning.
2. **Discuss:** define user value, scope, non-goals, acceptance criteria, affected frontend/backend/database components, security, cost and tests.
3. **Approve:** review the proposed Issue body before ChatGPT creates the issue.
4. **Implement:** after explicit approval, create a feature branch from `main` (or assign an authorized coding agent). Reference the issue number in the branch and PR. Title the PR `RR-<issue>: <summary>` using the linked RecruiterReply issue number without zero padding. Keep `Refs #<issue>` or `Dev-Completes: #<issue>` in the PR body because title prefixes do not drive issue reconciliation.
5. **Review:** coding agent opens a ready-for-review PR, addresses any review findings and passes required checks; Copilot review is optional, not a blocking requirement for a solo developer. For `/execute`, the owner's instruction authorizes merge and deployment to **dev** so the owner can inspect the running feature there; Windows + VS Code review is optional for dev.
6. **Release:** follow the repository's **existing** GitHub Actions build and promotion process; do not alter workflows or promote to production without explicit authorization.
7. **Close:** merge the validated PR under the authorized `/execute` dev workflow, link it to the issue, and close the issue when acceptance criteria are met. Production requires separate explicit owner approval. There is no Test stage; releases go from Dev straight to Production (#831).

## Build and DEV deployment workflow

- Feature-branch pushes without a pull request do not start `build.yml`. Use manual dispatch for early verification.
- Opening, reopening or updating a pull request targeting `main` runs `verify` once, including for drafts. A newer commit supersedes the previous run for the same pull request.
- Pushes to `main` run `verify`, then `build`, then `deploy-dev`.
- Manual dispatch runs `verify` on any branch, but runs `build` and `deploy-dev` only when dispatched on `main`.

## Pre-merge integration tests

On every PR to main, the required `verify` job runs `scripts/ci/integration.sh` after the ordinary .NET suite. The script creates a private PostgreSQL 16 cluster with generated credentials and fresh databases. Run it as a non-root user on Ubuntu 24.04 with PostgreSQL 16 server and client tools, Python 3, Node 24 and .NET 10. Use a clean checkout without local environment overrides and leave ports 5002 and 5173 free.

```bash
npm ci
npm --prefix frontend ci
npm --prefix frontend run build
npx playwright install --with-deps chromium
dotnet test backend/RecruiterReply.slnx -c Release
bash scripts/ci/integration.sh
```

With no database configuration the ordinary suite reports the PostgreSQL cases as skipped. The integration step reruns them against PostgreSQL and checks their individual TRX results. A missing case, skip, failure or database startup error fails verification. Update `scripts/ci/verify-postgres-tests.py` when renaming or adding required cases. Run the wrapper only. The inner tests exercise migration rollbacks on disposable data.

Chromium opens the built frontend and rejects optional cookies. The test checks the API response, reads the saved event directly from PostgreSQL, then verifies how the API handles identical and conflicting retries. This covers an anonymous write without external accounts. The mocked browser suite, separate consent audit job and authenticated Dev checks remain in place.

## Dev feature checks

Every new or changed user-facing feature needs an automated Playwright check against the deployed Dev site, in the same PR as the feature.

- Add a test to `tests/e2e/dev-authenticated.spec.ts`. Use the `devPage` fixture, which is already signed in to the app, and the helpers in `tests/support/devSmoke.ts`.
- Cover the main path: open the page, do the action, require the API call to succeed, and check that the result is visible. Keep edge cases in the mocked suite, which runs on every PR.
- Use synthetic data only. Do not print page content, credentials or account details in failure messages.
- If a feature cannot be checked this way, say why in the PR.

The suite runs after each Dev deployment and must pass before the release is Dev-ready. Each run uses the smoke account's monthly plan allowance, so that account needs a plan that covers the number of deployments.

## Dev issue completion

For a new Dev deployment, `dispatch-lower-acceptance.yml` starts authenticated acceptance. It then sends the returned `acceptance_run_id`, the originating `build_run_id` and `deployed_sha` to `reconcile-dev-acceptance.yml` via `workflow_dispatch` on `main`. A no-op deployment skips both dispatches. The build finishes independently so acceptance can verify the completed build.

Only `github-actions[bot]` can start automatic reconciliation on `main`. A separate read-only job polls that exact acceptance run with a 14-minute deadline. Failure, timeout or mismatched evidence leaves the issue open. After success, the writer independently verifies both run IDs, first-attempt results, current `main` SHA, deployment, smoke results and matching release evidence. It checks the merged PR, required head checks and project membership and rechecks release evidence before writing. Only a single unambiguous `Dev-Completes: #<issue>` issue can close. Partial `Refs` links and incomplete checklists keep the issue open.

Use `## Acceptance criteria` for reviewable pre-merge criteria. Add `## Post-merge validation` only for required manual tasks and include a checklist. Automation verifies CI, deployment and authenticated acceptance directly. Editing the merged PR after completing a manual task does not trigger reconciliation. The owner can apply `dev-acceptance-verified` to the linked issue while its merge commit is still the current `main` SHA. This skips polling and repeats the same verification before writing. If `main` has advanced, leave the issue open for manual review. The retry never falls back to a historical deployment.

## Feature-log priority and execution queue

GitHub Issues remain the feature log, while the linked **RecruiterReply MVP** GitHub Project (Project 2) is the authoritative active execution queue. The `Next Up` view is filtered to open Todo items and excludes Blocked items. Use the Project's `Priority` and numeric `Execution rank` fields to order eligible work; sort by Priority and then Execution rank in the Project UI. Historical `order:NN` labels may remain on older closed work for audit history, but they are not required, authoritative, or valid for new work.

Every new feature, bug, security task, or documentation task must include exactly one priority label before implementation begins. Use durable classification labels for security, database, GitHub Actions, or other long-lived categories; do not create execution-sequence labels.

- `priority:P0` — security exposure, data loss, production/release blocker, or a prerequisite for protecting an environment.
- `priority:P1` — reliability, operational correctness, supportability, or an important feature whose failure does not immediately create a security or release blocker.
- `priority:P2` — user experience, analytics, polish, or other non-blocking improvements.
Assign the highest applicable priority when an issue spans categories. Set the Project `Priority` field to match the label and assign a unique numeric `Execution rank` after considering dependencies: security and environment-perimeter prerequisites precede dependent authentication and release work; reliability and observability follow their prerequisites; experience and analytics follow the release path. Closed issues retain any historical labels and are not eligible for `Next Up`.

The issue body must state the priority rationale and list dependencies. Before `/execute` or `/execute-dev`, verify that the issue has the required `priority:*`, `phase:*`, and Project membership with `Priority`, `Execution rank`, and `Status` values. Reconcile the Project fields and durable classification labels whenever dependencies, scope, or completion status changes. Record blocked-by relationships using GitHub issue dependencies when available.

Project 2 has automatic intake and closed-item workflows enabled. New qualifying issues should enter as Todo; closing an issue should move it to Done and remove it from the active view. These workflows must not be weakened. If GitHub automation cannot be configured through the available tooling, document the missing permission and leave the existing workflow unchanged rather than approximating it in repository Actions.

## Issue template (copy into GitHub)

**Priority:** `P0`, `P1`, or `P2`, with a short rationale based on the feature log.

**Execution order:** Project `Execution rank`, including why this issue precedes or follows its dependencies. Do not add an execution-order label.

**Problem / outcome:** What user problem are we solving?

**Current behavior:** What exists in the actual repository?

**Proposed behavior:** What changes, including what must *not* change?

**Scope:** Frontend / backend / database / integrations / documentation.

**Acceptance criteria:** Checkable behaviors and edge cases.

**Security and privacy:** Authentication, authorization, secrets, customer data.

**Database impact:** Migration? Backward compatible? Existing data preserved?

**Testing:** Unit, integration, end-to-end, and manual validation.

**Deployment:** Existing workflow only; no unauthorized promotion.

**Open questions:** Any decisions required before coding.

## Accessibility review (WCAG 2.2 AA)

For new or changed user-facing flows, include the following evidence in the PR before marking it ready for review:

- **Automated:** Run an accessibility scan (such as axe in Playwright) on affected pages and states, including validation errors, dialogs, and supported light/dark themes where applicable. Fix violations in scope.
- **Manual:** Verify keyboard-only completion, logical and visible focus that is not obscured, screen-reader labels and announcements, contrast, zoom and mobile reflow, and pointer target size where applicable.
- **Report:** Record the flows, states, devices or viewport sizes, and assistive technology checked, plus results and any unverified criteria. Keep unresolved in-scope failures out of release. Do not claim conformance based on automation alone. See [W3C accessibility evaluation guidance](https://www.w3.org/WAI/test-evaluate/).
- **No UI impact:** Mark accessibility review not applicable and state why.

## Closeout for documentation-only issues

Use this manual closeout path only when the issue acceptance criteria are entirely documentation, and the merged diff changes only prose. Changing runtime behavior, deployment or test configuration, executable examples used by CI, or automation rules implemented in code is not documentation-only. This distinction does not lower the PR's risk tier or remove required reviews, checks, or exact-commit approval.

1. Confirm that the linked PR merged into the default branch and verify the documented changes on that branch. Review the merged diff and acceptance criteria, not just the file extensions or PR label.
2. If the issue mixes documentation and live work, move the remaining acceptance criteria to an explicitly linked, open issue before closing the documentation scope.
3. Leave a closeout note with the merged PR, commit, and what was verified. State that live Dev acceptance was not claimed. Close the documentation issue as completed; if it is on the project board, update its status without marking any release accepted.

Keep the existing Dev acceptance and reconciliation workflow for changes whose acceptance depends on a live release. Do not mark a failed or skipped smoke test as passed, give a release the verified label, or loosen any approval or Production gate to close a docs issue.

## Guardrails

- One focused issue and branch per independently reviewable change.
- PR titles and commit messages have separate contracts: PRs use `RR-<issue>: <summary>`; commits continue to use Conventional Commits such as `docs(workflow): clarify PR titles`.
- Never commit `.env` values or secrets.
- Dev/test/prod secrets remain in AWS; local secrets remain local.
- Local HTTPS-only is a **desired future change**, not yet established by the repository.
- No destructive EF migrations without explicit review and approval.
- Owner invocation of `/execute <issue>` expressly authorizes coding-agent source modifications, validated PR merge and deployment **to dev only** via existing GitHub Actions. Never bypass required checks or protection rules. Changes to GitHub Actions workflows, manual AWS deployments, and promotions to test/prod require separate explicit owner approval.

## Owner-approved solo-developer automation (#256)

- `/execute <issue>` and `/execute-dev <issue>` authorize implementation on a feature branch, a ready-for-review PR, CI-gated auto-merge, and deployment to Dev using the existing `main` push workflow. For a high-risk PR, the trusted integration must also record the exact owner-authenticated `/execute-dev <issue>` command on the linked PR after the final push; authorization is bound to that head SHA and expires after 24 hours. The protected REST merge path requires the workflow's least-privilege `Contents: write` permission; after a successful `GITHUB_TOKEN` merge, the trusted workflow explicitly dispatches the existing `build.yml` on `main` with `Actions: write` because token-authored pushes do not trigger another workflow. These permissions do not replace or weaken branch protection and do not authorize a PAT or administrator bypass; merge and Dev-dispatch failures remain separate outcomes.
- Apply the `execute-dev` PR label to opt in to the existing automation; it checks successful verify, Playwright and CodeQL checks and unresolved review threads. GitHub branch protection remains authoritative.
- A new push invalidates high-risk authorization. Reissue `/execute-dev <issue>` only after reviewing the final SHA. Use `/revoke-execute-dev <issue>` on the PR to revoke an active authorization. Labels and PR-authored files cannot grant owner authorization.
- A Copilot reviewer is optional and must not block a solo developer's CI-gated PR merge. A failed or pending check prevents merge.
- [Manual post-merge checks](#dev-issue-completion) keep the linked issue open until complete. All pre-merge checks, reviews and high-risk approvals still apply.
- `/execute prod` requires a separate owner command and promotes the approved immutable SHA; never promote it automatically.
- If required GitHub rules/settings cannot be verified through repository permissions, validate them in repository Settings before claiming enforcement.


### Required PR readiness on main (#923)

The main ruleset requires `PR readiness policy` from GitHub Actions (app 15368) alongside verify, test, the CodeQL gate and code scanning. Keep zero required approving reviews and an empty bypass list. GitHub identifies the Actions app, not an individual workflow. Reserve the check name for Execute PR Automation and treat workflow changes as high risk.

- Use an issue-linked managed branch or add `/execute <issue>` on a separate PR body line alongside the issue marker. A bare `Refs` line does not opt in. Complete the implementation evidence and acceptance checklist. Routine changes proceed automatically after successful checks. The trusted Dependabot patch/minor allowlist and major-update approval rules still apply.
- For high-risk changes, wait for the readiness check on the final head, review that head and issue the owner command described above. Authorization is checked at evaluation time. A rejected protected merge must return to a blocking result. After correcting a blocker, comment on the PR to request reevaluation. A new head requires a fresh grant.
- Missing scope, incomplete file lists and forks cannot obtain a pass. Import reviewed fork contributions onto a repository branch. Never run contributor code in the trusted job.
- If the check is missing or stale, inspect PR Automation Signal and Execute PR Automation for the exact head. Correct the PR metadata or rerun the signal. During an outage, pause merges and open an incident issue. Restore the trusted publisher, verify a blocked and an eligible case, and record the ruleset audit before resuming. Any emergency ruleset change requires separate owner approval. Do not use an administrator merge to skip the gate.

### Routine script tests (#927)

A PR limited to added or modified Node unit tests directly in `.github/scripts` or `.github/scripts/tests` (simple names ending in `.test.cjs`, `.test.mjs` or `.test.js`) or Python `test_*.py` files directly in the tests folder follows the routine path. Independent AI review, issue linkage, CI and readiness still apply. No owner command is needed.

The three tests run by the Terraform audit job retain owner authorization because the job can request a cloud identity token. Keep `privilegedTests` in `pr-readiness.cjs` current when granting a job credentials or write access. Mixed PRs, renamed or deleted script tests, executable helpers and workflow changes retain the existing sensitive-path rules.
