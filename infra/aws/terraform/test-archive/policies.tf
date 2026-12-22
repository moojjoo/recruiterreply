locals {
  object_actions = ["s3:GetObject", "s3:GetObjectVersion", "s3:PutObject"]
  inspect_bucket = ["s3:GetBucketLocation", "s3:GetBucketVersioning", "s3:GetLifecycleConfiguration"]
  inspect_archive = concat(local.inspect_bucket, [
    "s3:GetBucketPolicy", "s3:GetBucketPublicAccessBlock", "s3:GetBucketOwnershipControls",
    "s3:GetEncryptionConfiguration", "s3:ListBucketVersions",
  ])

  # Denies apply even to inherited identity grants. Keeping the objects past
  # March 31, 2027 is safe until retirement and deletion are separately approved.
  archive_policy = jsonencode({
    Version = "2012-10-17"
    Statement = concat([
      {
        Sid       = "RequireTLS"
        Effect    = "Deny"
        Principal = "*"
        Action    = "s3:*"
        Resource  = [local.archive_arn, "${local.archive_arn}/*"]
        Condition = { Bool = { "aws:SecureTransport" = "false" } }
      },
      {
        Sid       = "PreventExpirationAndBucketDeletion"
        Effect    = "Deny"
        Principal = "*"
        Action    = ["s3:PutLifecycleConfiguration", "s3:DeleteBucket"]
        Resource  = local.archive_arn
      },
      {
        Sid       = "OnlyDedicatedRoleCanAccessObjects"
        Effect    = "Deny"
        Principal = "*"
        Action    = "s3:*"
        Resource  = "${local.archive_arn}/*"
        Condition = { ArnNotEquals = { "aws:PrincipalArn" = local.copy_role } }
      },
      {
        Sid       = "PreventObjectDeletionAndOtherMutations"
        Effect    = "Deny"
        Principal = "*"
        NotAction = local.object_actions
        Resource  = "${local.archive_arn}/*"
      },
      {
        Sid         = "OnlyReviewedTargets"
        Effect      = "Deny"
        Principal   = "*"
        Action      = local.object_actions
        NotResource = values(local.targets)
      },
      {
        Sid       = "PreventCopyRoleFromChangingBucket"
        Effect    = "Deny"
        Principal = "*"
        NotAction = local.inspect_archive
        Resource  = local.archive_arn
        Condition = { ArnEquals = { "aws:PrincipalArn" = local.copy_role } }
      },
      {
        Sid       = "RequireSSES3"
        Effect    = "Deny"
        Principal = "*"
        Action    = "s3:PutObject"
        Resource  = "${local.archive_arn}/*"
        Condition = { StringNotEquals = { "s3:x-amz-server-side-encryption" = "AES256" } }
      }
      ], [for name, arn in local.targets : {
        Sid       = "Require${title(name)}Source"
        Effect    = "Deny"
        Principal = "*"
        Action    = "s3:PutObject"
        Resource  = arn
        Condition = { StringNotEquals = { "s3:x-amz-copy-source" = "${local.source_name}/${var.source_keys[name]}" } }
    }])
  })
}

output "archive_policy" {
  description = "Private expected archive bucket policy for the copy preflight."
  value       = local.archive_policy
  sensitive   = true
}

# Review and provision this policy on the dedicated role separately. This root
# does not create a trust relationship or change any existing IAM principal.
output "copy_role_policy" {
  sensitive   = true
  description = "Minimal identity policy for RecruiterReplyTestArchiveCopy."
  value = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Effect   = "Allow"
        Action   = local.inspect_bucket
        Resource = local.source_arn
      },
      {
        Effect   = "Allow"
        Action   = "s3:GetObject"
        Resource = [for key in values(var.source_keys) : "${local.source_arn}/${key}"]
      },
      {
        Effect   = "Allow"
        Action   = local.inspect_archive
        Resource = local.archive_arn
      },
      {
        Effect   = "Allow"
        Action   = local.object_actions
        Resource = values(local.targets)
      },
    ]
  })
}
