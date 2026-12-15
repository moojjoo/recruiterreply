# Production readiness evidence

Evidence matrix for [#653](https://github.com/moojjoo/recruiterreply/issues/653). Every row records what was checked, when, how, and what is still open. A row is evidence only for the date and release it names. This file does not authorize a Production change.

Checked 2026-12-14 (UTC) unless a row says otherwise. Production runs `07819c5b30ad15a7311b096b03553d2acfb9d946`, deployed manually on 2026-11-15.

| Area | Status | Evidence (2026-12-14 unless noted) | Remaining work / owner issue |
| --- | --- | --- | --- |
| Backend logging | **Pass (restored today)** | Prod logs had stopped on 2026-11-15 19:14 UTC. Cause: the manual deployment used a stale, untracked compose file on the host that had no `logging:` block, so the container ran with `json-file`. With owner approval, the container was recreated from the same image using the tracked compose file at `07819c5`. Log events reached `/recruiterreply/prod/backend` at 19:29 UTC. | PR #859 makes deployments fail when a backend does not use `awslogs` with its environment's log group. #854 |
| Alerting | **Partial** | SNS topic `recruiterreply-backend-alerts` created with an email subscription. Error alarms for dev/test/prod and the new `recruiterreply-prod-backend-logs-missing` alarm (3 hours with no events, missing data treated as breaching) send ALARM and OK notifications to it. | The owner must confirm the subscription, then a test alert must be received. Terraform for these resources is in PR #859. #854 |
| Database backups | **Pass** | `recruiterreply-postgres-backup@prod.timer` runs daily at 02:00 UTC. Last run 2026-12-14 02:00 succeeded and uploaded an encrypted dump to the backup bucket. The `prod/` prefix holds 31 daily dumps. | None |
| Database restore drill | **Pass** | `recruiterreply-postgres-restore-test@prod.timer` runs monthly. On 2026-12-01 03:00 UTC (and on 2026-11-01) it logged "Restore verified in isolated, temporary database" and exited 0. The next run is 2027-01-01. This closes the restore-drill gap recorded in #586 and the 2026-11-17 checkpoint. | Production-scale recovery time is not yet measured. |
| Live billing | **Pass with one finding** | Live Stripe renewals are being charged and `invoice.paid` webhooks are delivered (2026-12-12 renewal: payment succeeded, invoice marked paid, no webhooks pending). The four #544 live prices ($24/$229, $49/$469, inclusive tax) are active alongside older prices kept for existing subscribers. | **Finding:** live Stripe has two webhook endpoints, `https://api.recruiterreply.com/api/billing/webhook` and an older `https://recruiterreply.com/api/billing/webhook`. A 2026-12-12 `customer.subscription.updated` event still shows one pending delivery, which points to one endpoint failing. Each endpoint has its own signing secret, and the backend verifies only one. Disabling the stale endpoint is a live Stripe change that needs owner approval. |
| Prices in the running release | **Gap** | Production runs a 2026-11-15 release. Dev has a month of newer billing fixes (for example #850, ignoring stale Stripe events). | Promote a current, Dev-accepted release. The Production promotion path is being reworked under #800/#831. |
| Runtime security patch | **Gap** | Production's image predates the .NET 10.0.16 fix for GHSA-jhxf-6qff-p2jg. The package pin is merged (PR #836). | Needs the next approved Production promotion. #835 |
| Production sign-in | **Known state** | Per PR #853's checks, Production `/api/auth/cognito/start` returns 503 and legacy Google sign-in serves 200, so Production still uses legacy sign-in. | Cognito/Google acceptance on Dev: #649, #766. |
| GitHub release record | **Gap** | GitHub's latest successful `prod` deployment is `c5a8f44` (2026-11-08), but `07819c5` is running. Rollback validation selects targets from these records. | Record `07819c5` as a successful `prod` deployment, or let the next promotion supersede it. #854 |
| Hosted Checkout and entitlement transitions (Dev sandbox) | **Open** | The 2026-11-17 checkpoint still applies: catalog and pricing pass, and Stripe test-clock lifecycle passed in PR #692, but no exact-release hosted Checkout run with a mapped app user has been recorded. | Needs a dedicated Dev sandbox account. #544, #653 |

## How these checks were run

All checks were read-only except the owner-approved #854 steps listed above (one container recreate, the SNS topic and subscription, and alarm updates). Host checks ran through SSM `AWS-RunShellScript` on the shared EC2 host, using `docker inspect`, `systemctl show`, and `journalctl`. Stripe checks were read-only `GET` calls for webhook endpoints, prices, and events. No secrets, customer identifiers, or payment details are recorded here.

## Checkpoint 2026-12-15 (UTC)

Read-only re-check after the 2026-12-15 Production promotion. Production runs `1a4a8ec` (Promote to Prod run [49440343950](https://github.com/moojjoo/recruiterreply/actions/runs/49440343950)). `main` is at `06c8a22`, which adds documentation only. Rows below supersede the 2026-12-14 rows where they overlap.

**Decision: GO for existing customers on the current release. NO-GO for paid acquisition until the blockers below are closed.** This is an evidence assessment, not a Production change authorization.

| Area | Status | Evidence (2026-12-15) | Remaining work / owner issue |
| --- | --- | --- | --- |
| Running release and runtime patch | **Pass** | Production backend `recruiterreply-backend-prod` runs the image promoted from accepted Dev release `1a4a8ec` on .NET 10.0.16 (#835 closed). | None |
| GitHub release record | **Pass** | Latest `prod` deployment is `1a4a8ec`, state `success`, 2026-12-15 01:45 UTC. | None |
| Exact-release Dev acceptance | **Pass, gate tightened** | Dev deploy [49448835747](https://github.com/moojjoo/recruiterreply/actions/runs/49448835747) passed the OIDC `/api/health/ci` smoke (the original #694 401 no longer reproduces). Acceptance [49450592954](https://github.com/moojjoo/recruiterreply/actions/runs/49450592954) verified exact SHA and digest `sha256:85c26d15…9119`, then 8 passed. | PR #880 adds per-journey outcomes and before/after CI identity checks. #694 |
| Alerting | **Pass** | SNS `recruiterreply-backend-alerts` email subscription is confirmed. Alarms `prod-unhandled-errors`, `prod-backend-logs-missing` and `dev-unhandled-errors` are enabled and `OK`. Prod backend logs via `awslogs`. | Remove the `test-unhandled-errors` alarm with Test retirement. #831 |
| Database backups | **Pass** | `recruiterreply-postgres-backup@prod` last ran 2026-12-15 02:00 UTC, exit 0. | `backup@test` now fails nightly (exit 1) because the Test DB was dropped; disable its timer. #831 |
| Database restore drill | **Pass** | Monthly isolated restore (2026-12-01) passed; next 2027-01-01. | Production recovery time still not measured. |
| Leftover restore container | **Finding** | Container `recruiterreply-restore-test` (created 2026-10-11, no ports) still holds full copies of `recruiterreply_prod`, `recruiterreply_dev`, `recruiterreply_test` and `recruiterreply_restore_20261012`. That is an untracked copy of customer data. | Owner approval to remove it. #653 |
| Public site and TLS | **Pass** | `recruiterreply.com` 200; `www` and `http://` 301 to `https://recruiterreply.com/`; `robots.txt` and `sitemap.xml` 200; certificate valid to 2027-07-01. `api.recruiterreply.com/health` 200. Prod backend port 5003 did not answer on the host's public IP. | None |
| Security response headers | **Fail** | `recruiterreply.com` returns no HSTS, `X-Content-Type-Options`, `X-Frame-Options` or `Referrer-Policy`. No CloudFront response headers policy exists. | PR #882 (owner applies a targeted plan). CSP needs a separate report-only rollout. #653 |
| Production sign-in | **Known state** | `api.recruiterreply.com/api/auth/cognito/start` still returns 503; Production uses legacy Google sign-in. | Sign-in work #712/#737/#768. |
| Live billing | **Pass with gap** | Live renewals and `invoice.paid` webhooks work (2026-12-14). The stale `recruiterreply.com` webhook endpoint was disabled 2026-12-14. | Hosted Checkout to mapped entitlement still unproven in the Dev sandbox. #655/#516 |
| Application rollback | **Gap** | Last rollback run [42520837415](https://github.com/moojjoo/recruiterreply/actions/runs/42520837415) was 2026-11-08 against an older target. Not rehearsed for the current release path. | Owner-approved rollback rehearsal (Production change). #653 |
| Cost | **Pass** | Monthly budget $45 with $22.51 actual spend; CloudWatch observability budget $10 with $0. Host disk 66% used. | None |

### Blockers for paid acquisition
1. Apply PR #882 security headers.
2. Prove hosted Checkout through mapped entitlement in the Dev sandbox (#655/#516).
3. Remove the leftover `recruiterreply-restore-test` container (owner approval).
4. Rehearse rollback for the current release (owner approval).

### How these checks were run
Read-only: SSM `AWS-RunShellScript` on the shared host (`docker ps/inspect`, `systemctl`, `curl`, `openssl`), CloudWatch `DescribeAlarms`, SNS `ListSubscriptionsByTopic`, Budgets `DescribeBudgets`, CloudFront `ListDistributions`, GitHub deployments and Actions job logs. No secrets, customer identifiers or payment details are recorded.
