terraform {
  required_version = ">= 1.14.3, < 2.0.0"

  # Supply a separately reviewed state bucket and expected account at init.
  backend "s3" {
    key          = "recruiterreply/test-archive/terraform.tfstate"
    region       = "us-east-1"
    encrypt      = true
    use_lockfile = true
  }

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 6.58"
    }
  }
}

variable "account_id" {
  type        = string
  nullable    = false
  description = "Reviewed AWS account owning the Test backups and the new archive."

  validation {
    condition     = can(regex("^[0-9]{12}$", var.account_id))
    error_message = "Supply a 12-digit AWS account ID."
  }
}

variable "source_keys" {
  type        = object({ daily = string, final = string })
  sensitive   = true
  nullable    = false
  description = "Two exact Test dump keys from the private, independently reviewed manifest."

  validation {
    condition = alltrue([for key in values(var.source_keys) :
      can(regex("^test/([A-Za-z0-9_-][A-Za-z0-9_.-]*/)*[A-Za-z0-9_-][A-Za-z0-9_.-]*[.]dump$", key))
    ]) && var.source_keys.daily != var.source_keys.final
    error_message = "Use distinct Test dump keys with URL-safe paths and no wildcards."
  }
}

provider "aws" {
  region              = "us-east-1"
  allowed_account_ids = [var.account_id]
}

locals {
  archive_name = "recruiterreply-test-archive-${var.account_id}"
  archive_arn  = "arn:aws:s3:::${local.archive_name}"
  source_name  = "recruiterreply-postgres-backups-${var.account_id}"
  source_arn   = "arn:aws:s3:::${local.source_name}"
  copy_role    = "arn:aws:iam::${var.account_id}:role/RecruiterReplyTestArchiveCopy"
  targets = {
    daily = "${local.archive_arn}/test/2026-12-14/daily.dump"
    final = "${local.archive_arn}/test/2026-12-15/final.dump"
  }
}

resource "aws_s3_bucket" "archive" {
  bucket        = local.archive_name
  force_destroy = false
  tags = {
    Application                       = "recruiterreply"
    Environment                       = "test"
    ManagedBy                         = "terraform"
    "recruiterreply:application-id"   = "recruiterreply"
    "recruiterreply:environment-type" = "test"
  }

  lifecycle {
    prevent_destroy = true
  }
}

resource "aws_s3_bucket_public_access_block" "archive" {
  bucket                  = aws_s3_bucket.archive.id
  block_public_acls       = true
  block_public_policy     = true
  ignore_public_acls      = true
  restrict_public_buckets = true
}

resource "aws_s3_bucket_ownership_controls" "archive" {
  bucket = aws_s3_bucket.archive.id
  rule {
    object_ownership = "BucketOwnerEnforced"
  }
}

resource "aws_s3_bucket_server_side_encryption_configuration" "archive" {
  bucket = aws_s3_bucket.archive.id
  rule {
    apply_server_side_encryption_by_default {
      sse_algorithm = "AES256"
    }
  }
}

resource "aws_s3_bucket_versioning" "archive" {
  bucket = aws_s3_bucket.archive.id
  versioning_configuration {
    status = "Enabled"
  }
}

resource "aws_s3_bucket_policy" "archive" {
  bucket = aws_s3_bucket.archive.id
  policy = local.archive_policy
  depends_on = [
    aws_s3_bucket_public_access_block.archive,
    aws_s3_bucket_ownership_controls.archive,
    aws_s3_bucket_server_side_encryption_configuration.archive,
    aws_s3_bucket_versioning.archive,
  ]

  lifecycle {
    prevent_destroy = true
  }
}
