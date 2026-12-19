# RecruiterReply EC2 Docker image retention (#385, #505, #937, #943)

## Automatic retention: in-use images plus the release floor

The host keeps only backend images used by running or stopped containers and the last three verified releases per environment. There is no local age window: ECR keeps release history (10 Dev, 5 Test, 4 Production builds) and rollback pulls from it. Retention applies automatically in two places, both under the host deployment lock:

- After every backend deploy, once the health check passes, **Apply backend image retention** in `promote.yml` removes eligible images. The deploy has already succeeded, so a refused or failed cleanup only warns.
- **EC2 Backend Image Retention** runs daily from `main` (09:17 UTC) in apply mode and fails visibly when the apply is refused or a removal fails. It recovers space even when the 80% disk preflight blocks deploys. A manual dispatch defaults to `preview`; choose `apply` to remove.

Both stream the reviewed helper from the checkout through SSM (`.github/scripts/run-image-retention.sh`), wait up to 600 seconds for the deployment lock, and never install anything on the host. Apply removes only when rollback evidence is complete. Otherwise the helper deletes nothing and reports a preview with `apply_refused`. Each candidate's tags, digests and container use are rechecked immediately before removal, and each exact backend tag and digest reference is removed individually.

The runner uses Actions artifact read access to verify the promotion manifest archive digest, source workflow, successful main run, environment, release SHA and recorded backend digest. Historical manifests that lack explicit run IDs must match the run URL and first attempt. Duplicate records must agree. The in-flight release uses its verified build digest before the promotion manifest exists. ECR tags are mutable and serve only as a cross-check. No additional EC2 IAM grant is needed.

Read the structured `SUMMARY` before candidate or `REMOVED` lines. Check `rollback_verified` and `rollback_evidence.gaps`. Missing, expired or conflicting evidence blocks candidate selection and removal. Manifest retention is 90 days, so archived environments may need separately verified historical records. The summary precedes candidate lines because SSM can truncate long output. Candidate count cannot predict reclaimed disk space when layers are shared.

## Local protections

- Count each Docker image ID once. Match exact backend repository tags and SHA-256 digest references in either Docker field. Preserve foreign aliases, operator tags, multiple digests and images used by running or stopped containers.
- Keep images of unknown or future age, and the first three distinct successful releases per environment including an in-flight release. No other age window applies. The EC2 lookup verifies up to three successful Dev promotion jobs and skips build, smoke and maintenance records. It still reads up to five Test and four Production SHAs.
- The preview fingerprint covers the repository, policy, rollback mappings, image IDs, timestamps, full reference lists and protection categories. The legacy count-based CLI (`--keep`) still rejects apply for digest inventories.
- Cleanup never touches PostgreSQL, volumes, backups, other repositories or ECR, and never bypasses the disk guard.

Run offline checks with `python3 -m unittest discover -s tests -p 'test_docker_image_prune.py'`.

## Amazon ECR retention

The manually dispatched **ECR Backend Image Retention** workflow inventories only the
`recruiterreply-backend` ECR repository. It reuses the successful GitHub deployment histories
above, protects the five newest immutable SHA builds, protects untagged images for seven days,
and protects any image carrying a non-SHA tag. The workflow has no schedule and defaults to a
preview. It does not contact the EC2 host or remove local Docker images.

An apply requires both `DELETE-ECR-DEV10-TEST5-PROD4` and the exact 64-character plan digest
from a fresh preview. The planner binds that digest to the complete paginated ECR inventory,
tags, timestamps, sizes, deployment policy, protected reasons, and candidates. Any intervening
push or tag change changes the digest and stops the apply. Tagged candidates are removed by
their expected tags; old untagged candidates are removed by digest. AWS-reported partial
failures fail the workflow.

The Terraform GitHub Actions role grants `ecr:BatchDeleteImage` and `ecr:DescribeImages` only
on the `recruiterreply-backend` repository. Apply that reviewed IAM change
through the separately approved Terraform process before the first ECR apply; this feature does
not run Terraform or delete images during normal Dev deployment.

The preview's `candidate_reported_bytes` is the sum of ECR image manifest sizes, not a billing
forecast. ECR deduplicates shared layers, so billed storage savings can be materially lower.
