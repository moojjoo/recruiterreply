# RR-831 isolated Dev pilot decision

**Hold creation.** Reviewed 2026-12-16 UTC against main
`d73c64074ae843f8280c05f01c7933fc8088403e`. This review grants no authority
to change IAM, provision resources, delete anything or change traffic.

The [protected audit](https://github.com/moojjoo/recruiterreply/actions/runs/49883177887)
passed Terraform validation, five mock tests and the complete 21-create check.
No changes, replacements or destroys were proposed. The review window
expires at 2026-12-17 19:20:45 UTC or on a main SHA change, whichever is first.
Rerun after any correction. The audit discarded its plan. Its success cannot
substitute for review of the later execution plan.

## Inventory for review

| Count | Scope |
| ---: | --- |
| 3 | VPC 10.240.8.0/24, private subnet 10.240.8.0/26 in us-east-1a, security group with no ingress or egress |
| 3 | t3.small with encrypted 10 GiB gp3 root, encrypted 20 GiB gp3 data disk and attachment |
| 4 | EC2 host role with existing permissions boundary, instance profile, inline role policy, unattached lifecycle policy |
| 5 | Empty Dev secret containers for runtime, migration, bootstrap, edge signing and proxy |
| 5 | Backup bucket, public access block, versioning, encryption and TLS policy |
| 1 | On-demand DynamoDB lifecycle lease table with deletion protection |

No public address, NAT, gateway, route, peering, DNS cutover, PostgreSQL installation,
database migration, controller, scheduler or application deployment. The host
starts running and remains disconnected. This does not complete Dev isolation.

The reviewed Ubuntu 24.04 x86_64 image `ami-0a084a1652a5603a3` was available
from owner `099720109477`. AWS listed the instance type in the requested zone.
The default EBS key was `alias/aws/ebs`. Neither of the two regional VPC CIDRs
overlapped the pilot. No colliding host role, profile, lifecycle policy, table,
secret names including scheduled deletions, matching backup bucket or pending
state multipart upload was found. The isolated tag search returned the expected
bootstrap boundary. Repeat inventory immediately before any future creation.

## Permission evidence and stop conditions

The five bootstrap objects matched the approved plan on read-back, including
both trust documents, one-hour session limits, role tags, inline policies,
absence of other managed policy attachments and the unused boundary. The
bootstrap refresh plan had no changes. Both environments remain main-only
with owner review, administrator bypass disabled and no activation SHA.
The existing audit used its read-only role. Neither execution role was assumed.

Run `python3 -B verify_deployed.py` from
[the IAM root](../infra/aws/terraform/dev-isolated-iam/README.md) using a
review identity with IAM simulation access. This runs read-only
[principal simulations](https://docs.aws.amazon.com/IAM/latest/APIReference/API_SimulatePrincipalPolicy.html)
against deployed roles with synthetic resources. A nonzero exit blocks approval.

- Deployed roles matched 324 of 325 decisions. The new private interface
  was implicitly denied in the individual and combined launches. All five
  other combined resources passed. The deployed policy requires a null
  `ec2:NetworkInterfaceID` even when the simulator derives an identifier
  from the resource ARN.
- Candidate mode (`python3 -B verify_deployed.py --candidate`) passed all
  325 decisions and the combined launch. The simulation models a new
  interface with `network-interface/*`. A concrete ENI ARN models an existing
  interface. The candidate requires explicit false for public addressing
  and excludes IDs matching `eni-*`. Missing and public addressing, concrete
  interfaces, a supplied ENI ID with private addressing and unrelated
  subnet/group tags were denied. The simulator cannot prove which identifier
  EC2 supplies at launch. Retain this as a service-side verification gap.
- The separate IAM plan showed one in-place change to the provisioning
  inline policy's `PrivateInterface` condition. No other actions were planned.
  The protected pilot audit on main covers a different Terraform root.
  Require separate IAM approval and repeat deployed checks after any update.
- The pinned [VPC provider](https://github.com/hashicorp/terraform-provider-aws/blob/v6.60.0/internal/service/ec2/vpc_.go#L299-L314)
  treats denied default ACL and main route-table lookups as warnings. The
  [bucket provider](https://github.com/hashicorp/terraform-provider-aws/blob/v6.60.0/internal/service/s3/bucket.go#L804-L857)
  and [tag helpers](https://github.com/hashicorp/terraform-provider-aws/blob/v6.60.0/internal/service/s3/tags.go)
  have conditional fallbacks for denied new tagging APIs. Legacy bucket
  tagging simulated as allowed. Confirm actual provider behavior independently.
- [Simulation limitations](https://docs.aws.amazon.com/IAM/latest/UserGuide/access_policies_testing-policies.html)
  apply. Live OIDC claims, session policies, service-side context, lock writes
  and release, bucket operations and effective KMS use remain unverified.
  Do not use the creation workflow as a test. The recovery role reads named
  pilot versions only. The hosted creation job still needs a durable failed
  first-write recovery path and independent rehearsal before activation.

## Emergency stop and recovery evidence

IAM simulation for a synthetic us-east-1 instance allowed `robert-admin`,
implicitly denied the provisioner and explicitly denied recovery. The proposed
lifecycle policy restricts start and stop to its target and denies termination
in simulation. It remains unattached. There is no automatic stop or live
instance on which to verify shutdown.

Before launch, name a responder and secure separate stop authority. For an
emergency, freeze automation and match the recorded instance ID in account
`178522450316`, us-east-1 against the approved pilot tags, VPC, profile and
both encrypted volume IDs. Escalate any mismatch. Verify the responder's
identity and check StopInstances in dry-run mode for that ID only. Require
`DryRunOperation` and explicit approval before a normal stop. Wait for
`stopped`, verify both volumes remain attached and record residual charges.
Never force, terminate, detach or restart under stop authority.

The earlier CloudShell synthetic decryption proof used a separately held
private key under the same AWS administrator. Rechecking the encrypted
bootstrap test object's version, encryption and SHA-256 passed. Offline
backup and recovery tests passed. The [synthetic rehearsal](ISOLATED_DEV_RECOVERY_REHEARSAL.md)
checks process exit and ciphertext integrity on one machine. Keep a protected copy of the private key
outside CloudShell. Neither IAM login nor the public recipient can decrypt
the backup. The bootstrap exercise does not cover hosted pilot failures.
The pilot prefix had no versions, delete markers or pending uploads. Rehearse
durable encrypted capture and independent recovery of a failed first write
before activation. Use the [incident procedure](ISOLATED_DEV_CREATION.md)
for reconciliation and require separate approval before restoration or restart.

## Cost and owner decisions

AWS Price List checks for us-east-1 returned $0.0208 per Linux compute hour,
$0.08 per gp3 GiB-month and $0.40 per secret-month. For a full month, fixed
disk and secret costs total $4.40. Compute adds $15.18 at 730 hours, for
**$19.58 plus usage**. At 40 hours the subtotal would be $5.23. Neither
estimate includes backup storage, requests, logs or later connectivity.

At review, the monthly account budget was $45, with $24.38 actual and $47.33
forecast. The forecast alert was already in ALARM before pilot creation.
The pilot figures are full-month examples, not a forecast for the remainder
of December. Confirm an incremental spend ceiling and alerts, named responder
and stop deadline. No budget was changed.

After those gates pass, repeat the [creation review](ISOLATED_DEV_CREATION.md)
on the final main commit, verify independent recovery and obtain a new owner
decision tied to the exact saved plan and time window. Do not reuse IAM
bootstrap approval for the pilot.
