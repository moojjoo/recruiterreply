mock_provider "aws" {
  override_during = plan
  mock_resource "aws_iam_role" {
    defaults = { unique_id = "AROAEXAMPLEPILOT00000" }
  }
  mock_resource "aws_dynamodb_table" {
    defaults = { arn = "arn:aws:dynamodb:us-east-1:178522450316:table/example" }
  }
  mock_resource "aws_instance" {
    defaults = {
      arn = "arn:aws:ec2:us-east-1:178522450316:instance/i-00000000000000000"
      id  = "i-00000000000000000"
    }
  }
  mock_resource "aws_s3_bucket" {
    defaults = { arn = "arn:aws:s3:::recruiterreply-dev-isolated-backups-example" }
  }
}

override_resource {
  target          = aws_secretsmanager_secret.dev["runtime"]
  override_during = plan
  values          = { arn = "arn:aws:secretsmanager:us-east-1:178522450316:secret:recruiterreply/dev-isolated/runtime-abcdef" }
}

override_resource {
  target          = aws_secretsmanager_secret.dev["edge-signing"]
  override_during = plan
  values          = { arn = "arn:aws:secretsmanager:us-east-1:178522450316:secret:recruiterreply/dev-isolated/edge-signing-abcdef" }
}

override_resource {
  target          = aws_secretsmanager_secret.dev["proxy"]
  override_during = plan
  values          = { arn = "arn:aws:secretsmanager:us-east-1:178522450316:secret:recruiterreply/dev-isolated/proxy-abcdef" }
}

variables {
  foundation = {
    vpc_cidr      = "10.240.8.0/24"
    ami_id        = "ami-0a084a1652a5603a3"
    instance_type = "t3.small"
    pilot         = true
  }
}

run "pilot_is_disconnected" {
  command = plan

  assert {
    condition = (
      aws_instance.dev[0].instance_type == "t3.small" &&
      aws_instance.dev[0].iam_instance_profile == "recruiterreply-dev-isolated-host" &&
      aws_instance.dev[0].credit_specification[0].cpu_credits == "standard" &&
      aws_instance.dev[0].metadata_options[0].http_tokens == "required" &&
      aws_instance.dev[0].metadata_options[0].http_put_response_hop_limit == 1 &&
      aws_instance.dev[0].disable_api_termination &&
      aws_subnet.dev[0].availability_zone == "us-east-1a" &&
      !aws_subnet.dev[0].map_public_ip_on_launch &&
      !aws_instance.dev[0].associate_public_ip_address &&
      length(aws_security_group.dev[0].ingress) == 0 &&
      length(aws_security_group.dev[0].egress) == 0
    )
    error_message = "The pilot must use the approved, disconnected t3.small host."
  }

  assert {
    condition = (
      aws_instance.dev[0].root_block_device[0].encrypted &&
      aws_instance.dev[0].root_block_device[0].volume_size == 10 &&
      aws_ebs_volume.dev_data[0].encrypted &&
      aws_ebs_volume.dev_data[0].size == 20 &&
      aws_ebs_volume.dev_data[0].type == "gp3" &&
      !aws_s3_bucket.backups[0].force_destroy &&
      aws_s3_bucket_versioning.backups[0].versioning_configuration[0].status == "Enabled" &&
      aws_s3_bucket_public_access_block.backups[0].block_public_acls &&
      aws_s3_bucket_public_access_block.backups[0].block_public_policy &&
      aws_s3_bucket_public_access_block.backups[0].ignore_public_acls &&
      aws_s3_bucket_public_access_block.backups[0].restrict_public_buckets &&
      aws_dynamodb_table.lifecycle[0].deletion_protection_enabled
    )
    error_message = "Protect both disks, lease data and versioned private backups."
  }

  assert {
    condition = (
      length(aws_secretsmanager_secret.dev) == 5 &&
      length(jsondecode(aws_iam_role_policy.host[0].policy).Statement) == 5 &&
      jsondecode(aws_iam_role_policy.host[0].policy).Statement[0].Effect == "Deny" &&
      aws_iam_role.host[0].permissions_boundary == "arn:aws:iam::178522450316:policy/recruiterreply-dev-isolated-host-boundary" &&
      jsondecode(aws_iam_role.host[0].assume_role_policy).Statement == [{
        Action    = "sts:AssumeRole"
        Effect    = "Allow"
        Principal = { Service = "ec2.amazonaws.com" }
      }] &&
      jsondecode(aws_iam_role_policy.host[0].policy).Statement[0].Condition.StringNotEquals["aws:userid"] == "AROAEXAMPLEPILOT00000:i-00000000000000000" &&
      toset(jsondecode(aws_iam_role_policy.host[0].policy).Statement[3].Resource) == toset([
        for key in ["runtime", "edge-signing", "proxy"] : aws_secretsmanager_secret.dev[key].arn
      ]) &&
      jsondecode(aws_iam_role_policy.host[0].policy).Statement[4].Resource == "arn:aws:s3:::recruiterreply-dev-isolated-backups-example/postgres/*" &&
      jsondecode(aws_iam_role_policy.host[0].policy).Statement[4].Action == ["s3:PutObject"] &&
      jsondecode(aws_iam_role_policy.host[0].policy).Statement[3].Action == ["secretsmanager:GetSecretValue"] &&
      jsondecode(aws_iam_policy.lifecycle[0].policy).Statement[0].Action == ["ec2:StartInstances", "ec2:StopInstances"] &&
      jsondecode(aws_iam_policy.lifecycle[0].policy).Statement[0].Resource == aws_instance.dev[0].arn &&
      jsondecode(aws_iam_policy.lifecycle[0].policy).Statement[1].Condition.Null["dynamodb:LeadingKeys"] == "false" &&
      jsondecode(aws_iam_policy.lifecycle[0].policy).Statement[1].Condition["ForAllValues:StringEquals"]["dynamodb:LeadingKeys"] == [aws_instance.dev[0].id]
    )
    error_message = "Keep privileged secrets, backup reads and lifecycle actions out of the host profile."
  }
}

run "reject_pilot_drift" {
  command = plan
  variables {
    foundation = {
      vpc_cidr      = "10.240.8.0/24"
      ami_id        = "ami-0a084a1652a5603a3"
      instance_type = "t3.medium"
      pilot         = true
    }
  }
  expect_failures = [var.foundation]
}
