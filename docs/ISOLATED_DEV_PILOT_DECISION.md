# RR-831 isolated Dev pilot decision

**Hold creation.** Reviewed 2026-12-16 UTC against main
`d73c64074ae843f8280c05f01c7933fc8088403e`. This review grants no authority
to change IAM, provision resources, delete anything or change traffic.

The [protected audit](https://github.com/moojjoo/recruiterreply/actions/runs/49880666369)
passed Terraform validation, five mock tests and the complete 21-create check.
No changes, replacements or destroys were proposed. The original review window
expires at 2026-12-17 19:08:47 UTC or on a main SHA change, whichever is first.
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

- 318 of 319 individual decisions matched. Coverage includes isolated state,
  lock and named version access, protected host role creation and passing,
  region, tags, encryption, instance shape, IMDSv2, secret metadata, backup
  configuration, lease table and cross-environment denials.
- The provisioning role received implicit deny for `ec2:RunInstances` on
  the network interface with public IP explicitly false and no existing
  interface supplied. The combined EC2-VPC-EBS-Subnet scenario allowed the
  image, instance, volume, subnet and group but denied the interface.
- Isolated custom-policy simulations traced this result to the
  `PrivateInterface` condition requiring a null `ec2:NetworkInterfaceID`.
  The simulator uses a synthetic interface ARN. This does not establish
  exactly what EC2 will populate in a real launch. A boolean-only alternative
  also allowed an explicit interface ID paired with false in simulation.
  Empty-ID and negative ID-pattern variants failed the positive case.
  Do not weaken this guard based on those experiments.
- Resolve the interface condition before creation. Require a positive private
  launch case and negative cases for public IP, existing interfaces and
  unrelated networks. If AWS cannot model that distinction reliably, prefer
  a separately reviewed design binding launch to a dedicated, identified
  interface. That would require a new plan and scope review.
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
and stop deadline. No budget was changed. Neither execution role can stop
the instance. The administrator simulated as allowed to stop a synthetic
instance. Require a separately approved, exact-instance emergency stop
procedure with verified identity before launch.

After those gates pass, repeat the [creation review](ISOLATED_DEV_CREATION.md)
on the final main commit, verify independent recovery and obtain a new owner
decision tied to the exact saved plan and time window. Do not reuse IAM
bootstrap approval for the pilot.
