mock_provider "aws" {
  mock_data "aws_kms_alias" {
    defaults = {
      target_key_arn = "arn:aws:kms:us-east-1:000000000000:key/00000000-0000-0000-0000-000000000001"
    }
  }
  mock_resource "aws_kms_key" {
    defaults = {
      arn = "arn:aws:kms:us-east-1:000000000000:key/00000000-0000-0000-0000-000000000001"
    }
  }
}

variables {
  app_name     = "fixture"
  environments = ["dev", "prod"]
}

run "default_has_no_test_dependencies" {
  command = plan
  assert {
    condition     = length(aws_kms_key.sessions) == 2 && length(data.aws_kms_alias.retained_test) == 0
    error_message = "Test retention must be explicit."
  }
}

run "retain_key_without_table_or_permissions" {
  command = apply
  variables {
    retain_test_key = true
  }
  assert {
    condition = (
      toset(keys(output.kms_key_arns)) == toset(["dev", "prod", "test"]) &&
      aws_kms_alias.sessions["test"].name == "alias/fixture-test-bff-sessions" &&
      toset(keys(output.table_names)) == var.environments &&
      toset(keys(output.iam_policy_fragments)) == var.environments
    )
    error_message = "Retain Test encryption only, without a Test table or permission fragment."
  }
}

run "reject_redirected_alias" {
  command = plan
  variables {
    retain_test_key = true
  }
  override_data {
    target = data.aws_kms_alias.retained_test[0]
    values = {
      target_key_arn = "arn:aws:kms:us-east-1:000000000000:key/00000000-0000-0000-0000-000000000002"
    }
  }
  expect_failures = [aws_kms_key.sessions["test"]]
}
