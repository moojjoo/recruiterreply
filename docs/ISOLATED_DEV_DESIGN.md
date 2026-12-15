# RR-831 isolated Dev operating design

**Decision for the pilot (2026-12-15)** — Use one on-demand Linux
`t3.small` in us-east-1. This document specifies future work. It grants no
permission to provision, change routes, remove resources or change Production.
The [foundation](../infra/aws/terraform/envs/dev-isolated/README.md) stays
disabled by default. Never stop the shared host or point the pilot at its database.

## What the review established

[Protected run 49664934203](https://github.com/moojjoo/recruiterreply/actions/runs/49664934203)
checked main `7fae3188cee895b7d58829051e149efbc546b284`. The required reviewer
gate was approved using the owner's account. The bucket owner and empty isolated
prefix checks passed, as did all three Terraform tests. The complete plan
contained exactly six creates, no changes, deletions or drift. No plan was
retained. This evidence cannot authorize a future apply.

| Planned object | Reviewed configuration |
| --- | --- |
| VPC | 10.240.8.0/24, distinct from observed regional VPCs 10.0.0.0/22 and 10.30.0.0/16 |
| Subnet | 10.240.8.0/26, no automatic public IP |
| Security group | Empty ingress and egress |
| Instance | 2 vCPU, 2 GiB, standard credits, IMDSv2, termination protection, encrypted 10 GiB gp3 root |
| Data volume | Encrypted 20 GiB gp3 in the instance AZ, protected against Terraform destruction |
| Attachment | Dedicated data disk, initially unformatted and unmounted |

EC2 reported [Canonical](https://ubuntu.com/aws/docs/aws-how-to/instances/find-ubuntu-images/)
Ubuntu 24.04 LTS amd64 `ami-0a084a1652a5603a3` available with an 8 GiB
root requirement. Recheck image, available capacity, addresses including VPN
routes, state ownership and costs before any new review. The six objects alone
cannot run the application. All items below require separate implementation.

## Connectivity and monthly cost

For the connected pilot reserve one **new Dev-only Elastic IP** across stops.
Keep subnet auto-assignment off. A later network review must cover a dedicated
internet gateway, subnet route table and association, outbound route, EIP
association, security rules and a dedicated TLS origin name. Inventory the
subnet's change to public routing explicitly. No peering, transit or shared
address. Never move the shared EIP. A temporary authenticated Dev distribution
and callback need separate approval before any DNS, Cognito or edge change.

- Permit inbound TCP 443 only from the [CloudFront origin-facing IPv4 prefix list](https://docs.aws.amazon.com/AmazonCloudFront/latest/DeveloperGuide/LocationsOfEdgeServers.html).
  Check rule quota. This list covers other distributions too. Require HTTPS
  with a trusted matching certificate, expected Host and a rotated Dev-only
  CloudFront origin header checked by the proxy on every path, including
  callbacks. Overwrite viewer-supplied headers. Keep Cognito, PKCE, application
  auth and [private API signing](../backend/Middleware/PrivateApiOriginAuthMiddleware.cs)
  enabled with distinct Dev keys. Test callback state and webhook signatures.
  Disable real Stripe events, outbound email and external writes during pilot.
  Bind the app to loopback behind the proxy. No SSH, public DB or alternate ports.
- Allow outbound TCP 443 through the dedicated gateway. Restrict workloads via
  a host egress proxy and firewall, including container forwarding. Permit only
  regional SSM and messaging, ECR and layer downloads, Secrets Manager, logging,
  backup, approved identity and sandbox API endpoints. Use VPC DNS and Amazon
  Time Sync. Block container metadata access and arbitrary direct egress.
  Record denied destinations without payloads. Test agent reconnect, TLS
  renewal, image pull and secret rotation after a stop.
- Require [anonymous perimeter](PRIVATE_DEV_SMOKE.md) and
  [authenticated checks](DEV_AUTHENTICATED_SMOKE.md) against the temporary
  endpoint. Reject direct access, another distribution, stale signatures and
  wrong issuer or audience. Never fail over to the shared host automatically.

AWS Price List API, us-east-1, 2026-12-15. USD for 730 hours, no discounts.
Use [Linux T3](https://aws.amazon.com/ec2/instance-types/t3/) at $0.0208/hour,
[gp3](https://aws.amazon.com/ebs/pricing/) at $0.08/GiB-month and
[public IPv4](https://aws.amazon.com/vpc/pricing/) at $0.005/hour even when idle.
Round only the final amount. Storage persists across stops.

| Running hours | Compute + 30 GiB | With retained IPv4 | With IPv4 and five secrets |
| ---: | ---: | ---: | ---: |
| 0 | $2.40 | $6.05 | $8.05 |
| 40 | $3.23 | $6.88 | $8.88 |
| 160 | $5.73 | $9.38 | $11.38 |
| 730 | $17.58 | $21.23 | $23.23 |

Budget five [Secrets Manager](https://aws.amazon.com/secrets-manager/pricing/)
records at $0.40 each for runtime settings, migration credentials, bootstrap,
edge signing and proxy verification. Price additional records separately.
Add API calls, DNS, TLS handling, edge traffic, transfer, backup storage,
logs, metrics and controller usage from measured volumes before approval.
Track by application and environment tags. These are incremental subtotals.
No shared-host savings are assumed.

A changing IPv4 would cost $0.20 for 40 hours but breaks address stability.
A continuously provisioned NAT gateway alone costs $32.85 plus $3.65 for
its IPv4 and $0.045/GB processed. Five single-AZ [interface endpoints](https://aws.amazon.com/privatelink/pricing/)
for SSM, ssmmessages, ECR API, ECR Docker and Secrets Manager cost $36.50
plus processing and still need S3 connectivity and external API access.
Neither option alone provides inbound access.

## Dev-only access

Use new identities. Bind GitHub OIDC to this repository, the exact protected
Dev pilot environment and AWS audience. Require reviewed main workflows and
short sessions. Pin account, region, VPC, instance ID, volume ID and environment
in a protected inventory outside the checkout. Fail closed on missing or
conflicting identifiers. Tags alone cannot select targets.

| Identity | Allowed operations |
| --- | --- |
| Audit | Existing restricted session, isolated prefix listing and exact state read only |
| Future provisioner | Separately approved isolated resources and exact state key read/write, lock sibling read/write/delete only. No state deletion or shared state |
| Release workflow | Submit verified immutable digest and run ID to the Dev controller, read status. No shell, direct EC2 control or secrets |
| Lifecycle controller | Describe and check target identity, start/stop only the pinned ARN, maintain the Dev lease and invoke pinned, parameter-validated SSM documents only on that instance |
| Host profile | [SSM agent channels](https://docs.aws.amazon.com/systems-manager/latest/userguide/setup-create-vpc.html), ECR auth and pull for the approved repository, exact runtime secrets, scoped decrypt, Dev logs and write-only backup prefix |
| Maintenance | Time-limited owner-approved bootstrap, migration or restore job with only the corresponding secret and backup permissions. Keep privileged secrets off the runtime profile |

Use separate edge access for signing and proxy configuration. Deliver
host-side values through a root-owned agent into memory-backed files with
per-service permissions. Never expose Docker control to the app. Deny role
chaining, arbitrary command documents, IAM changes, shared state, shared
secrets, Production resources and DNS edits to runtime and controller roles.
Allow only required unscoped discovery and token actions. Verify effective
permissions by simulation and resource-policy review before provisioning.
Record allowed Dev actions and denied shared/Production targets without live
mutation attempts. Log actor, SHA, target, result and reason, never credentials.

## PostgreSQL and capacity

1. Bake a versioned Ubuntu image or review a pinned bootstrap separately.
   The reviewed base AMI contains no approved application bootstrap. Use a
   dedicated Dev Compose project with digest-pinned PostgreSQL 16 and API.
   Never reuse the multi-environment Compose file or its init scripts.
2. Resolve the EBS device by volume ID and verify its AZ and encryption.
   Only a separately approved first initialization may prepare a verified
   blank disk. Record filesystem UUID, mount at `/srv/recruiterreply-dev`
   and check UUID, volume ID, mountpoint, ownership and database marker on
   every boot. Block startup on mismatch. Never initialize an empty replacement
   directory on the root disk or format during restart.
3. Run PostgreSQL on a private container network without host port publication.
   Use SCRAM, a dedicated database, no public schema creation and no public
   connection grants. Bootstrap creates a non-login owner, a scoped migrator
   and a runtime login with only connect, schema usage, required DML and
   sequence rights. Set default grants for future objects. No runtime DDL,
   superuser, role creation or replication. Disable `Database:AutoMigrate`.
   Apply reviewed additive migrations only in the maintenance job.
4. Seed deterministic synthetic fixtures once. No shared credentials, volumes,
   customer data or Production restores. Take encrypted [logical backups](https://www.postgresql.org/docs/16/backup-dump.html)
   before migrations and clean stops after writes, and daily while active.
   Use a separate versioned Dev prefix, checksum, schema version and UTC time.
   Target 14 days of recovery history. No automatic deletion in this proposal.
   Test restore to a fresh isolated database with recreated grants, row counts,
   fixture checks and authenticated CRUD before cutover and monthly thereafter.
   Target at most 24 hours of data loss and 60 minutes to restore.
5. Start with 512 MiB for PostgreSQL, 768 MiB for the API and 768 MiB for
   OS, Docker, proxy and agents. Set shared buffers to 128 MiB, work memory
   to 2 MiB, max connections to 24 and application pool to 10. Build off-host.
   During deploy, backup and a one-hour representative load test require
   at least 256 MiB available RAM, no OOM, swap churn or unplanned restarts,
   at least 20% free space on both disks, no CPU credit exhaustion and API
   p95 within 20% of the recorded Dev baseline. Missing metrics block acceptance.
   A failure pauses the pilot for tuning and review. No automatic resizing.

## Start, idle stop and recovery

Use an external Dev controller invoked by protected manual requests, deployment
and test workflows, plus a five-minute scheduler. It must run while EC2 is off.
Store state and operation IDs in a Dev-only DynamoDB item with conditional
writes and a monotonic generation. Only the controller changes instance state.
Serialize transitions. Require generation checks before commands and reconcile
in-flight EC2 and SSM operations before a new controller takes over.

1. **Start.** Acquire the lock, verify inventory, record requester and commit,
   then start only if stopped. Wait for EC2 checks, SSM, verified mount,
   PostgreSQL readiness, schema version, pinned API digest and authenticated
   health. Release traffic only after success. After 15 minutes mark failed,
   retain diagnostics and alert. Repeated requests join the active operation.
2. **Busy.** Register deploy, test, backup, restore and maintenance leases
   before work. Renew every minute. An expired five-minute heartbeat requires
   reconciliation with actual job state. Missing activity data, controller
   errors or an uncertain lease keep the host running and alert the owner.
   Support an audited owner hold with reason and expiry up to four hours,
   renewable explicitly. Manual stop obeys the same safeguards.
3. **Idle.** After 30 minutes without authenticated user activity, open
   sessions, queued work or active leases, announce a ten-minute grace
   period. Exclude health checks. New activity cancels shutdown. At expiry
   atomically claim draining, block new work, recheck counters and queue
   start requests. Drain requests, quiesce writers, verify backup if dirty,
   stop the API and shut down PostgreSQL cleanly. On failure abort the stop,
   recover service or hold for inspection. Never force stop.
4. **Stopped.** Confirm EC2 stopped and retain both disks and address. Serve
   a private maintenance response at the edge. A queued start resumes only
   after the transition completes. Record running hours and transition history.

## Acceptance and rollback

- **Before any creation** require a separately approved exact plan, protected
  integrity evidence, cost review, IAM checks and verified empty isolated
  state. Reject unexpected updates, imports, deletes, drift or unknown ownership.
  Review connectivity and route changes independently. The read-only workflow
  discards its plan and cannot serve as an apply artifact.
- **Before cutover** record the old Dev origin, edge configuration version,
  immutable release digest, schema and rollback owner. Keep the old Dev route
  serving. Validate only via a separately approved pilot endpoint. Perform
  three stop/start cycles with a persistent fixture, a reboot, concurrent
  deploy/test/idle races, failed mount and stale heartbeat tests. Verify
  Production health and shared PostgreSQL uptime by read-only observation.
  Require exact-SHA browser acceptance, backup restore and rollback rehearsal.
- **On failure** freeze automation and writes, preserve logs and both disks.
  Before cutover leave existing traffic alone. For an application regression
  redeploy the last verified compatible digest. For incompatible data restore
  into a separate isolated database, validate it, then approve switching the
  Dev connection. Never reverse a migration destructively or overwrite the
  original data. If identity or isolation is uncertain, hold service offline.
- **After a future approved cutover** require a separate owner decision to
  restore the recorded Dev-only route and edge version. Confirm old-path
  health, account for divergent synthetic writes, keep one writer and rerun
  anonymous and authenticated checks. Preserve failed resources for review.
  No automatic fallback, shared host lifecycle action or Production change.
