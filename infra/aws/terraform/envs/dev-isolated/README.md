# RR-831: isolated Dev foundation proposal

**Review only. Do not apply this root.** It describes a disconnected host, not
a usable Dev environment. The default input is null and declares zero AWS
resources on new, empty state. Do not set the input back to null as a shutdown
mechanism; that would request destruction. Stop/start is a later, instance-only
operation with its own authorization.

See the [t3.small operating design](../../../../../docs/ISOLATED_DEV_DESIGN.md) for the
reviewed candidate, future network costs and acceptance gates.

## Disconnected foundation

- A distinct S3 state key with encryption and lockfiles in the **existing**
  state bucket. The S3 backend and AWS resource provider each pin their caller
  account independently. That does not verify bucket ownership or IAM scope.
  Do not initialize remotely until the exact state and lock permissions are reviewed. Never reuse or migrate the existing `envs/dev` state:
  that root owns the shared host including Production. No remote-state
  dependencies, imports or moves.
- One VPC, one non-public subnet, and a security group with zero ingress and
  egress. No Internet gateway, NAT, endpoint, peering, public IP, DNS or
  CloudFront change. The foundation has no SSH, instance profile,
  provisioning script or deployment controller. There is intentionally no route to the candidate or the shared
  databases.
- One x86_64 t3 candidate with encrypted 10 GiB gp3 root storage and a
  separate encrypted 20 GiB gp3 data volume protected against destruction.
  Validate the chosen trusted AMI fits the root disk before approving the real
  plan. The data disk is attached but **not** formatted or mounted. There is
  no PostgreSQL instance, application, identity pool or real data here.

## Explicit t3.small pilot

Pass [pilot.tfvars](pilot.tfvars) explicitly to select the extended plan.
It pins the reviewed AMI, CIDR and instance type. The pilot uses us-east-1a.
The host remains disconnected. There is no EIP, gateway, route resource,
peering, endpoint, edge change, DNS change or connection to shared state.
No bootstrap runs and PostgreSQL is not installed.

The pilot plan has **21 creates total**. It includes the six foundation
addresses with a pinned subnet AZ and dedicated EC2 profile, plus these 15
resources.

| Count | Purpose |
| ---: | --- |
| 3 | EC2 role, instance profile and inline policy for the pilot instance |
| 5 | Empty Secrets Manager records for runtime, proxy, edge signing, bootstrap and migration |
| 5 | Backup bucket, public access block, versioning, default encryption and TLS policy |
| 2 | On-demand DynamoDB lease table with deletion protection and an unattached lifecycle policy |

The host role requires the independently managed
[operator bootstrap boundary](../../dev-isolated-iam/README.md). Its inline
deny binds the EC2-only role session to the exact role and instance IDs. It permits regional agent
channels, backend image pulls, runtime/proxy/signing secret reads and uploads
under the new bucket's postgres prefix. No bootstrap or migration credentials,
backup reads, Terraform access, start/stop or IAM administration are granted.
Secret values must be populated independently. No backup expiration is set.
The controller policy scopes start/stop to the new instance and lease access
to its ID. No controller principal, scheduler or deployment trust is created.
Before any live use, verify effective permissions, resource policies, who
can pass the profile or issue commands, and the lease and recovery controls
in the operating design. Capacity, connectivity and database recovery remain
untested.

The two plans are **alternatives against empty state**. Do not deploy the
foundation first or toggle pilot mode on existing infrastructure. The AZ pin
could otherwise replace the subnet. Never apply a plan from this review.

## Validate without AWS

From this directory in the repository's supported shell, using the checked-in
AWS provider lock (local provider installation may need network):

```sh
terraform fmt -check -recursive
terraform init -backend=false -lockfile=readonly
terraform validate
terraform test
```

The default test directory uses only `command = plan` and Terraform's mocked
AWS provider. The legacy foundation fixture uses a fictional AMI ID. The
pilot test pins the reviewed input and supplies synthetic resource identifiers.
Use a clean checkout with no initialized remote backend. This verifies intended plan shape, not actual AWS topology,
availability, permissions, detach/restart, database or capacity. Do not put
provider state, plan JSON or credential values in CI artifacts or in this repo.

## Provider-backed pilot review without remote state

In a clean checkout after backend-disabled initialization, use the intended
account's read-only credentials and Terraform 1.14.3. Inspect the test file
first. It must contain only a plan run. This explicit test directory uses
the AWS provider and ephemeral test state. Pipe directly into the allowlist
check, without logging the verbose stream or saving artifacts.

```bash
set -o pipefail
terraform test -test-directory=review -var-file=pilot.tfvars -verbose -json |
  jq -serf review/check-plan.jq
```

The check requires a successful test and an exact create-only address set.
It cannot establish that remote state is empty, that names remain available,
or that future IAM and network access will work. Review any change to these
inputs and recheck AWS inventory.

## Protected remote review

Before either dispatch, verify that `terraform-readonly-audit` restricts
deployments to the `main` branch and requires review. Confirm its
`TERRAFORM_AUDIT_ROLE_ARN` matches the repository audit role. Check the
reviewed commit is still the tip of `main`. Coordinate with other operators
to avoid concurrent state operations. Both workflows run without state locks.

