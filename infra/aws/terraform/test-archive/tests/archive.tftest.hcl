mock_provider "aws" {}

variables {
  account_id = "123456789012"
  source_keys = {
    daily = "test/example/daily.dump"
    final = "test/separate/final.dump"
  }
}

run "private_test_archive" {
  command = plan

  assert {
    condition = (
      aws_s3_bucket.archive.bucket == "recruiterreply-test-archive-123456789012" &&
      !aws_s3_bucket.archive.force_destroy &&
      aws_s3_bucket.archive.tags["recruiterreply:application-id"] == "recruiterreply" &&
      aws_s3_bucket.archive.tags["recruiterreply:environment-type"] == "test" &&
      aws_s3_bucket_public_access_block.archive.block_public_acls &&
      aws_s3_bucket_public_access_block.archive.block_public_policy &&
      aws_s3_bucket_public_access_block.archive.ignore_public_acls &&
      aws_s3_bucket_public_access_block.archive.restrict_public_buckets &&
      one(aws_s3_bucket_ownership_controls.archive.rule).object_ownership == "BucketOwnerEnforced" &&
      one(one(aws_s3_bucket_server_side_encryption_configuration.archive.rule).apply_server_side_encryption_by_default).sse_algorithm == "AES256" &&
      one(aws_s3_bucket_versioning.archive.versioning_configuration).status == "Enabled"
    )
    error_message = "The archive requires private, encrypted, versioned Test storage."
  }

  assert {
    condition = (
      aws_s3_bucket_policy.archive.policy == output.archive_policy &&
      alltrue([for s in jsondecode(output.archive_policy).Statement : s.Effect == "Deny" && s.Principal == "*"]) &&
      one([for s in jsondecode(output.archive_policy).Statement : s if s.Sid == "RequireTLS"]).Condition.Bool["aws:SecureTransport"] == "false" &&
      contains(one([for s in jsondecode(output.archive_policy).Statement : s if s.Sid == "PreventExpirationAndBucketDeletion"]).Action, "s3:PutLifecycleConfiguration") &&
      one([for s in jsondecode(output.archive_policy).Statement : s if s.Sid == "OnlyDedicatedRoleCanAccessObjects"]).Condition.ArnNotEquals["aws:PrincipalArn"] == "arn:aws:iam::123456789012:role/RecruiterReplyTestArchiveCopy" &&
      one([for s in jsondecode(output.archive_policy).Statement : s if s.Sid == "PreventObjectDeletionAndOtherMutations"]).NotAction == ["s3:GetObject", "s3:GetObjectVersion", "s3:PutObject"]
    )
    error_message = "Archive policy must guard against inherited access, deletion, expiry and plain HTTP."
  }

  assert {
    condition = (
      { for s in jsondecode(output.archive_policy).Statement : s.Resource => s.Condition.StringNotEquals["s3:x-amz-copy-source"] if can(s.Condition.StringNotEquals["s3:x-amz-copy-source"]) } == {
        "arn:aws:s3:::recruiterreply-test-archive-123456789012/test/2026-12-14/daily.dump" = "recruiterreply-postgres-backups-123456789012/test/example/daily.dump"
        "arn:aws:s3:::recruiterreply-test-archive-123456789012/test/2026-12-15/final.dump" = "recruiterreply-postgres-backups-123456789012/test/separate/final.dump"
      } &&
      one([for s in jsondecode(output.archive_policy).Statement : s if s.Sid == "OnlyReviewedTargets"]).NotResource == jsondecode(output.copy_role_policy).Statement[3].Resource &&
      jsondecode(output.copy_role_policy).Statement[1].Action == "s3:GetObject" &&
      jsondecode(output.copy_role_policy).Statement[1].Resource == [
        "arn:aws:s3:::recruiterreply-postgres-backups-123456789012/test/example/daily.dump",
        "arn:aws:s3:::recruiterreply-postgres-backups-123456789012/test/separate/final.dump"
      ] &&
      !strcontains(output.copy_role_policy, "*") &&
      !strcontains(output.copy_role_policy, "Delete")
    )
    error_message = "Each destination must match its own source and operator permissions must stay scoped."
  }
}

run "reject_wrong_account" {
  command = plan
  variables { account_id = "123" }
  expect_failures = [var.account_id]
}

run "reject_production_source" {
  command = plan
  variables {
    source_keys = { daily = "prod/example/daily.dump", final = "test/a.dump" }
  }
  expect_failures = [var.source_keys]
}

run "reject_duplicate_keys" {
  command = plan
  variables {
    source_keys = { daily = "test/a.dump", final = "test/a.dump" }
  }
  expect_failures = [var.source_keys]
}

run "reject_wildcard" {
  command = plan
  variables {
    source_keys = { daily = "test/a.dump", final = "test/*.dump" }
  }
  expect_failures = [var.source_keys]
}

run "reject_dot_segments" {
  command = plan
  variables {
    source_keys = { daily = "test/a.dump", final = "test/../prod/a.dump" }
  }
  expect_failures = [var.source_keys]
}
