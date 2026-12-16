# Bootstrap independently of the pilot. Neither role can change this root.
variable "trusted_workflow_sha" {
  description = "Reviewed commit of the two dedicated reusable workflows. Null leaves this bootstrap disabled."
  type        = string
  default     = null

  validation {
    condition     = var.trusted_workflow_sha == null || can(regex("^[0-9a-f]{40}$", var.trusted_workflow_sha))
    error_message = "Pin a full lowercase commit SHA, never a branch or tag."
  }
}

locals {
  account = "178522450316"
  region  = "us-east-1"
  prefix  = "recruiterreply-dev-isolated"
  roles   = var.trusted_workflow_sha != null ? toset(["provision", "recover"]) : toset([])
  bucket  = "arn:aws:s3:::recruiterreply-terraform-state-${local.account}"
  key     = "recruiterreply/isolated-dev/foundation.tfstate"
  state   = "${local.bucket}/${local.key}"
  host    = "arn:aws:iam::${local.account}:role/${local.prefix}-host"
  profile = "arn:aws:iam::${local.account}:instance-profile/${local.prefix}-host"
  ceiling = "arn:aws:iam::${local.account}:policy/${local.prefix}-host-boundary"
  backups = "arn:aws:s3:::${local.prefix}-backups-*"
  secrets = "arn:aws:secretsmanager:${local.region}:${local.account}:secret:recruiterreply/dev-isolated"
  table   = "arn:aws:dynamodb:${local.region}:${local.account}:table/${local.prefix}-lifecycle"
}

resource "aws_iam_role" "operator" {
  for_each             = local.roles
  name                 = "${local.prefix}-${each.key}"
  max_session_duration = 3600

  assume_role_policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect    = "Allow"
      Action    = "sts:AssumeRoleWithWebIdentity"
      Principal = { Federated = "arn:aws:iam::${local.account}:oidc-provider/token.actions.githubusercontent.com" }
      Condition = {
        StringEquals = {
          "token.actions.githubusercontent.com:aud"                 = "sts.amazonaws.com"
          "token.actions.githubusercontent.com:ref"                 = "refs/heads/main"
          "token.actions.githubusercontent.com:repository_id"       = "1273232896"
          "token.actions.githubusercontent.com:repository_owner_id" = "6118065"
          "token.actions.githubusercontent.com:job_workflow_ref"    = "moojjoo/recruiterreply/.github/workflows/terraform-isolated-dev-${each.key}.yml@${var.trusted_workflow_sha}"
          "token.actions.githubusercontent.com:sub"                 = "repo:moojjoo/recruiterreply:environment:terraform-isolated-dev-${each.key}"
        }
      }
    }]
  })

  lifecycle {
    prevent_destroy = true
  }
}

resource "aws_iam_role_policy" "operator" {
  for_each = local.roles
  role     = aws_iam_role.operator[each.key].id
  name     = "isolated-dev-${each.key}"
  policy   = each.key == "provision" ? local.provision : local.recover

  lifecycle {
    prevent_destroy = true
  }
}

# Version inspection only. Restoring a prior state requires a separate decision.
locals {
  recover = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Sid       = "ListPilotVersions"
        Effect    = "Allow"
        Action    = "s3:ListBucketVersions"
        Resource  = local.bucket
        Condition = { StringEquals = { "s3:prefix" = local.key } }
      },
      {
        Sid       = "ReadNamedStateVersion"
        Effect    = "Allow"
        Action    = "s3:GetObjectVersion"
        Resource  = local.state
        Condition = { Null = { "s3:VersionId" = "false" } }
      },
      {
        Sid       = "ForbidAllOtherOperations"
        Effect    = "Deny"
        NotAction = ["s3:ListBucketVersions", "s3:GetObjectVersion"]
        Resource  = "*"
      }
    ]
  })
}