### Full disconnected pilot (21 creates)

After merge, select **Terraform read-only isolated Dev pilot plan** in
GitHub Actions. Dispatch from `main` with only `expected_sha` set to the
reviewed 40-character main commit. Before approving the environment, check
the run's repository, ref, commit, workflow, pinned [pilot inputs](pilot.tfvars)
and [resource allowlist](review/check-plan.jq). Do not approve a changed SHA.
The workflow takes no caller-supplied paths, credentials or Terraform flags.

The short-lived audit session can list only the isolated prefix and read
only the foundation state key. The [review script](review/remote-plan.sh)
checks bucket ownership and requires an empty prefix before initialization
and after validation. A failed listing, existing object or lock blocks review.
Stop and investigate any conflict without clearing state or locks. These
checks cannot exclude a transient concurrent writer.

Require a successful job and a summary showing the reviewed SHA, plan digest
and 21 creates. A skipped job provides no evidence. The remote filter requires
a complete, error-free plan with passed checks, the pinned disconnected
t3.small configuration and exactly the expected managed creates. Drift,
imports, moves, deferred changes, action invocations and output changes
fail review. The plan and private logs are temporary. The digest identifies
this review only and cannot authorize provisioning. No IAM permission
simulation, live capacity validation or connectivity test is performed.

### Foundation only (six creates)

Dispatch **Terraform read-only isolated Dev foundation plan** from `main` with the exact reviewed SHA, a canonical private
`/24`, a reviewed x86_64 AMI ID and either `t3.small` or `t3.medium`. Verify
AMI provenance, architecture, disk requirements and network overlap separately.

After local checks the workflow restricts the audit session to listing the
isolated prefix and reading its exact state key. It checks bucket ownership
and stops if the prefix contains any object, including a lock. It initializes
only this root with migration disabled, keeps workspace discovery under that
prefix and runs an ephemeral plan with `-lock=false`. Avoid concurrent state
operations. Only a complete plan with exactly the six expected creates passes.
The summary omits raw plan data. No plan is retained or approved for execution.

## Required before requesting real apply review

See the [controlled creation and recovery runbook](../../../../../docs/ISOLATED_DEV_CREATION.md)
for the IAM hold, verified rates and future approval sequence.

1. Verify the backend caller and S3 bucket owner independently using approved
   read-only checks before remote initialization. Use only the default workspace
   and never migrate state. Review the effective policy: infrastructure can
   read/write the exact isolated state key and read/write/delete its `.tflock`
   sibling, but cannot delete state or access shared state. Do not widen bucket
   listing to enumerate other workspaces. Deployment/start-stop identities must
   not access Terraform state. Compare network inventory and pin an approved AMI.
2. Verify the proposed Dev-only egress costs and stable origin before connectivity.
   The shared IP must not be moved or serve as an automatic fallback. A
   changing public IP is not a stable origin. Compare ingress restricted to
   the approved private-origin contract and secure host access, including
   prerequisites for SSM, ECR and Secrets Manager. No open SSH or database
   ports. Do not assume NAT/interface endpoints are free when compute stops.
3. Review the proposed Dev-only profile and restrict exact Dev secret and session
   resources, read-only image access, and Dev-specific logs/backups as required.
   No broad managed policy or permissions passed from the existing shared
   instance. Distinguish host identity from Dev deployment and start/stop
   identity. Pin lifecycle operations to the candidate instance, never the
   shared host; verify actual Dev grants cannot mutate Production using
   authorized IAM policy inspection/simulation.
4. Define a reviewed bootstrap that mounts the dedicated data disk by stable
   identity, fails closed if the expected mount is missing, and runs
   PostgreSQL with separate bootstrap/application roles and synthetic data.
   No shared PostgreSQL superuser, Production restores, public database
   listener or secret value in Terraform. Validate persistence on stop/start
   and prove restore from a Dev-only backup. Bind manual lifecycle handling to
   the same lock as deployment; add idle stop only after pilot recovery, active
   test protection and a timed override are verified.
5. Produce a redacted plan summary, exact SHA and saved-plan integrity evidence
   through the approved review path. The first live apply must be create-only
   against verified empty isolated state, with no existing state or routing
   changes. A temporary private Dev endpoint must pass health, containment
   and repeat stop/start checks independently; separately approve any current
   Dev route cutover and keep the old Dev path for a controlled rollback.

At 40 of 730 hours/month, the modeled foundation before all unselected services
is approximately $3.23/month for t3.small or $4.06/month for t3.medium (30
GiB gp3 storage plus Linux compute at the referenced rates). A future active-only
public IPv4 would add about $0.20/month; a retained one about $3.65/month.
These are comparisons, not an approved quote or the complete runtime price.
Validate load, RAM and database headroom; do not substitute a smaller Production
instance based on average CPU alone.

See [EC2 rates](https://aws.amazon.com/ec2/instance-types/t3/),
[EBS rates](https://aws.amazon.com/ebs/general-purpose/) and
[IPv4 rates](https://aws.amazon.com/vpc/pricing/).
