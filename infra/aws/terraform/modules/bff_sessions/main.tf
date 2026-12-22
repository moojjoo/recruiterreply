locals {
  key_environments = var.retain_test_key ? setunion(var.environments, toset(["test"])) : var.environments
}

# Independent lookup of the existing binding. A missing alias must block the plan.
data "aws_kms_alias" "retained_test" {
  count = var.retain_test_key ? 1 : 0
  name  = "alias/${var.app_name}-test-bff-sessions"
}

resource "aws_kms_key" "sessions" {
  for_each = local.key_environments

  description             = "${var.app_name} ${each.key} BFF session encryption"
  deletion_window_in_days = 30
  enable_key_rotation     = true

  lifecycle {
    prevent_destroy = true

    postcondition {
      condition = each.key == "test" && var.retain_test_key ? (
        self.arn == data.aws_kms_alias.retained_test[0].target_key_arn
      ) : true
      error_message = "Stop and reconcile the retained Test session key with its existing alias."
    }
  }

  tags = merge(var.tags, {
    Application = var.app_name
    Environment = each.key
    Purpose     = "BFF OAuth session encryption"
  }, module.resource_tags.by_environment[each.key])
}

resource "aws_kms_alias" "sessions" {
  for_each = local.key_environments

  name          = "alias/${var.app_name}-${each.key}-bff-sessions"
  target_key_id = aws_kms_key.sessions[each.key].key_id

  lifecycle {
    prevent_destroy = true
  }
}

resource "aws_dynamodb_table" "sessions" {
  for_each = var.environments

  name         = "${var.app_name}-${each.key}-bff-sessions"
  billing_mode = "PAY_PER_REQUEST"
  hash_key     = "session_id_hash"

  attribute {
    name = "session_id_hash"
    type = "S"
  }

  ttl {
    attribute_name = "expires_at"
    enabled        = true
  }

  point_in_time_recovery {
    enabled = true
  }

  server_side_encryption {
    enabled     = true
    kms_key_arn = aws_kms_key.sessions[each.key].arn
  }

  lifecycle {
    prevent_destroy = true
  }

  tags = merge(var.tags, {
    Application = var.app_name
    Environment = each.key
    Purpose     = "BFF OAuth sessions"
  }, module.resource_tags.by_environment[each.key])
}

module "resource_tags" {
  source = "../resource_tags"
}
