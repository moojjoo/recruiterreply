locals {
  host_name = "recruiterreply-dev-isolated-host"
}

resource "aws_iam_role" "host" {
  count                = local.pilot_count
  name                 = local.host_name
  permissions_boundary = "arn:aws:iam::178522450316:policy/recruiterreply-dev-isolated-host-boundary"

  assume_role_policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect    = "Allow"
      Principal = { Service = "ec2.amazonaws.com" }
      Action    = "sts:AssumeRole"
    }]
  })
}

resource "aws_iam_instance_profile" "host" {
  count = local.pilot_count
  name  = local.host_name
  role  = aws_iam_role.host[0].name
}

resource "aws_iam_role_policy" "host" {
  count = local.pilot_count
  name  = "dev-isolated-runtime"
  role  = aws_iam_role.host[0].id

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Sid      = "DenyOutsidePilot"
        Effect   = "Deny"
        Action   = "*"
        Resource = "*"
        # EC2-only trust makes the session suffix the issuing instance ID.
        Condition = {
          StringNotEquals = {
            "aws:userid" = "${aws_iam_role.host[0].unique_id}:${aws_instance.dev[0].id}"
          }
        }
      },
      {
        Sid    = "RegionalAgentAndRegistry"
        Effect = "Allow"
        Action = [
          "ssm:UpdateInstanceInformation",
          "ssmmessages:CreateControlChannel", "ssmmessages:CreateDataChannel",
          "ssmmessages:OpenControlChannel", "ssmmessages:OpenDataChannel",
          "ecr:GetAuthorizationToken"
        ]
        Resource  = "*"
        Condition = { StringEquals = { "aws:RequestedRegion" = "us-east-1" } }
      },
      {
        Sid      = "PullBackend"
        Effect   = "Allow"
        Action   = ["ecr:BatchCheckLayerAvailability", "ecr:GetDownloadUrlForLayer", "ecr:BatchGetImage"]
        Resource = "arn:aws:ecr:us-east-1:178522450316:repository/recruiterreply-backend"
      },
      {
        Sid      = "ReadRuntimeOnly"
        Effect   = "Allow"
        Action   = ["secretsmanager:GetSecretValue"]
        Resource = [for key in ["runtime", "edge-signing", "proxy"] : aws_secretsmanager_secret.dev[key].arn]
      },
      {
        Sid      = "WriteDatabaseBackups"
        Effect   = "Allow"
        Action   = ["s3:PutObject"]
        Resource = "${aws_s3_bucket.backups[0].arn}/postgres/*"
      }
    ]
  })
}

# No controller principal, schedule or execution grant in this phase.
# Bind only after the controller's concurrency and target checks are reviewed.
resource "aws_iam_policy" "lifecycle" {
  count = local.pilot_count
  name  = "recruiterreply-dev-isolated-lifecycle"

  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      {
        Sid      = "PilotOnly"
        Effect   = "Allow"
        Action   = ["ec2:StartInstances", "ec2:StopInstances"]
        Resource = aws_instance.dev[0].arn
      },
      {
        Sid      = "PilotLeaseOnly"
        Effect   = "Allow"
        Action   = ["dynamodb:GetItem", "dynamodb:UpdateItem"]
        Resource = aws_dynamodb_table.lifecycle[0].arn
        Condition = {
          Null                        = { "dynamodb:LeadingKeys" = "false" }
          "ForAllValues:StringEquals" = { "dynamodb:LeadingKeys" = [aws_instance.dev[0].id] }
        }
      }
    ]
  })
}
