# Isolated Dev operator identities — RR-831

**Bootstrap deployed. Pilot on hold.** This separate bootstrap manages
two GitHub OIDC roles, their inline policies and a managed permissions
boundary for the pilot host. The bootstrap has its own backend key,
`recruiterreply/isolated-dev-iam/bootstrap.tfstate`, outside the pilot prefix.
Neither operator manages this bootstrap or its state. There are no access
keys, new OIDC providers or automatic execution paths.

With `trusted_workflow_sha` unset the fresh plan is empty. The mocked
40-character test value demonstrates plan shape only. Never use it for
deployment. An independent administrator must review the exact reusable
workflow commit, policies and bootstrap plan before any separate approval.
Never reset the input to null to revoke access after provisioning.

## Identity boundaries

| Deployed role | Protected GitHub environment | Scope |
| --- | --- | --- |
| `recruiterreply-dev-isolated-provision` | `terraform-isolated-dev-provision` | Create and configure the reviewed pilot. Read/write only its state and lock. Normal lock release is the only object deletion grant. |
| `recruiterreply-dev-isolated-recover` | `terraform-isolated-dev-recover` | List versions under the exact state-key prefix and read an explicitly named version of that one key. No current-state write, lock removal, infrastructure mutation or restoration. |

Both trusts require the existing GitHub provider, STS audience, repository
and owner IDs, main ref, environment subject and an exact
[reusable workflow reference](https://docs.aws.amazon.com/IAM/latest/UserGuide/reference_policies_iam-condition-keys.html).
The [provisioning](../../../../.github/workflows/terraform-isolated-dev-provision.yml)
and [version inspection](../../../../.github/workflows/terraform-isolated-dev-recover.yml)
workflows are reusable only. Each requires a separately reviewed caller
pinned to the full workflow commit SHA. The manual callers pin the reusable workflows. Both environments remain inactive. Verify the
actual token claims without printing tokens. Enforce main-only deployment
branches, owner review, no administrator bypass and short sessions on both
environments. The IAM role session ceiling is one hour.

- The provisioner can list objects and versions only under the pilot
  prefix and the explicit backend discovery prefixes. Version metadata is
  needed to reject prior state hidden by a delete marker. Version content
  access belongs to the recovery role. The independent operator must check
  multipart uploads because S3 does not support restricting that list action
  by prefix. Neither role has bucket-wide multipart inventory access.
- The provisioner can create only the named host role with the independently
  managed boundary. It can pass only that role to EC2. It cannot attach
  the lifecycle policy, edit the boundary, or change operator trust.
  The boundary limits host access to agent channels, approved image pulls,
  three runtime secrets and uploads under the account's pilot backup prefix.
- Host trust is restricted to EC2. The inline deny uses the
  [EC2 role session identifier](https://docs.aws.amazon.com/IAM/latest/UserGuide/reference_policies_variables.html)
  formed from the role's unique ID and the pilot instance ID. Wrong or
  missing values fail closed. Keep EC2-only trust and control every principal
  that can pass the role or modify its trust. Session identity identifies the
  credentials' origin and cannot establish where credentials are used.
- The controller policy remains unattached. Lease requests require a present,
  nonempty set of leading keys matching the pilot ID. There is no controller
  or stop operation in this bootstrap.
- Regional EC2 discovery can see shared inventory. Creation depends on tag
  conditions, the pinned AMI, host profile, instance shape and encrypted disks.
  Tagging through EC2 CreateTags is limited to resource creation. IAM alone
  cannot enforce the exact Terraform graph, validate the contents of new
  trust and bucket policies or prove subnet isolation. Verify the saved plan,
  absence of colliding tags/names and absence of other operator grants.
  Never use these roles as interactive administrative sessions.

## Repeatable checks

From this directory in a clean checkout with Terraform 1.14.3 and the
committed provider locks, run the following plan-only checks.

```bash
set -euo pipefail
for root in . ../envs/dev-isolated; do
  terraform -chdir="$root" fmt -check -recursive
  terraform -chdir="$root" init -backend=false -input=false -lockfile=readonly
  terraform -chdir="$root" validate
  terraform -chdir="$root" test
done
python3 verify.py
```

The final step requires the AWS CLI and an authorized read-only session for
the reviewed account with caller identity, IAM SimulateCustomPolicy and
Access Analyzer ValidatePolicy access. It uses policy JSON from the two
mocked plan fixtures in memory. No state or secret values are required.
Review every finding. The two audience suggestions were checked against
single-valued StringEquals for `sts.amazonaws.com`. The simulator exercises
selected action/resource pairs including the host boundary, lease keys,
role passing, version reads, cross-environment state denials and launch
constraints. It does not assume a role or make a live write.

## Deployed operator checks

Compare the two modes from this directory. Run
`python3 -B verify_deployed.py --candidate` to simulate local Terraform
mock outputs using IAM SimulateCustomPolicy. This mode tests the proposed
policy before approval. A pass gives no evidence of deployment.

Run `python3 -B verify_deployed.py` with IAM principal simulation access
in the reviewed account. The script calls STS for account identity and the
IAM simulator for both deployed roles. It never assumes an operator or calls
EC2. Require both the individual and combined launches to pass with a
new interface placeholder and explicit private addressing. Require denial
for a concrete ENI ARN, a supplied ENI ID, missing or public addressing
and non-Dev networks. See the [decision record](../../../../docs/ISOLATED_DEV_PILOT_DECISION.md)
for the current blocker and service-side verification limits.

## Before requesting pilot creation

1. Recheck provider and OIDC claims, future workflow protections and effective
   permissions, including resource policies, KMS, tag ownership and the ability
   to create and release the exact lock. Confirm provider API dependencies
   using a separately approved isolated validation path. Treat unexpected
   denies, extra permissions or missing context as blockers.
2. Verify the existing five-object bootstrap has no drift with the approved
   reusable workflow pin `03f2edf7e952b6adc7ce2a877c459429fa1f6f47`.
   Confirm neither the bootstrap nor the pilot state prefix has existing
   unmanaged objects. Preserve default-workspace isolation and native locks.
   No approval for this step is implied by merging source changes.
3. Re-run the protected 21-create pilot review on the final main SHA.
   Its existing workflow does not validate the bootstrap. Verify the exact
   host boundary ARN and policy documents again. Follow the
   [creation and recovery runbook](../../../../docs/ISOLATED_DEV_CREATION.md)
   for separate approvals, plan integrity, cost controls and recovery.
   No routing, Production, deletion or live restoration authority is granted.
