mock_provider "aws" {}

run "default_has_no_resources" {
  command = plan

  assert {
    condition = (
      length(aws_vpc.dev) == 0 &&
      length(aws_subnet.dev) == 0 &&
      length(aws_security_group.dev) == 0 &&
      length(aws_instance.dev) == 0 &&
      length(aws_ebs_volume.dev_data) == 0 &&
      length(aws_volume_attachment.dev_data) == 0 &&
      length(aws_iam_role.host) == 0 &&
      length(aws_iam_policy.lifecycle) == 0 &&
      length(aws_dynamodb_table.lifecycle) == 0 &&
      length(aws_s3_bucket.backups) == 0 &&
      length(aws_secretsmanager_secret.dev) == 0
    )
    error_message = "The null input must not create any AWS resources."
  }
}

run "synthetic_candidate_is_disconnected_and_persistent" {
  command = plan

  variables {
    foundation = {
      vpc_cidr      = "10.240.8.0/24"
      ami_id        = "ami-00000000000000000"
      instance_type = "t3.medium"
    }
  }

  assert {
    condition = (
      length(aws_iam_instance_profile.host) == 0 &&
      length(aws_secretsmanager_secret.dev) == 0 &&
      length(aws_s3_bucket.backups) == 0 &&
      length(aws_iam_policy.lifecycle) == 0 &&
      length(aws_dynamodb_table.lifecycle) == 0 &&
      !aws_subnet.dev[0].map_public_ip_on_launch &&
      !aws_instance.dev[0].associate_public_ip_address &&
      length(aws_security_group.dev[0].ingress) == 0 &&
      length(aws_security_group.dev[0].egress) == 0
    )
    error_message = "The candidate must be private with no security group ingress or egress."
  }

  assert {
    condition = (
      aws_instance.dev[0].disable_api_termination &&
      aws_instance.dev[0].instance_initiated_shutdown_behavior == "stop" &&
      aws_instance.dev[0].metadata_options[0].http_tokens == "required" &&
      aws_instance.dev[0].root_block_device[0].encrypted &&
      aws_ebs_volume.dev_data[0].encrypted &&
      aws_ebs_volume.dev_data[0].size == 20
    )
    error_message = "The candidate requires IMDSv2, termination protection, stop behavior and encrypted separate storage."
  }
}

run "reject_non_private_input" {
  command = plan

  variables {
    foundation = {
      vpc_cidr      = "8.8.8.0/24"
      ami_id        = "ami-00000000000000000"
      instance_type = "t3.medium"
    }
  }

  expect_failures = [var.foundation]
}
