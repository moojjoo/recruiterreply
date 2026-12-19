# v1.0.0 Production migration review (#932)

Read-only review for [#932](https://github.com/moojjoo/recruiterreply/issues/932) under [#653](https://github.com/moojjoo/recruiterreply/issues/653). It covers planning and verification only. It does not approve a deploy, a migration, a rollback or a restore.

| Field | Value |
| --- | --- |
| Date | 2026-12-19 (UTC) |
| Operator | Claude agent, read-only review |
| Reviewed candidate | `origin/main` at `32ddde91ef72e0926c9c3392217486b8e7727481` |
| Current Production release | `1a4a8ec94b451ee2e6afda852711a0135e0b5c92`. GitHub `prod` deployments were recorded 2026-12-15 01:36–01:45 UTC. |
| Production migration level | 19 applied. The latest is `20261214210000_AddAiUsageCosts`. |
| Pending for the candidate | `20261215172600_AddSupportTickets` and `20261215180000_AddStripeBillingFeesAndTax` |
| Candidate script digest | `sha256:2b290a0aa9e7cc36b57aa2545c6aba3687e38f0976f4ecf61151cf558a58cbb3` |
| Decision | **Pass with conditions.** The pending SQL is additive, and it preserved data in the local rehearsal. Production execution stays blocked until the owner approvals in [Owner approvals](#owner-approvals-required) are given. |

## 1. Production migration history

On 2026-12-19 at 16:35 UTC, one read-only SSM `AWS-RunShellScript` command ran on the shared host. It returned `Success`. It ran `SELECT "MigrationId","ProductVersion" FROM "__EFMigrationsHistory" ORDER BY 1` against `recruiterreply_prod` inside `recruiterreply-postgres`. It also read catalog metadata: database sizes, `pg_stat_user_tables` sizes and estimates, systemd timers, journal lines from the backup and restore units, and backup file listings. It read no application rows, made no writes and restarted nothing.

- Production is on PostgreSQL 16.14 and holds 19 history rows. Rows 1–12 and 14–15 have ProductVersion 10.0.12. `AddUserIdentities` and rows 16–19 have 10.0.15.
- Production lacks only the two pending migrations above. Nothing in the history is missing from source, and nothing is out of order.
- Dev (`recruiterreply_dev`) already has all 21 migrations, including both pending ones. This command did not read when they were applied.
- The `recruiterreply_test` database no longer exists on the shared host.
- Production database size: 10.3 MB. Tables the pending SQL touches: `users` has about 1.6k rows (0.7 MB). `stripe_billing_events` has 0 estimated rows.

**Reproducibility check.** The 2026-12-15 pre-migration backup is named `recruiterreply_prod_backup_20261215014419_1a4a8ec_5fde796.dump`. Its digest suffix `5fde796` matches a script regenerated here: `dotnet ef migrations script 0 20261214210000_AddAiUsageCosts --idempotent` with the pinned dotnet-ef 11.0.1 gives `sha256:5fde79611a95…`. This short prefix corroborates the backup naming convention only. It cannot prove which SQL ran or guarantee deterministic generation.

## 2. Pending migrations: Up, Down and risk

The idempotent range script covers `AddAiUsageCosts` to `AddStripeBillingFeesAndTax`, digest `sha256:b548e4e09b7a…`. Each migration runs in its own transaction.

| Migration | Up | Down | Lock and downtime risk | Previous app (1a4a8ec) on new schema |
| --- | --- | --- | --- | --- |
| `20261215172600_AddSupportTickets` | `CREATE TABLE support_tickets`, 16 columns, PK and FK to `users(id)` `ON DELETE CASCADE`. Adds three b-tree indexes on the new empty table. | `DROP TABLE support_tickets`. **Destructive**: deletes all tickets. | The FK takes `SHARE ROW EXCLUSIVE` on `users`. That blocks user writes, not reads, for the length of the transaction, whose duration depends on contention and host load. No table is rewritten. Building indexes on an empty table needs no `CONCURRENTLY`. | Compatible. The old build never references the table. Deleting a user also cascades to that user's tickets. |
| `20261215180000_AddStripeBillingFeesAndTax` | Raw SQL adds `fee_minor` and `tax_minor` to `stripe_billing_events`. Both are nullable `bigint` with `CHECK (>= 0)`. | `DROP COLUMN fee_minor, DROP COLUMN tax_minor`. **Destructive**: loses fee and tax values. | Takes `ACCESS EXCLUSIVE` on `stripe_billing_events`. Nullable columns with no default cause no rewrite. Validating the `CHECK` scans the table, whose estimated row count of zero may be stale. | Compatible. The 1a4a8ec ledger `INSERT` and `SELECT` name their columns explicitly, so the new nullable columns are ignored. |

Other notes:

- **No NOT NULL column is added to an existing table, nothing is backfilled and no data is transformed.** The `Up()` methods meet rules 2–3 of `docs/DATABASE_MIGRATION_POLICY.md`. `dotnet ef migrations has-pending-model-changes` reports no drift.
- **Lock queueing.** Neither the script nor the `psql` call in `promote.yml` sets `lock_timeout`. If a long or idle-in-transaction session holds a lock on `users` or `stripe_billing_events`, the DDL waits behind it, and every later query on that table queues too. The nightly `pg_dump` at 02:00 UTC takes about 9 s and holds `ACCESS SHARE` on every table. See the stop conditions.
- **Gate output.** `.github/scripts/migration-gate.cjs` reports `destructive: true` for the full candidate script. The matches are `DROP INDEX "IX_user_identities_user_id_provider"` and `ALTER COLUMN profile_picture_url` from migrations Production already applied. Both sit behind `IF NOT EXISTS` history guards, so they do not run in Production. The pending range alone is `destructive: false`. The approver should note that this flag is a false positive and approve with that understood.
- **Partial-failure state.** The two migrations commit separately. If the second one fails, the database stays at 20 migrations. The previous app and that schema are compatible, and re-running the same idempotent script resumes.
- **The candidate needs the new schema.** The candidate ledger writes and reads `fee_minor` and `tax_minor`. Never deploy the candidate with `skip_database_migration: true`, and never run `Down()` while the candidate is serving.
- **Rollback safety.** An application rollback to 1a4a8ec leaves the schema at 21 migrations. That combination was tested and works, so the schema does not need to be rolled back. `Down()` deletes data. It requires separate destructive-operation approval and a fresh backup first (`DATABASE_MIGRATION_POLICY.md` rule 2).

## 3. Generated scripts and digests

`backend/`, dotnet-ef 11.0.1 (pinned in `.config/dotnet-tools.json`), EF Core 10.0.15. No database connection was used. Output was produced as `promote.yml` produces it: UTF-8 BOM stripped, no `--from`.

| Script | Command | SHA-256 |
| --- | --- | --- |
| **Candidate artifact (what `promote.yml` hashes and runs)** | `dotnet ef migrations script --idempotent` | `2b290a0aa9e7cc36b57aa2545c6aba3687e38f0976f4ecf61151cf558a58cbb3` (1,122 lines) |
| Production-level base (rehearsal) | `… script 0 20261214210000_AddAiUsageCosts --idempotent` | `5fde79611a9517ee364e23ef3df7483851842ac2f702f55ede4007effae04b2c` |
| Pending range | `… script 20261214210000_AddAiUsageCosts 20261215180000_AddStripeBillingFeesAndTax --idempotent` | `b548e4e09b7af748b59c4e7b30ffaf39f2e463ab17eed9af82e8a3e447f99342` |
| Down range (not for execution) | `… script 20261215180000_AddStripeBillingFeesAndTax 20261214210000_AddAiUsageCosts --idempotent` | `440de19a691a190207badded3be36ca1ea9abaafbf9860f51ee9c62740f2a6ae` |

Regenerate with the exact source, EF runtime, provider and toolchain used for promotion. The migration authorization binds the release SHA as well, as `<sha>:sha256:<digest>`. **Re-check before approval if either the candidate SHA or the digest changes.**

## 4. Local rehearsal on disposable data

This ran on a throwaway PostgreSQL 16.15 (local `initdb`, loopback only, deleted afterwards). All data was synthetic: 200 users, 500 messages and 100 billing events in all four fact types. No deployed database was contacted.

| Step | Result |
| --- | --- |
| Apply the Production-level base script | 19 migrations |
| Apply the candidate artifact (`2b290a0a…`) with `psql -v ON_ERROR_STOP=1`, as `promote.yml` does | 21 migrations in 73 ms |
| Checksums of pre-existing rows and columns (`users`, `messages`, `stripe_billing_events`) | **Unchanged** |
| New `fee_minor` and `tax_minor` on existing rows | 100/100 NULL |
| Re-run the full script (idempotency) | No-op, still 21, checksums unchanged |
| Constraints | A negative fee is rejected by `CHECK`, and an orphan ticket is rejected by the FK |
| Previous-app SQL (1a4a8ec ledger `INSERT` and `SELECT`) on the new schema | Pass |
| **1a4a8ec build** `StripeBillingLedgerPostgresTests` and `BillingWebhookPostgresTests` on the new schema | **3/3 passed** |
| **Candidate build**, same test classes, on the new schema | **4/4 passed** |
| Down range (`440de19a…`) | 19 migrations. `support_tickets` and the fee and tax columns are gone, and pre-existing data is unchanged. |
| 1a4a8ec build tests on the rolled-back schema | 3/3 passed |
| Re-apply the candidate artifact after Down (round trip) | 21, pre-existing data unchanged |

The rehearsal script and log stayed in the operator scratchpad and are not committed. Their steps are summarized above.

## 5. Backups and restore evidence

The bucket name is reduced to `recruiterreply-postgres-backups-<account>`.

- **Daily S3 backup:** `recruiterreply-postgres-backup@prod.timer` runs at 02:00 UTC. The last run, 2026-12-19 02:00:30–02:00:39 UTC, finished with `Result=success`. It uploaded `prod/recruiterreply_prod/20261219T020035Z-*.dump` (406,408 bytes, SSE AES256, STANDARD). There are 31 `prod/` objects, from 2026-11-19 to 2026-12-19, one a day and growing steadily. A lifecycle rule expires objects after 30 days. Bucket versioning is off.
- **Isolated restore test:** `recruiterreply-postgres-restore-test@prod.timer` runs monthly. Its last run, 2026-12-01 03:00:30–03:00:42 UTC, reported `Result=success`: "Restore verified in isolated, temporary database … (18 tables)". The next run is 2027-01-01 03:00 UTC. **Gap:** that restore predates the 2026-12-15 schema, which has 22 tables. No restore of a current-schema backup has been verified. `docs/PRODUCTION_READINESS_EVIDENCE.md` records that this drill closes the #586 restore-drill gap.
- **Pre-migration dump:** `promote.yml` runs `pg_dump -Fc` to `/home/ubuntu/recruiterreply_prod_backup_<ts>_<sha7>_<digest7>.dump` before applying. It stops if the dump is empty and keeps the newest 10. The newest such dump is `…20261215014419_1a4a8ec_5fde796.dump` (371,133 bytes). These dumps sit on the same EBS volume as the database. The S3 copy is the only off-host copy.
- The leftover `recruiterreply-restore-test` container flagged in `PRODUCTION_READINESS_EVIDENCE.md` no longer appears in `docker ps -a`.

**Recovery time estimate.** Production is about 10 MB, and a compressed dump is about 0.4 MB. The isolated restore of a similar dump took 12 s from start to finish, including container start and S3 download. The nightly dump takes about 9 s. The technical restore of the pre-migration dump is estimated at **under 2 minutes**. The preliminary 20–30 minute estimate covers basic service recovery only. Full recovery time including reconciliation of later writes is unknown. Prove zero data loss and a feasible recovery window before promotion.

## 6. Shared PostgreSQL restart (#831)

**Yes: expect a Production deploy, and an application rollback, to recreate the shared `recruiterreply-postgres` container.**

- `backend-prod` still has `depends_on: postgres (service_healthy)`. `backend-dev` no longer does, after #885.
- `promote.yml` runs `docker compose … up -d backend-prod` without `--no-deps`, from a fresh `mktemp -d /tmp/recruiterreply-deploy.XXXXXX` checkout. The relative `./postgres-init` bind mount therefore resolves to a new host path on every deploy. Compose sees a changed configuration and recreates `postgres`. `rollback-prod.yml` calls the same `promote.yml`, with `skip_database_migration: true`.
- Host evidence: the running container is labelled `project=aws` and `working_dir=/tmp/recruiterreply-deploy.Bx2thk/infra/aws`, a deleted temp dir. It started 2026-12-15T18:16:26Z with `RestartCount=0` and the `unless-stopped` policy. Data is on an absolute bind mount, so a recreate keeps the data. It does take the database offline for Dev and Prod until the health check passes (10 s interval, 8 retries).
- The migration step itself runs `docker exec … psql` and does not restart PostgreSQL. A recreate during deploy happens after the migration commits.
- Options, both separate from this review: (a) accept a planned restart of about 10–60 s for Dev and Prod inside the window, or (b) a reviewed change, under #831, to deploy `backend-prod` with `--no-deps` behind a health preflight, as Dev does now. This review does not pick one. #831 or the owner should.

## 7. Maintenance window and stop conditions

**Window.** Use a low-traffic time with 30 minutes reserved. Avoid 02:00–02:15 UTC (nightly backup) and 03:00–03:15 UTC on the 1st (restore test). Expected database lock time is under 1 s; in the rehearsal, both migrations took 73 ms together. Expected shared-database restart is about 10–60 s. That figure is an estimate and was not measured.

**Stop before applying if any of these holds:**

1. Production history at run time is not exactly the 19 migrations above.
2. The candidate SHA or the generated digest differs from this record.
3. The newest `prod/` S3 backup is more than 26 h old, or the last backup or restore-test unit did not report `success`.
4. The pre-migration `pg_dump` fails or is empty. The workflow already stops in this case.
5. `pg_stat_activity` on `recruiterreply_prod` shows sessions in transaction, or idle in transaction, for more than 30 s. Also stop if disk use is at least 80% or available memory is under 1 GiB (host preflight).

**Stop and recover during or after the run if any of these holds:**

6. The migration step is still running after 60 s, which suggests lock queueing. Halt the rollout and escalate to the database owner. Cancelling Actions may leave SSM or SQL running. Check remote command status, active sessions, schema and migration history before any retry or recovery. Only an aborted, uncommitted transaction rolls back. Earlier commits persist.
7. After deploy, PostgreSQL is not healthy within 2 minutes, or `/health`, login or billing smoke checks fail. Confirm the running SHA, health, deployment records and retained release artifacts. Use only a separately approved protected application rollback to an eligible prior release. A failed promotion can leave the prior SHA recorded as current, which blocks that target. Stop and escalate to the owner if blocked or uncertain. Never run `Down()`.
8. Data loss or corruption is suspected. Request an authorized write freeze, preserve the current database and logs, and obtain separate approval for an isolated restore. Reconcile all later writes and verify integrity and both app versions before separately approving any cutover. If reconciliation cannot be proved, keep the original intact and escalate. Never overwrite Production from the dump.

## Owner approvals required

1. A Production release of the exact candidate SHA, through the protected `prod` environment.
2. A database migration authorization of exactly `<candidate-sha>:sha256:2b290a0aa9e7cc36b57aa2545c6aba3687e38f0976f4ecf61151cf558a58cbb3`, acknowledging that the gate's `destructive: true` comes from already-applied, guarded statements.
3. Agreement on a planned shared PostgreSQL restart that also interrupts Dev, or approval of the `--no-deps` change in #831 before release.
4. The maintenance window and the stop conditions above.
5. Separate owner review and approval for isolated recovery and any later cutover. Database downgrade and in-place overwrite are outside this plan.

## Open items

- No isolated restore has been verified for a backup at the current 22-table schema. Owner of the monthly timer, or a manual run with approval: #653 / #586 controls.
- A measured Production recovery time objective: #653.
- Choose between a planned PostgreSQL restart and `--no-deps` for Prod: #831.
- Optional hardening, in a separate reviewed change: set `PGOPTIONS='-c lock_timeout=5s'` on the migration `psql` call, and copy the pre-migration dump off-host.
- Seen in passing, not investigated: the `recruiterreply-postgres-backup@test.timer` and `restore-test@test.timer` units are still enabled although `recruiterreply_test` and `backend-test` are gone. #831 Test retirement.
