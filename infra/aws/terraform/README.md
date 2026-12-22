# Terraform AWS Infrastructure

This Terraform stack provisions AWS infrastructure for RecruiterReply, split into
one **global** root and one root per **environment** (`dev`, `test`, `prod`),
each with its own S3 remote state.

## Resource identification (#964)

Follow [AWS tagging guidance](https://docs.aws.amazon.com/tag-editor/latest/userguide/best-practices-and-strats.html).
Use `module.resource_tags.by_environment` to add `recruiterreply:application-id=recruiterreply`
and `recruiterreply:environment-type` to owned resources. Use `development`, `test`,
`production`, `development-isolated` or `shared` according to the workload. Keep existing
tags, including `Application` and `Environment`, which may govern access. The host and
network in `envs/dev` serve multiple environments. The account-wide GitHub OIDC
provider is excluded. Never put personal data, credentials or account identifiers in these keys.

**Hold writes.** The code defines desired tags. Keep the [ownership handoff](../rout53/README.md)
and #930 header change separate. Do not apply a broad plan or use this change to restore
or delete Test resources. A tag-only operation requires a fresh private inventory, verified
ownership, service support, tag capacity, access-policy checks, independent review and
owner approval of the exact resource list and rollback. Re-read all tags immediately before
and after each change. Stop on conflicts, unrelated differences or errors. To roll back,
remove only newly added keys whose values still match the approved change. Preserve all
other keys and stop for review if a subsequent edit conflicts.

Run `terraform init -backend=false` and `terraform test` in `modules/resource_tags`,
`modules/frontend`, `modules/logging`, `modules/bff_sessions` and `email-forwarding-iam`.
Validate the frontend provider alias through the `global` root. Mocks check intended tags,
not service permissions or live drift.

## Current deployed topology (Issue #342)

**The shared EC2 API host is managed only by `envs/dev`.** Dev, Test,
and Production use separate backend containers and PostgreSQL databases on
that host; their actual database isolation and Docker configuration must be
verified operationally, not inferred from Terraform. The global root owns the
Dev and Prod frontend CloudFront/S3 stacks. Existing backend secrets are named
`recruiterreply/{dev,prod}/backend-app-secrets` and are referenced by
metadata lookups, not created or populated by Terraform.

The Test environment was retired in #831 and its root removed. The `envs/prod` root deliberately contains **no managed
infrastructure resources**. It only resolves existing secret metadata. Its
former prospective standalone VPC/EC2/RDS configurations are archived as
`main.tf.dedicated-stack.example` and `outputs.tf.dedicated-stack.example`.
Do not rename those examples to `.tf` or apply them without a separately
reviewed architecture/cost/migration approval.

**Important:** Terraform plans can still show output-only state changes.
Review all plans, especially the Dev EC2 security-group ingress change and
`frontend_buckets` output removal, before any apply. No Test/Production
infrastructure deployment or state mutation is authorized by this change.

## Structure

- `global/`: account-wide resources, applied once
  - GitHub Actions OIDC provider + deploy role (`modules/github_oidc`), shared by
    `deploy-dev.yml`, `deploy-test.yml`, `deploy-prod.yml`
  - Optional separate application Cognito identity resources
    (`modules/application_identity`) for Dev/Test BFF authentication. The
    private perimeter pool remains managed independently by
    `modules/private_environment_identity`.
  - Frontend S3 buckets + CloudFront distributions for all three environments
    (`modules/frontend`, which fans out per environment internally via `for_each`)
  - State key: `recruiterreply/global/terraform.tfstate`
- `envs/dev/`: owns the existing shared EC2 API host, network, IAM, and optional RDS configuration.
- `envs/prod/`: metadata-only root for the existing Prod secret; no dedicated EC2, VPC, or RDS.
- `modules/`: shared reusable modules.

All three roots have separate Terraform state. Only `envs/dev` manages the shared API host.

## Usage

```bash
cd infra/aws/terraform/global
terraform init
terraform plan
terraform apply
```

```bash
cd infra/aws/terraform/envs/dev   # or envs/prod
terraform init
terraform plan
terraform apply
```

Each `envs/<name>/terraform.tfvars` is loaded automatically by Terraform
(the file is literally named `terraform.tfvars`), so no `-var-file` flag is
needed.

## Deployments

The shared API host is managed by `envs/dev`; Test/Production deployment
workflows must continue targeting that existing host, with environment-specific
containers, secret names, and database names. Do not set a Test/Production
`EC2_INSTANCE_ID` from these metadata-only roots. Review deployment workflow
variables before changing any target.

## PostgreSQL backups

The `global` root creates a dedicated private S3 bucket named
`<app_name>-postgres-backups-<account_id>`. It blocks public access, requires
TLS and AES-256 server-side encryption, and expires objects after 30 days.
The existing shared-host IAM role must be reviewed for least-privilege access
to each required environment backup prefix. The prospective per-environment
EC2-role policies in the compute module are not deployed for Test/Production. The bucket is protected from accidental
Terraform destruction.

Do not apply any root until its plan is reviewed and explicitly approved. The
promotion workflow installs a daily 02:00 UTC backup timer and a monthly 03:00
UTC restore-test timer on the target host. The backup job reads the deployed
backend's connection string from Secrets Manager, verifies it identifies that
environment, stages a mode-0600 custom-format `pg_dump` on the encrypted EC2
root disk, validates it, and uploads it to S3 with AES-256 encryption. The
temporary dump is removed on exit; a failed dump does not replace an earlier
object.

The monthly restore check downloads the latest environment backup into a
temporary PostgreSQL container with a `tmpfs` data directory and no network.
It never connects to a live database or mounts, stops, or modifies an existing
Docker volume. To run it manually on the environment host:

```bash
sudo /usr/local/libexec/recruiterreply/test_postgres_backup_restore.sh prod
```

Substitute `dev` or `test` for those environments. Check timer/service results
with `systemctl list-timers 'recruiterreply-postgres-*'` and
`journalctl -u 'recruiterreply-postgres-backup@prod.service'` (or the matching
restore-test unit). The `global` and environment Terraform applies and an
environment promotion are still explicit operator actions; this change does
not run them.

## Notes

- Replace `ami_id` values with current region-appropriate AMIs as needed.
- Provide `db_password` via `-var`, a `*.auto.tfvars` file (gitignored), or
  Secrets Manager integration if you don't want auto-generated credentials.
- `global/terraform.tfvars` bucket names must stay globally unique across all
  of S3.
- See [`MIGRATION.md`](./MIGRATION.md) before running `terraform init` for the
  first time against these new backend keys — the existing single-state
  deployment needs to be split first, or `envs/dev` will try to recreate
  resources that already exist.

Application Cognito identity changes require a separate reviewed global plan.
When enabled, the application pool and BFF clients are created together, and
the resulting identifiers plus client secrets must be written to the
environment's existing backend secret through the approved secret operation.
The perimeter Cognito variables must not be changed as part of that operation.
