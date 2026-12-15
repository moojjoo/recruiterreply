# Values are provisioned separately and must never enter Terraform state.
resource "aws_secretsmanager_secret" "dev" {
  for_each = local.pilot ? toset(["runtime", "migration", "bootstrap", "edge-signing", "proxy"]) : toset([])

  name                    = "recruiterreply/dev-isolated/${each.key}"
  recovery_window_in_days = 30

  lifecycle {
    prevent_destroy = true
  }
}

resource "aws_s3_bucket" "backups" {
  count = local.pilot_count

  bucket_prefix = "recruiterreply-dev-isolated-backups-"
  force_destroy = false

  lifecycle {
    prevent_destroy = true
  }
}

resource "aws_s3_bucket_public_access_block" "backups" {
  count = local.pilot_count

  bucket                  = aws_s3_bucket.backups[0].id
  block_public_acls       = true
  block_public_policy     = true
  ignore_public_acls      = true
  restrict_public_buckets = true
}

resource "aws_s3_bucket_versioning" "backups" {
  count  = local.pilot_count
  bucket = aws_s3_bucket.backups[0].id

  versioning_configuration {
    status = "Enabled"
  }
}

resource "aws_s3_bucket_server_side_encryption_configuration" "backups" {
  count  = local.pilot_count
  bucket = aws_s3_bucket.backups[0].id

  rule {
    apply_server_side_encryption_by_default {
      sse_algorithm = "AES256"
    }
  }
}

resource "aws_s3_bucket_policy" "backups" {
  count      = local.pilot_count
  bucket     = aws_s3_bucket.backups[0].id
  depends_on = [aws_s3_bucket_public_access_block.backups]

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Sid       = "RequireTLS"
      Effect    = "Deny"
      Principal = "*"
      Action    = "s3:*"
      Resource  = [aws_s3_bucket.backups[0].arn, "${aws_s3_bucket.backups[0].arn}/*"]
      Condition = { Bool = { "aws:SecureTransport" = "false" } }
    }]
  })
}

# A stale lease requires controller reconciliation. Do not expire rows via TTL.
resource "aws_dynamodb_table" "lifecycle" {
  count = local.pilot_count

  name                        = "recruiterreply-dev-isolated-lifecycle"
  billing_mode                = "PAY_PER_REQUEST"
  hash_key                    = "instance_id"
  deletion_protection_enabled = true

  attribute {
    name = "instance_id"
    type = "S"
  }

  lifecycle {
    prevent_destroy = true
  }
}
