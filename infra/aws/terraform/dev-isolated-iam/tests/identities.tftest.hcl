mock_provider "aws" {}

run "default_disabled" {
  command = plan
  assert {
    condition     = length(aws_iam_role.operator) == 0 && length(aws_iam_role_policy.operator) == 0 && length(aws_iam_policy.host_boundary) == 0
    error_message = "The default plan must not create identities."
  }
}

run "separate_operators" {
  command = plan
  variables {
    trusted_workflow_sha = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
  }
  assert {
    condition = one([
      for rule in jsondecode(aws_iam_role_policy.operator["provision"].policy).Statement :
      rule if rule.Sid == "WriteRescue"
      ]) == {
      Sid    = "WriteRescue"
      Effect = "Allow"
      Action = "s3:PutObject"
      Resource = [
        "arn:aws:s3:::recruiterreply-dev-rescue-178522450316/pilot/incidents/*",
        "arn:aws:s3:::recruiterreply-dev-rescue-178522450316/pilot/probes/*"
      ]
      Condition = { StringEquals = {
        "s3:x-amz-server-side-encryption" = "AES256"
        "s3:if-none-match"                = "*"
      } }
    }
    error_message = "Allow only encrypted, conditional writes to both rescue prefixes."
  }
  assert {
    condition = one([
      for rule in jsondecode(aws_iam_role_policy.operator["provision"].policy).Statement :
      rule if rule.Sid == "FreezeAfterRescue"
      ]) == {
      Sid       = "FreezeAfterRescue"
      Effect    = "Allow"
      Action    = "s3:ListBucketVersions"
      Resource  = "arn:aws:s3:::recruiterreply-dev-rescue-178522450316"
      Condition = { StringEquals = { "s3:prefix" = "pilot/incidents/" } }
    }
    error_message = "Limit rescue discovery to incident versions."
  }
  assert {
    condition = (
      toset(keys(aws_iam_role.operator)) == toset(["provision", "recover"]) &&
      alltrue([for name, role in aws_iam_role.operator :
        role.name == "recruiterreply-dev-isolated-${name}" &&
        role.max_session_duration == 3600 &&
        jsondecode(role.assume_role_policy).Statement == [{
          Action    = "sts:AssumeRoleWithWebIdentity"
          Effect    = "Allow"
          Principal = { Federated = "arn:aws:iam::178522450316:oidc-provider/token.actions.githubusercontent.com" }
          Condition = { StringEquals = {
            "token.actions.githubusercontent.com:aud"                 = "sts.amazonaws.com"
            "token.actions.githubusercontent.com:ref"                 = "refs/heads/main"
            "token.actions.githubusercontent.com:repository_id"       = "1273232896"
            "token.actions.githubusercontent.com:repository_owner_id" = "6118065"
            "token.actions.githubusercontent.com:job_workflow_ref"    = "moojjoo/recruiterreply/.github/workflows/terraform-isolated-dev-${name}.yml@aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
            "token.actions.githubusercontent.com:sub"                 = "repo:moojjoo/recruiterreply:environment:terraform-isolated-dev-${name}"
          } }
        }]
      ])
    )
    error_message = "Trust only the role-specific GitHub environment and STS audience."
  }
  assert {
    condition = one([
      for rule in jsondecode(aws_iam_role_policy.operator["provision"].policy).Statement :
      rule if rule.Sid == "PrivateInterface"
      ]) == {
      Sid      = "PrivateInterface"
      Action   = "ec2:RunInstances"
      Effect   = "Allow"
      Resource = "arn:aws:ec2:us-east-1:178522450316:network-interface/*"
      Condition = {
        Bool          = { "ec2:AssociatePublicIpAddress" = "false" }
        StringNotLike = { "ec2:NetworkInterfaceID" = "eni-*" }
      }
    }
    error_message = "Require explicit private addressing and reject concrete network interface IDs."
  }
  assert {
    condition = (
      length(aws_iam_role_policy.operator["provision"].policy) <= 10240 &&
      aws_iam_policy.host_boundary[0].name == "recruiterreply-dev-isolated-host-boundary"
    )
    error_message = "Check IAM inline policy quota and boundary name."
  }
}

run "reject_mutable_workflow" {
  command = plan
  variables {
    trusted_workflow_sha = "main"
  }
  expect_failures = [var.trusted_workflow_sha]
}
