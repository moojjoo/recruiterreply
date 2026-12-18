# RecruiterReply EC2 Docker image retention (#385, #505, #937)

## Preview only

Run **EC2 Backend Image Retention** manually on reviewed `main`. It has no apply input. It streams the checked-out preview helper through SSM under the host deployment lock. This works even when the 80% disk preflight prevents a Dev deployment from installing an updated helper. Deployment previews run after the backend health check. Neither workflow removes images. The separate ECR policy below is unchanged.

The runner uses Actions artifact read access to verify the promotion manifest archive digest, source workflow, successful main run, environment, release SHA and recorded backend digest. Historical manifests that lack explicit run IDs must match the run URL and first attempt. Duplicate records must agree. The in-flight release uses its verified build digest before the promotion manifest exists. ECR tags are mutable and serve only as a cross-check. No additional EC2 IAM grant is needed.

Read the structured `SUMMARY` before candidate details. Check `rollback_verified` and `rollback_evidence.gaps`. Missing, expired or conflicting evidence blocks candidate selection. Manifest retention is 90 days, so archived environments may need separately verified historical records. The summary precedes candidate lines because SSM can truncate long output. Candidate count cannot predict reclaimed disk space when layers are shared.

## Local protections

- Count each Docker image ID once. Match exact backend repository tags and SHA-256 digest references in either Docker field. Preserve foreign aliases, operator tags, multiple digests and images used by running or stopped containers.
- Keep images created in the last 14 days, images of unknown age, and the first three distinct successful releases per environment including an in-flight release. The EC2 lookup verifies up to three successful Dev promotion jobs and skips build, smoke and maintenance records. It still reads up to five Test and four Production SHAs.
- The preview fingerprint covers the repository, policy, rollback mappings, image IDs, timestamps, full reference lists and protection categories. A fingerprint does not authorize deletion. The legacy host CLI rejects apply for digest inventories and evidence-bearing previews.
- Before any future cleanup, obtain separate approval of a complete plan. Revalidate mappings, references and container use under `/tmp/recruiterreply-docker-deploy.lock`. Preserve PostgreSQL, volumes, backups and other repositories. Do not bypass the disk guard. A preview alone does not resolve capacity pressure.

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
