# RR-831 controlled creation and recovery

**Decision on 2026-12-16 — HOLD.** The disconnected pilot passed plan review.
The five IAM bootstrap objects are deployed. The [pilot decision record](ISOLATED_DEV_PILOT_DECISION.md)
documents the pending IAM correction, recovery requirements and budget
alert. Keep the callers inactive. This
runbook grants no authority to provision, change permissions, delete, cut
over traffic or touch Production. A Dev release command covers only the
existing application deployment.

[Issue #831](https://github.com/moojjoo/recruiterreply/issues/831) ·
[Operating design](ISOLATED_DEV_DESIGN.md) ·
[Terraform root](../infra/aws/terraform/envs/dev-isolated/README.md) ·
[Protected review](https://github.com/moojjoo/recruiterreply/actions/runs/49883177887)

## Reviewed boundary

The protected run at `d73c64074ae843f8280c05f01c7933fc8088403e` verified
21 creates, zero changes and zero destroys against the empty isolated prefix.
It discarded the plan. Its digest identifies that review only. None of the
21 resources has been accepted as deployed.

| Fixed input | Required value |
| --- | --- |
| Account, region and AZ | `178522450316`, `us-east-1`, `us-east-1a` |
| Root and workspace | `infra/aws/terraform/envs/dev-isolated`, `default`, explicit `pilot.tfvars` |
| Backend | `recruiterreply-terraform-state-178522450316`, key `recruiterreply/isolated-dev/foundation.tfstate`, lock sibling `.tflock` |
| Network | `10.240.8.0/24`, subnet `10.240.8.0/26`, no public address, no inbound or outbound rules |
| Host | Canonical Ubuntu 24.04 amd64 `ami-0a084a1652a5603a3`, Linux `t3.small`, standard credits, IMDSv2 required |
| Persistent storage | Encrypted gp3 root 10 GiB and dedicated 20 GiB data disk, initially blank |

The [allowlist](../infra/aws/terraform/envs/dev-isolated/review/check-plan.jq)
covers six foundation addresses, three host IAM resources, five empty secret
records, five backup bucket resources, a lease table and an unattached
lifecycle policy. The six-resource foundation and the pilot are alternative
first plans. Never create one then switch to the other. Exclude gateway,
EIP, routing, DNS, edge, shared database, application bootstrap and scheduling.

## Read-only verification record

Recheck at the creation window. Never interpret an access error as absence.

- The state bucket owner check passed in us-east-1. Versioning, AES256 default
  encryption, bucket-owner-enforced ownership and all four public access blocks
  were enabled. No bucket policy or lifecycle configuration was present.
  The isolated prefix had zero current objects, versions, delete markers or
  pending multipart uploads. No state contents were read for this inventory.
- Regional VPC ranges were `10.0.0.0/22` and `10.30.0.0/16`. No overlap
  appeared in the observed specific routes. Two VPCs against a quota of five,
  and two observed running/pending vCPUs against a standard On-Demand quota
  of 32, leave nominal headroom. Recheck reservations, quotas, VPN ranges
  and AZ capacity. An offering is no guarantee of launch capacity.
- The AMI owner matched Canonical, architecture was x86_64 and its 8 GiB
  root fits. Regional EBS encryption by default was off. Require explicit
  encryption on **both** disks and verify their actual KMS keys after launch.
- No matching pilot host role/profile, lifecycle policy, table, secret prefix,
  backup bucket prefix, VPC, named instance or named data disk was observed.
  Reconcile by ID and tags as well as name before retrying any failed operation.

### Baseline IAM decisions at 671c2dc3

The checks used IAM role/trust inspection, `SimulatePrincipalPolicy` for
existing roles, `SimulateCustomPolicy` on the workflow session policy and
mock-rendered Terraform policies, and IAM Access Analyzer policy validation.
No real write or lifecycle action was attempted. Account inspection reported
no AWS Organizations membership. The simulator cannot establish future
resource-policy, key-policy, session or live service behavior. See
[AWS simulator limits](https://docs.aws.amazon.com/IAM/latest/UserGuide/access_policies_testing-policies.html).

| Identity | Evidence and disposition |
| --- | --- |
| Audit role | GitHub OIDC trust matched this repo's `terraform-readonly-audit` environment and STS audience. Environment requires review and permits only main. Self-review and administrator bypass are possible. The base role can read other Terraform state keys. The pilot session limits listings to the isolated prefix and reads to the exact state key. Simulated writes and deletes were denied. Keep that restriction and never elevate the audit role. |
| Existing Terraform Dev role | Trust targets the email Dev plan environment. Its policy covers SES, DNS and S3. Simulation did not grant isolated state writes or passing the new host role. Exclude it. |
| Existing application deployer | Trust spans Dev, Test and Production. Simulation did not grant the tested pilot state writes or host role pass. Exclude this shared identity from creation and lifecycle access. |
| Proposed host | With the fixture instance ARN, regional token and SSM channel checks passed. Resource-specific secret reads, backend image pulls and backup uploads returned explicit deny even for intended targets. Removing only the source-instance deny in an in-memory diagnostic control yielded the expected allows. This isolates the condition for investigation. Keep the source restriction in place. |
| Proposed lifecycle policy | Simulated start/stop worked only on the fixture host. Termination and another host were denied. Lease reads and updates succeeded for the fixture key and failed for a different key. **Missing key context also passed.** Keep this policy unattached. |
| Provisioner and recovery operator | The two main-only GitHub environments have owner review and no activation SHA. Both roles were provisioned separately. Only the proposed policy passed the private interface simulation. Live sessions remain unverified. |

Access Analyzer returned no findings for the two proposed identity policies
or the session policy. That result does not resolve the simulation failures.

### Proposed corrections and remaining verification

The [host policy](../infra/aws/terraform/envs/dev-isolated/access.tf)
now checks the exact role unique ID and EC2 instance ID through `aws:userid`
under EC2-only trust. The scoped deny remains in place. The lifecycle policy
pairs a key-presence check with the existing all-values match. The
[simulator checks](../infra/aws/terraform/dev-isolated-iam/verify.py)
passed for intended host operations, wrong or absent sessions and correct,
wrong, mixed and missing lease keys. These are proposed policy decisions,
not live role tests.

The separately deployed bootstrap defines provisioning and version-inspection
roles. The manual callers reference the reusable workflows from PR #897.
Neither environment grants execution while its activation SHA is absent.
Before granting access, revalidate both roots, inspect every trust and boundary
and verify effective permissions in an approved isolated setting. Require the
exact new SHA and fresh protected evidence. No live state restoration or
shared-state access is authorized.

### Minimum future permissions and controls

| Principal | Required boundary and tests |
| --- | --- |
| Creation job | Dedicated short-lived GitHub OIDC session for this repository and a new owner-reviewed main-only environment. Pin the trusted workflow, account, region and SHA. Disable bypass. No shared deployment credentials, persistent keys or local admin fallback. |
| State access | Follow the [S3 backend contract](https://developer.hashicorp.com/terraform/language/backend/s3). Limit object and version listings to the isolated prefix and backend discovery paths. Get/Put only the exact state and lock keys. Delete only the lock key for normal release. Deny state/version deletion, restoration, migration and all shared keys. Test lock acquisition and release permissions by simulation only during preparation. |
| Infrastructure writes | Map provider reads, creation, configuration and tagging to the exact reviewed objects. Pin AMI, AZ, subnet, security group, storage encryption and new-resource tags where supported. Limit IAM names and enforce an independently controlled permissions boundary on new roles. Pass only the pilot host role to EC2. Forbid arbitrary role/policy attachment, changes to the boundary or provisioner, trust expansion, role chaining, shared resources, route edits and destructive actions. Review any required unscoped calls individually. |
| Recovery | Separate time-limited owner-approved operator for inventory, encrypted evidence and version-specific state recovery. Keep normal writes disabled during recovery. Validate read access to prior isolated versions and deny shared state, live data, destructive operations and unrelated KMS keys. |
| Runtime | Host, deployment, future controller and maintenance roles receive no Terraform state permissions. Check role passing, SSM issuers, backup bucket/TLS policy, KMS grants and access to other environments. Controller attachment, credentials, DB bootstrap and network access require later review. |

## Cost decision

AWS Price List API, us-east-1, checked 2026-12-15. USD for a full 730-hour
month with 30 GiB retained gp3 and five secret records budgeted at full
price. No discounts, taxes or shared-host savings assumed. The pilot has no
scheduler, active controller, public IPv4 or NAT. **Budget $19.58 per month
plus usage** until a verified stop mechanism exists. A disconnected host
can still incur charges continuously.

| Running hours | Linux compute | Disks | Five secrets | Pilot subtotal |
| ---: | ---: | ---: | ---: | ---: |
| 0 | $0.00 | $2.40 | $2.00 | $4.40 |
| 40 | $0.83 | $2.40 | $2.00 | $5.23 |
| 160 | $3.33 | $2.40 | $2.00 | $7.73 |
| 730 | $15.18 | $2.40 | $2.00 | $19.58 |

Calculate `hours × 0.0208 + 30 × 0.08 + 5 × 0.40`, rounding only the result.
Rates are [T3 Linux](https://aws.amazon.com/ec2/instance-types/t3/),
[gp3](https://aws.amazon.com/ebs/pricing/) and
[Secrets Manager](https://aws.amazon.com/secrets-manager/pricing/).
The later connected design adds $3.65 for a retained [IPv4 address](https://aws.amazon.com/vpc/pricing/)
at $0.005/hour. Exclude that from this decision.

- [S3 Standard](https://aws.amazon.com/s3/pricing/) starts at $0.023/GB-month,
  $0.005 per 1,000 PUT/LIST and $0.004 per 10,000 GET requests. Count all
  versions. For example, 14 retained 1 GB backups for a full month add $0.32
  before requests. No expiry is configured. Storage can grow beyond this example.
- [DynamoDB Standard on demand](https://aws.amazon.com/dynamodb/pricing/on-demand/)
  is $0.125 per million read units and $0.625 per million write units,
  plus $0.25/GB-month beyond the first 25 GB allowance. Secrets API calls
  add $0.05 per 10,000. Include applicable state, logging, monitoring,
  transfer, KMS and future automation costs separately.
- Require an owner-approved monthly ceiling, a spend alert and a named
  responder before creation. Compare actual tagged charges against the
  estimate after the first billing day and first full month. Unknown or
  growing usage pauses expansion. Never automate deletion for cost control.

## Prepared workflow contract

**Hold pending independent authorization.** Merging the manual callers adds
dispatch entries only. Neither the application release command nor a dispatch
grants permission to create resources. Do not dispatch either caller as a test.

| Manual caller | Protected environment | Additional required input |
| --- | --- | --- |
| [Creation request](../.github/workflows/terraform-isolated-dev-request-provision.yml) | `terraform-isolated-dev-provision` | `review_run_id` |
| [State inspection request](../.github/workflows/terraform-isolated-dev-request-recover.yml) | `terraform-isolated-dev-recover` | `version_id` |

Both environments allow only the `main` branch, require review by the repository
owner and disable administrator bypass. The solo owner can review their own
dispatch. This is a manual gate, not independent second-person review.
The environments contain no secrets or variables. Verify this configuration
from an authorized operator checkout before considering any activation.

```bash
bash .github/scripts/verify-isolated-dev-environments.sh
```

Keep the two commit identities distinct. The IAM `trusted_workflow_sha` must
match the reusable workflow reference pinned in both callers,
`03f2edf7e952b6adc7ce2a877c459429fa1f6f47`. The dispatch `expected_sha`
must match the then-current reviewed main commit including the caller and
its checked-out scripts. Repeat the audit on that commit before creation.
The linked review covers the caller commit but does not authorize execution.

1. Review the [bootstrap](../infra/aws/terraform/dev-isolated-iam/README.md)
   separately. Confirm zero drift with the exact workflow pin. Never rerun
   the initial creation procedure. Verify the host
   boundary and effective role policies before enabling any caller. Rehearse
   recovery of a failed state write in restricted storage before first use.
   A hosted runner is ephemeral. Do not rely on its local files for recovery.
2. Each reviewed manual caller must use the repository owner's identity,
   main, a first run attempt and a full commit reference to the reusable
   workflow matching `trusted_workflow_sha`. The separate main-only protected
   environments must require review and disable bypass. Only after separate
   approval, set the selected environment variable
   `RR831_APPROVED_MAIN_SHA` to the exact caller SHA for that window only.
   Verify no repository or organization variable supplies a fallback. Clear
   the environment authorization when the window ends. Never accept arbitrary
   Terraform flags, plans, credentials, state keys or role names.
3. Both callers need contents read and OIDC token write. The
   [provisioning job](../.github/workflows/terraform-isolated-dev-provision.yml)
   additionally needs actions read and issues read. Pass `expected_sha` and
   `review_run_id` from a successful first-attempt manual pilot audit of the
   same SHA within 24 hours. The workflow verifies the actual job and step.
   Confirm versioning, bucket owner, tag uniqueness and no multipart uploads
   or competing writers independently. S3's
   [multipart listing](https://docs.aws.amazon.com/service-authorization/latest/reference/list_amazons3.html)
   has no prefix condition key. Do not widen the operator policy for this.
4. The [execution guard](../.github/scripts/isolated_dev.py) checks the
   current main SHA before authentication and again before creation. It
   checks account and STS session, current objects, state history and the
   exact host permissions boundary. Only noncurrent native lock objects
   and their delete markers may remain. Conflicts and truncated listings
   stop execution. The pilot, recovery and audit jobs share one concurrency
   group. This does not exclude independent AWS writers.
5. A future owner approval is a new, unedited issue #831 comment exactly
   matching the one-time challenge in the live job log. It binds run ID,
   main SHA, plan SHA-256, account, region, key, count, cost and expiry.
   The ten-minute interval begins when the plan passes validation. Never
   approve from an old log. The runner polls every 15 seconds. Posting
   `/cancel-dev-pilot 831` during the interval vetoes approval if observed
   before execution. Cancellation cannot undo a started operation.
   The plan stays in private runner memory-backed storage. No plan crosses
   jobs or appears in artifacts. The job rechecks the owner decision,
   history, commit and digest, executes only the saved plan with native
   locking and compares all resulting addresses. An interrupted or failed
   operation requires manual recovery, never a rerun.
6. The separate [inspection job](../.github/workflows/terraform-isolated-dev-recover.yml)
   accepts only `expected_sha` and an explicit `version_id` of the isolated
   state. It verifies the returned version and reports only serial, block
   count and content digest. It cannot restore, overwrite or clear a lock.

### Validation before activation

Run the [IAM checks](../infra/aws/terraform/dev-isolated-iam/README.md),
then from the repo root run the following offline contracts.

```bash
python3 -B .github/scripts/tests/test_isolated_dev.py
node --test .github/scripts/tests/terraform-readonly-dev-isolated.test.cjs .github/scripts/tests/reusable-workflow-permissions.test.cjs
actionlint .github/workflows/terraform-isolated-dev-*.yml
```

The tests substitute every external command in the execution path. They
exercise rejection and approval handling without performing an apply.
Live OIDC assumption, lock operations, provider write permissions, emergency
state preservation and post-creation health still need independent validation.

## Controlled creation window

This sequence is for a **future separately authorized** operation. No
write caller is authorized. The audit workflow must stay read-only.

1. **Owner and operator** record change window, approver, rollback lead,
   expected runtime, spend limit, approved emergency stop path and recovery
   evidence. Resolve every IAM finding. Review the separate bootstrap and
   management design. Schedule no concurrent Terraform work. Verify the
   shared service health and PostgreSQL uptime baseline through read-only
   monitoring. Do not use the shared host as a target.
2. **Operator** confirm the exact main SHA and locked Terraform/provider
   versions, clean checkout, trusted artifacts and no environment overrides.
   Repeat the inventory above. Run the [local tests and protected pilot review](../infra/aws/terraform/envs/dev-isolated/README.md).
   Require the correct SHA, owner check, empty prefix and exact 21 addresses.
   Stop on any lock, historic state, orphan, unknown owner, unapproved scope
   or stale evidence. Preserve a timestamped empty-prefix record for first
   creation. There is no previous state version to restore on a first write.
3. **Future protected execution job** acquire exclusive orchestration access
   and use native state locking. Generate a fresh saved plan from the same
   reviewed configuration with the execution identity. Require the full
   allowlist and checks again, no drift, imports, moves, deferred work,
   changes or destroys. Review unknown values and prove references cannot
   select shared resources. Keep the binary short-lived in private memory-backed
   storage on an isolated runner. Require encrypted storage for any spill. Never post it, state, credentials or raw JSON to GitHub.
4. **Owner** explicitly approve the exact creation scope, SHA, saved plan
   digest, account, region, state key, estimated spend and time window.
   **Operator** verify trusted run provenance, hash and current SHA again.
   Recheck state lineage/serial or initial absence and absence of competing
   operations. If anything changed, discard approval and repeat review.
   Only the approved saved plan may execute, once, with locking enabled.
   Never regenerate and continue automatically after approval.
5. **Operator** reconcile state addresses, AWS IDs, ownership, tags and
   configuration. Require the new state version, expected lock release,
   exact host/profile, encrypted volume attachment, isolated network,
   private versioned backups, empty secret records, lease protection and
   unattached lifecycle policy. Verify no unintended access, shared-service
   interruption or routing changes. Record redacted results and actual spend.
   Keep traffic and application deployment on the old Dev path. A disconnected
   host cannot pass application acceptance. Leave #831 open.

## Recovery decisions

| Trigger | Immediate containment and recovery |
| --- | --- |
| Failure before writes | Stop the job, revoke approval and verify both state and AWS inventory. Resume only after a fresh clean review. |
| Partial creation or timeout | Freeze automation and further writes. Do not retry, destroy, switch off the pilot input or run the six-resource path. Capture timestamps, request IDs, state serial/version and resource IDs in the restricted incident record. Compare every address against inventory. Preserve all disks and backups. Review a separate reconciliation plan for any orphan or missing binding. |
| Lock remains | Identify the holder, run, operation and timestamp. Wait for active work. If abandoned, require independent confirmation and a separate authorized lock recovery. Never clear it merely to pass the empty-prefix check. |
| Missing or damaged state | Preserve the current version and any encrypted failed-write recovery file. Compare prior versions offline in restricted storage against lineage, serial and actual IDs. An empty starting state cannot recover created objects. If no valid version exists, inventory and plan explicit reconciliation. Restoring state never rolls back AWS resources. Require a separately approved recovery and a fresh read-only comparison before resuming. |
| Wrong target, unexpected access or shared-service impact | Halt further operations, alert the owner and security responder, preserve audit evidence and request containment of the isolated identity. Keep Production and routes unchanged. No automatic rollback or shared-service restart. |
| Boot, volume or cost failure | Verify instance ARN, volume ID, AZ and encryption. Preserve data and never format a disk during recovery. Only a separately authorized instance-specific stop may limit compute charges. Keep both disks, record residual costs and investigate offline. |
| Later database failure | This pilot has no database yet. Once deployed, freeze writers and restore a verified Dev-only backup to a fresh isolated database. Check grants, schema, fixture counts and authenticated CRUD before a separately approved switch. Follow the [operating design](ISOLATED_DEV_DESIGN.md) targets of 24-hour RPO and 60-minute RTO. |

For every incident, document the last proven good point, residual charges,
remaining risks, recovery owner and next approval. A populated prefix
intentionally fails the first-creation review. Use a separately reviewed
read-only reconciliation path for an existing deployment.

## Emergency state preservation (#831)

Activation remains blocked. Existing caller pins are unchanged. Before updating
them, independently review the workflow, trust and IAM changes together. The
older pinned workflow lacks the rescue setup and cannot satisfy the new guard.

1. Separately approve and prepare a private, versioned bucket named
   `recruiterreply-dev-rescue-178522450316` in us-east-2. Require TLS, public
   access blocking, owner enforcement, write auditing and approved retention.
   Allow conditional encrypted writes only under `pilot/probes/` and
   `pilot/incidents/` and version listing only under the latter for the
   provisioner. Grant version reads to an independent recovery operator.
   Verify effective permissions on both prefixes independently.
   A successful probe cannot prove incident access. Use an isolated replica
   for the synthetic incident because any incident version freezes execution.
   Verify denial of writer reads, overwrites and deletes. This PR creates
   no bucket, role or key and grants no decryption access.
2. Set protected environment variable `RR831_RESCUE_RECIPIENT` to a dedicated
   age public recipient. Keep private keys offline with independent custody.
   Compare the approval command's rescue fingerprint to the independently
   verified SHA-256 of the recipient without a newline. Approval permits a
   small encrypted probe write before final revalidation. Rehearse retrieval
   and decryption of a synthetic incident after runner loss before enabling.
3. On failure or interruption freeze dispatch immediately. Record the run ID, approved SHA
   and audit events. An independent operator must locate
   `pilot/incidents/<run>-<sha>.age`, verify the version, writer, encryption
   and SHA-256 checksum against S3 and audit evidence. On an isolated host,
   decrypt to protected memory, check run, SHA, prefix and backend against
   the approved run, then base64-decode content. Validate lineage, serial,
   resource inventory and any remote versions before planning reconciliation.
   Never paste state into GitHub or automatically restore, retry or delete it.
4. A confirmed upload removes the local emergency file and fails the job.
   Incident versions or delete markers block later execution. A missing file,
   force-killed runner, expired AWS session or failed transfer can leave no
   durable copy. Keep the freeze even if the prefix appears empty. Inventory
   resources independently and require separate recovery approval.

Run `python3 -B .github/scripts/tests/test_isolated_dev.py -v` with age and
age-keygen on PATH for the local synthetic round trip. S3 remains mocked.
