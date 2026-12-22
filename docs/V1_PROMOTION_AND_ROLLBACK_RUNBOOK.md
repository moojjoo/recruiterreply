# v1.0.0 Production promotion and rollback rehearsal runbook (#933)

This runbook prepares the #933 rehearsal under #653. It does not approve anything. Promotion, any migration, and the rollback and return window each need their own explicit approval from the repository owner, recorded in #653 before the matching step starts.

Use only the existing protected workflows: `check-dev-production-candidate.yml`, `promote-prod.yml` and `rollback-prod.yml` (both call `promote.yml`).

## 1. Inventory (read-only, 2026-12-19 16:35 UTC)

Sources: GitHub deployments, runs and release-manifest artifacts. ECR `DescribeImages` and `DescribeRepositories`. One read-only SSM command on the shared host (`docker ps`/`inspect`/`images`, local health curls, `df`). Public GETs of `recruiterreply.com`.

### Current healthy Production (proposed rollback target)

| Item | Value |
| --- | --- |
| Deployed SHA | `1a4a8ec94b451ee2e6afda852711a0135e0b5c92` |
| Promotion run | [49440343950](https://github.com/moojjoo/recruiterreply/actions/runs/49440343950), manifest `deployed_at` 2026-12-15T01:45:38Z |
| Build run | [49437173802](https://github.com/moojjoo/recruiterreply/actions/runs/49437173802) |
| Backend digest | `sha256:5834f852c4d9ecdf0306a55fa8b53576219c8abdcfc762e5d90fb4bf52575a90` (ECR tag = manifest = running `recruiterreply-backend-prod`) |
| Frontend digest | `sha256:57a47bf24d53cbca92b3aadff3891c8a7b9f949a280c935d71e84110ddab240a` (CloudFront `EHWW9BKSSF64L`) |
| Host state | `backend-prod` up 4 days, 0 restarts, `127.0.0.1:5003/health` 200. Public `/` and `api.recruiterreply.com/api/health` 200 |
| Auth mode | `config.js` reports `AUTH_MODE: "legacy"`. `promote-prod.yml` and `rollback-prod.yml` do not pass `auth_mode`, so `promote.yml` uses its `legacy` default. Dev uses `cookie` |
| Rollback eligibility | Successful prod deployments 8554510245 and 8554438839 |
| Artifacts expire | `frontend-dist-`, `backend-release-` and `release-manifest-1a4a8ec…`: 2027-03-15T01:19Z. `release-manifest-prod-1a4a8ec…`: 2027-03-15T01:40Z |
| Local image | Present on host (`5834f852c4d9`) |

### Previous Production release (not an authorized target)

| Item | Value |
| --- | --- |
| SHA | `c5a8f44846baae0267dfbc89c5db6ae9fac8a9eb` (rollback restoration of 2026-11-08, run [42520837415](https://github.com/moojjoo/recruiterreply/actions/runs/42520837415)) |
| Backend / frontend digest | `sha256:b2ab83ca1ef83d100eb643fe1579de5f3096b2f8c088908e4945baccb91fb8b3` / `sha256:73cd289b61c17dfd21a2f7478cd00a1069f85929a071f35b99baa04132ef7814` |
| Retained | In ECR and on the host. Build artifacts (run 42514301520) expire 2027-02-06T19:17Z |
| Status | Never validated against the 21-migration candidate schema and lacks a month of fixes. Do not use it unless #932 separately validates it and the owner approves it |

Hazard: GitHub also records a successful prod deployment for `36e6e378…`. That was the dispatch ref of the 2026-11-08 rollback run and was never deployed as an application. `rollback-prod.yml` would accept it. Only target a SHA that has a `release-manifest-prod-<sha>` artifact.

### Dev candidate as of this inventory

| Item | Value |
| --- | --- |
| SHA | `32ddde91ef72e0926c9c3392217486b8e7727481` (main HEAD) |
| Verifier | Local read-only `collect-dev-production-candidate.cjs`: **ELIGIBLE**. Dev deployment 8689653321, build [50506452308](https://github.com/moojjoo/recruiterreply/actions/runs/50506452308), acceptance [50507061021](https://github.com/moojjoo/recruiterreply/actions/runs/50507061021) |
| Backend digest | `sha256:171410a1deb26767abfb3bd1f5e52c8f2fb96fa454176b81d4edfd5b1bacf37e` (ECR tag = manifest = running `recruiterreply-backend-dev`) |
| Frontend digest | `sha256:ead63940b3abf3dce9a4810be446c6081c6c6648cdbd6c4443dfe824cd7b7753` |
| Artifacts expire | 2027-03-19T15:42Z |

The candidate is provisional. Any later main build replaces it, and the earlier `1b14245a` candidate in #653 is already stale. At execution, run the verifier again and record the exact SHA and digest it accepts.

### Retention facts that affect recovery

- ECR `recruiterreply-backend` held 659 images (76 untagged), with **mutable** tags and no lifecycle policy. The manual ECR retention workflow's policy keeps 10 Dev, 5 Test and 4 Prod builds. The host keeps in-use images plus the last 3 releases per environment. Rollback pulls from ECR by digest.
- `promote.yml` resolves the digest from the SHA tag. It then requires that digest to match the build's `release-manifest` and `backend-release` manifests, so a re-tagged image fails closed.
- Rollback and return need unexpired `frontend-dist-<sha>`, `backend-release-<sha>` and `release-manifest-<sha>` artifacts in a successful build run. Artifacts are kept for 90 days.
- Host: root disk 29%. PostgreSQL `recruiterreply-postgres` is healthy, with 0 restarts and start time 2026-12-15T18:16:26Z. The Dev and Prod databases share this container.

## 2. Schema compatibility

#932 owns the migration review. Do not duplicate it here. Facts for this runbook:

- Source migrations: 19 at `1a4a8ec` and 21 at the candidate. The two additions are `20261215172600_AddSupportTickets` (new table `support_tickets` plus indexes) and `20261215180000_AddStripeBillingFeesAndTax` (nullable `fee_minor` and `tax_minor` on `stripe_billing_events`). `1b14245a` and `32ddde91` have the same migrations.
- Both migrations look additive. #653 records a local billing test on one disposable database across `1a4a8ec → 1b14245a → 1a4a8ec → 1b14245a`, with migration counts 19 → 21 → 21 → 21.
- In the Production Compose service, `Database:AutoMigrate` is not set (only Dev and Test set it). Secrets and environment overrides can change this. Require an authorized operator to attest effective false for both builds without exposing secrets or stop. The rollback workflow skips its migration step (`skip_database_migration: true`).
- **Gate:** #932 must confirm the actual Production migration history, the generated SQL, and that `1a4a8ec` works with the 21-migration schema. Until then the statement "the prior app works with the candidate schema" is unverified.

## 3. Preconditions (all required before promotion approval)

Record each result in #653 with a link. Any open item is a NO-GO.

1. **#930** security headers applied and verified.
2. **#931** hosted Checkout and persisted upgrade verified in Dev.
3. **#932** migration review signed off. It also supplies the reviewed migration-script digest, backup freshness and the restore evidence.
4. **#766** Google sign-in acceptance verified in Dev.
5. **#831** infrastructure safety decision recorded. A Prod deploy renders Compose from a fresh checkout, and `backend-prod` keeps `depends_on: postgres`. The shared PostgreSQL container, and with it the Dev and Prod databases, may restart during each of the three transitions. The owner either accepts this risk inside the downtime budget or defers the rehearsal.
6. **Auth mode:** Production is `legacy`, while Dev acceptance covers `cookie`. Before promotion, repeat the session, CSRF and cross-account isolation checks for the Production mode (`legacy`) with owner-controlled test accounts, and cross-check account linking with #712. Changing Production to `cookie` requires a workflow change and is not part of this runbook.
7. **Candidate evidence:** check the exact SHA again on the day (§4 step 1). Reject evidence from any other SHA or digest, from rerun attempts, or from a build that a newer main build supersedes.
8. **Rollback target revalidated** on the day:
   - `1a4a8ec` is still the latest successful Production deployment, with a prod release manifest.
   - Its ECR tag still resolves to `sha256:5834f852…5a90`.
   - All three build artifacts are unexpired.
9. **Change freeze:** no merges to main and no Dev deploys during the window. The candidate must stay the latest main build. GitHub records prod deployments under the dispatch ref, and shared-host lock contention should be avoided. Schedule outside the 09:17 UTC daily image-retention run. Freeze standalone retention applies. Each actual deployment, including rollback and return, runs built-in EC2 image cleanup. Require explicit owner acceptance of that cleanup or stop. After each transition inspect warnings and confirm both releases remain recoverable by digest before proceeding.
10. **Approvals recorded in #653:**
    - (a) Production promotion of the exact SHA.
    - (b) The migration: the exact `database_authorization` string.
    - (c) The rollback-and-return window.

## 4. Procedure

The operator is the repository owner or someone the owner names. All commands dispatch from `main`. Every `promote.yml` job waits for the `prod` environment reviewer (owner-only). Record the UTC time of each step. Replace `<CANDIDATE_SHA>` with the full candidate SHA.

### P0: Baseline (before promotion)

Run the §5 checks against `1a4a8ec`.

### Step 1: Confirm the candidate (read-only)

```bash
gh workflow run check-dev-production-candidate.yml --repo moojjoo/recruiterreply --ref main \
  -f approved_sha=<CANDIDATE_SHA>
```

The result must read **ELIGIBLE** and show the expected backend digest. A local equivalent is `APPROVED_SHA=<CANDIDATE_SHA> node .github/scripts/collect-dev-production-candidate.cjs` (it makes GitHub GET calls only).

### Step 2: Promote (approval a, plus b if migrations are pending)

```bash
gh workflow run promote-prod.yml --repo moojjoo/recruiterreply --ref main \
  -f expected_sha=<CANDIDATE_SHA> \
  -f database_authorization=<CANDIDATE_SHA>:sha256:<MIGRATION_SCRIPT_DIGEST>
```

- `<MIGRATION_SCRIPT_DIGEST>` is the SHA-256 of the idempotent script that #932 reviewed. That script is generated at the candidate SHA exactly as `promote.yml` generates it: `dotnet tool restore && dotnet restore && dotnet ef migrations script --idempotent`, with the UTF-8 BOM stripped.
- If the workflow computes a different digest, the gate refuses before any mutation. Stop. Never retry with a guessed value.
- With pending migrations, `promote.yml` writes a `pg_dump` to `/home/ubuntu` on the same host before applying SQL. That dump is the only recovery point the workflow creates. Off-host backup and restore evidence come from #932.
- Approve the `promote / promote` job, then the `search-engine-discovery` job.
- In the job log, confirm: the verified backend digest equals the accepted digest, "Migrations in script" lists the expected migrations, the backend health check passed, both smoke steps passed, and the release-manifest artifact was uploaded.

### P1: Verify the candidate

Run the §5 checks against the candidate.

### Step 3: Roll back to the prior release (approval c)

```bash
gh workflow run rollback-prod.yml --repo moojjoo/recruiterreply --ref main \
  -f target_sha=1a4a8ec94b451ee2e6afda852711a0135e0b5c92 \
  -f confirmation=ROLLBACK:1a4a8ec94b451ee2e6afda852711a0135e0b5c92
```

- This restores the application only. It runs no migration and no database restore, and the database stays at 21 migrations.
- `record-target-deployment` must succeed. Otherwise the deployment history will not show `1a4a8ec` as live, and the return step will be refused.
- Measure recovery time from the rollback decision through a passed P2 check, including approval wait.

### P2: Verify the prior release

Run the §5 checks against `1a4a8ec` on the candidate schema.

### Step 4: Return to the candidate (inside approval c)

```bash
gh workflow run rollback-prod.yml --repo moojjoo/recruiterreply --ref main \
  -f target_sha=<CANDIDATE_SHA> \
  -f confirmation=ROLLBACK:<CANDIDATE_SHA>
```

Use `rollback-prod.yml` for the return, not `promote-prod.yml`. `promote-prod.yml` finds the existing `release-manifest-prod-<CANDIDATE_SHA>` and skips redeployment.

### P3: Verify the return

Run the §5 checks against the candidate. Then record the final state (§7).

## 5. Verification at P0, P1, P2 and P3

1. **Identity:**
   - The run's release manifest matches the intended SHA, backend digest and frontend digest.
   - A read-only host check (`docker inspect --format '{{.Config.Image}}' recruiterreply-backend-prod`) shows the same digest.
   - `https://recruiterreply.com/config.js` shows `API_BASE_URL: "https://api.recruiterreply.com/api"` and `AUTH_MODE: "legacy"`.
2. **Health:**
   - `https://recruiterreply.com/` returns 200 with the prerendered root.
   - `https://api.recruiterreply.com/api/health` returns 200.
   - The backend container's restart count is unchanged.
   - PostgreSQL is healthy. Record whether its start time changed (#831).
   - Dev health is still 200.
3. **Sign-in:** an owner-controlled Production test account signs in (legacy mode), loads the dashboard, refreshes a deep link and signs out. Then re-check that the session is gone. Never use customer accounts.
4. **Billing:**
   - `GET https://api.recruiterreply.com/api/billing/plans` returns the approved catalog.
   - The test account's plan and limits are unchanged across all points.
   - Do not run a live checkout, charge, refund, or Stripe setting change.
5. **Data integrity:**
   - The Production `__EFMigrationsHistory` count stays at 21 from P1 onward. Use the same read-only query as `promote.yml`.
   - The test account's existing records are unchanged.
   - There are no new 5xx errors in `/recruiterreply/prod/backend` logs.

## 6. Limits, stop conditions and ownership

These are conservative defaults until the owner confirms or changes them in #653.

- **Allowed downtime:** at most 5 minutes of API or site unavailability per transition, and at most 15 minutes in total across the window. Baselines: the 2026-12-15 promotion job took 3m04s, and the 2026-11-08 rollback run took 2m23s end to end.
  - The frontend uploads to S3 (`--delete`) and invalidates CloudFront before the backend is recreated. For a few minutes, a new frontend may call the old backend.
  - A PostgreSQL restart also interrupts Dev.
- **Recovery time objective:** a verified P2 state within 30 minutes of the rollback decision, including the approval wait.
- **Recovery point:** no data loss. The database is never downgraded. The rollback does not restore the database.
- **Stop conditions:** stop, keep or restore the last verified state, and record the failure in #653 if any of the following occurs.
  - Any precondition, approval, backup, gate or artifact is missing.
  - The verifier result is not ELIGIBLE, or its digest differs.
  - The migration gate refuses, or the migration or backup fails.
  - A health or smoke check fails, or a downtime limit is exceeded.
  - PostgreSQL does not return to healthy.
  - Sign-in, billing or data integrity fails at any point.
  - `record-target-deployment` fails.
  - Something unexpected changes on Dev.
  - Return verification fails. This also stops publication of v1.0.0.
- **Partial failure at any step:** stop and compare the actual S3 frontend, running backend digest, database state and deployment records. A failed run may already have changed files or containers while GitHub still lists the previous SHA as current. Ordinary rollback refuses that target. For a failed step 2, check the separate #963 path below. Escalate any other failure or uncertainty to the owner. Never bypass the gate or assume the previous build is running.
- **If P1 fails:** roll back (step 3) only if the rollback is already approved. Otherwise stop, and the owner decides.
- **If P3 fails:** stay on, or roll back to, `1a4a8ec`. Database recovery follows #932/#586 under a separate approval.
- **Recovery owner:** the repository owner. That person approves each Production step, decides the go/no-go, and decides any database recovery.

### Partial promotion recovery (#963)

Use this path only after a failed step 2 leaves the application mixed or unhealthy. Stop the rehearsal and keep the change freeze in place. Ordinary rollback and return still use steps 3 and 4 after a successful promotion.

1. Record the actual frontend, backend, database and deployment state in #653. An attempted S3 sync can partially delete or replace files even if it fails. Verify schema compatibility, effective auto-migration settings, prior artifacts and image digests again. If the database state is unsafe or unclear, stop and escalate under #932.
2. Require the latest Production promotion on unchanged `main` to be a failed first attempt. Its deployment job must have failed within 24 hours, during or after the frontend sync and before the release manifest upload. The two newest `prod` deployments must be that failed job and the preceding successful promotion with its unexpired manifest. A cancelled or rerun promotion, discovery-only failure, intervening deployment, prior rollback or ambiguous evidence is ineligible.
3. Obtain separate explicit owner approval in #653 for that failed run ID and the full healthy target SHA. Dispatch `rollback-prod.yml` once from `main` with `failed_run_id` set to the numeric promotion run ID, `target_sha` set to the previous verified 40-character SHA, and `confirmation` exactly `RECOVER:<failed_run_id>:<target_sha>`.
4. Validation runs before the protected job waits for approval and the shared-host lock. Before approving the `prod` job, verify the freeze still holds, no competing operation is queued or running, and the evidence remains current. Account for the pending recovery job's own deployment record. Reject the request if anything changed. Never rerun jobs or work around refused validation.
5. Confirm forced application redeployment with database migration skipped, successful `record-target-deployment` and all P2 checks. Record the decision, failed and recovery runs, elapsed time and final state in #653. Leave the candidate on hold. A fresh promotion requires fresh approval. Never restore or downgrade the database through this path.

## 7. Evidence to record in #653

- The environment, the UTC date and times, and the operator role.
- Each approval (a, b, c) with the exact SHA or authorization string.
- The verifier result (deployment, build and acceptance run IDs, and digest).
- Run links for steps 1–4.
- For each of P0–P3: the SHA, backend and frontend digests, the five check results, and the PostgreSQL start time and restart count.
- The measured downtime per transition and the recovery time.
- The final running SHA and digests.
- Any exception and its owner, and the pass/fail decision.

Sanitize everything. Do not include credentials, cookies, tokens, customer data or raw AWS responses.

## 8. Not authorized by this runbook

- Any deploy, promotion, rollback, tag, release publication or workflow dispatch without the matching recorded owner approval.
- Any database downgrade, restore, `down` migration, manual SQL, or change to Production data.
- Changes to workflows, Terraform, CloudFront, IAM, the host `.env`, the Production auth mode, or Stripe or payment settings.
- Standalone ECR or EC2 retention applies, manual deletion and container removal. The built-in cleanup requires the approval in §3.9.
- Live charges, and use of customer accounts.
- Rollback targets other than the approved previous release or the approved candidate during the return window, and any SHA without a `release-manifest-prod-<sha>` artifact.
