mock_provider "aws" {
  mock_data "aws_caller_identity" {
    defaults = { account_id = "000000000000" }
  }

  mock_resource "aws_iam_role" {
    defaults = { arn = "arn:aws:iam::000000000000:role/fixture" }
  }

  mock_data "aws_iam_policy_document" {
    defaults = { json = "{\"Version\":\"2012-10-17\",\"Statement\":[]}" }
  }
}

# Only the bytes matter to the mocked provider. Never publish these fixtures.
variables {
  environment            = "dev"
  package_file           = "main.tf"
  signing_key_secret_arn = "arn:aws:secretsmanager:us-east-1:000000000000:secret:fixture"
  replay_table_arn       = "arn:aws:dynamodb:us-east-1:000000000000:table/fixture"
}

run "dev_package" {
  command = plan

  assert {
    condition = (
      aws_lambda_function.edge.code_sha256 == filebase64sha256("main.tf") &&
      aws_lambda_function.edge.filename == var.package_file &&
      aws_lambda_function.edge.publish
    )
    error_message = "Compare the reviewed package to the Lambda-reported digest and keep publishing versions."
  }
}

run "different_package" {
  command = plan
  variables {
    environment  = "test"
    package_file = "tests/package.tftest.hcl"
  }

  assert {
    condition = (
      aws_lambda_function.edge.code_sha256 == filebase64sha256("tests/package.tftest.hcl") &&
      aws_lambda_function.edge.code_sha256 != filebase64sha256("main.tf")
    )
    error_message = "The Lambda digest must follow a change in package bytes."
  }
}
