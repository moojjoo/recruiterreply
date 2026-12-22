# Retain the two Test database dumps

This standalone root and the operator tool cover the December 14 and 15, 2026 Test dumps under #954 and #831. The owner approved retention through **March 31, 2027 inclusive UTC** and preparation for review. Neither the PR nor an approval to deploy the application to Dev grants AWS execution authority.

Aim to verify both copies by January 7. The originals expire at 00:00 UTC on January 14 and 15 respectively. Review continued retention by March 15. No lifecycle rule expires the copies. Keep them after March 31 until a separate decision permits disposal. This is policy-based protection, not immutable Object Lock. The bucket administrator can change policy. Review administrative access and alert on changes before use.

## Offline checks

From the repository root, use a clean checkout with no AWS credentials.

```bash
root=infra/aws/terraform/test-archive
terraform -chdir="$root" fmt -check -recursive
terraform -chdir="$root" init -backend=false -input=false -lockfile=readonly
terraform -chdir="$root" validate
terraform -chdir="$root" test
PYTHONPATH=scripts/aws python3 -B -m unittest discover -s scripts/aws/tests
```

The tests use a mock provider and simulated AWS responses. They cannot prove effective permissions or restore integrity.

## Provisioning review

1. Keep source keys, manifests, Terraform inputs, plans, state, outputs and grants in private storage outside the checkout. Use a dedicated provisioning principal and a separately approved versioned S3 backend. Supply its bucket and allowed account IDs at initialization. Confirm the isolated state key is unused and the proposed destination name is available in the expected account. Never initialize against the shared global root or adopt an existing bucket. Do not target unrelated infrastructure.
2. Use a private tfvars JSON file with `account_id` and `source_keys` containing `daily` and `final`. Match each exact Test key against its private metadata pin before planning. Verify account, region, operator, network, and the two Test tags. Review a complete saved plan for exactly six additions (bucket, public access block, ownership controls, encryption, versioning, policy), no updates and no deletions. Inspect source grants and inherited access. Account for ongoing storage of two 50,533 byte objects plus requests, retained versions, state and monitoring.
3. Review the sensitive `copy_role_policy` output and the separate trust policy for a new dedicated same-account role named `RecruiterReplyTestArchiveCopy`. Only the approved operator should be able to assume it. No shared host, application or CI access. This root creates no IAM roles. Require independent review of exact payloads, IAM policy validation, effective permissions and explicit owner approvals before provisioning state, infrastructure or access. Never grant wildcard data access. Revoke the temporary role access after verification under the approved change plan.
4. After separately approved provisioning, verify the bucket settings and evaluated policy, including denied deletes, direct uploads, unrelated copies and public access. Allow at least 15 minutes after first enabling versioning. Confirm no competing writers. The copy uses [conditional CopyObject](https://docs.aws.amazon.com/AmazonS3/latest/API/API_CopyObject.html) with the original ETag and destination If-None-Match. Fail closed if the CLI, permissions or service reject either condition.

## Copy review

Prepare a private JSON bundle next to the independently reviewed `test-retention-metadata.json`. Use a directory with mode 0700 and files with mode 0600. Include these fields.

| Field | Value |
| --- | --- |
| account_id, source_keys | Same values as reviewed Terraform inputs |
| source_identity_sha256 | Approved SHA-256 of account ID, LF, exact source bucket name with no trailing newline |
| manifest_sha256 | Approved SHA-256 of the original metadata file bytes |
| archive_policy | Parsed JSON object from the independently reviewed raw Terraform output of the same name |
| verified_versions | Empty object on first use. For recovery only, map previously verified daily or final entries to their exact destination version IDs |

The metadata file is a two-element JSON array. Each entry has day (14 or 15 as a string), keySha256, LastModified, ContentLength, ETag, ChecksumCRC64NVME, ServerSideEncryption and expiration (the HTTP date inside the S3 expiry-date field). Preserve CLI time formatting and ETag quotes. Confirm the reviewed digest independently. Never regenerate pins merely to pass a check.

Use the dedicated role and AWS CLI v2 in WSL. With private bundle path and independently supplied bundle digest, the default invocation only checks metadata.

```bash
python3 -B scripts/aws/preserve_test_backups.py "$bundle" --reviewed-sha256 "$approved_digest"
```

Review this exact bundle, policy and tool revision independently. Only after separate owner approval for the two copies may the authorized operator append `--copy-approved`. Record exact version IDs privately via ListObjectVersions and confirm the corresponding version HEADs. No tags or custom metadata are inherited. The script has no restore or delete operation.

## Failure and recovery

Stop on drift, a timeout, failed verification or unexpected versions. Inspect existing versions and delete markers privately before any retry. Preserve both originals and every valid copy. Independently check the exact version, size, full-object checksum, encryption and absence of expiration. Bind successful versions into a newly reviewed bundle and obtain renewed authorization before resuming just the missing copy. Never overwrite an unexpected object. Escalate immediately if a deadline is at risk. Before execution withdraw the proposal if needed. After provisioning restrict access through separately approved changes and retain the bucket and state.

Before the earlier expiry, separately authorize data access and isolated recovery testing. Compare the SHA-256 of each exact source with its pinned retained version in memory. Inspect each archive and restore each in its own disposable, nonprivileged PostgreSQL 16 sandbox using tmpfs, no network, host mounts or credentials. Compare migration history, schema, counts and representative aggregates per pair. Investigate discrepancies against the earlier 19-table baseline. Verify cleanup. The normal helper chooses one key and cannot establish both restores. Keep Test retirement on hold until recovery and remaining dependencies are verified.
