# A separate bootstrap owner controls the ceiling. The pilot inline policy
# further narrows the grants to the actual instance session and bucket.
resource "aws_iam_policy" "host_boundary" {
  count = var.trusted_workflow_sha != null ? 1 : 0
  name  = "${local.prefix}-host-boundary"

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Effect = "Allow"
        Action = [
          "ssm:UpdateInstanceInformation", "ssmmessages:CreateControlChannel",
          "ssmmessages:CreateDataChannel", "ssmmessages:OpenControlChannel",
          "ssmmessages:OpenDataChannel", "ecr:GetAuthorizationToken"
        ]
        Resource  = "*"
        Condition = { StringEquals = { "aws:RequestedRegion" = local.region } }
      },
      {
        Effect   = "Allow"
        Action   = ["ecr:BatchCheckLayerAvailability", "ecr:GetDownloadUrlForLayer", "ecr:BatchGetImage"]
        Resource = "arn:aws:ecr:${local.region}:${local.account}:repository/recruiterreply-backend"
      },
      {
        Effect   = "Allow"
        Action   = "secretsmanager:GetSecretValue"
        Resource = [for key in ["runtime", "edge-signing", "proxy"] : "${local.secrets}/${key}-??????"]
      },
      {
        Effect    = "Allow"
        Action    = "s3:PutObject"
        Resource  = "${local.backups}/postgres/*"
        Condition = { StringEquals = { "s3:ResourceAccount" = local.account } }
      }
    ]
  })

  lifecycle {
    prevent_destroy = true
  }
}
