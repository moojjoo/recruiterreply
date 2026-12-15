# #737: the BFF client manages its auth flows only while the Dev pilot is on.
mock_provider "aws" {}

variables {
  environment         = "dev"
  user_pool_id        = "us-east-1_synthetic"
  resource_identifier = "https://api-dev.example.test"
  callback_urls       = ["https://api-dev.example.test/api/auth/cognito/callback"]
  logout_urls         = ["https://dev.example.test/login"]
}

run "off_by_default_leaves_auth_flows_unmanaged" {
  command = plan

  assert {
    condition     = output.managed_explicit_auth_flows == null
    error_message = "With the pilot off the BFF client's auth flows must not be managed."
  }
}

run "dev_pilot_allows_choice_based_sign_in" {
  command = plan

  variables {
    passwordless_email_otp_enabled = true
  }

  assert {
    condition     = contains(output.managed_explicit_auth_flows, "ALLOW_USER_AUTH")
    error_message = "Managed login needs ALLOW_USER_AUTH for choice-based sign-in."
  }

  assert {
    condition     = contains(aws_cognito_user_pool_client.bff.supported_identity_providers, "Google")
    error_message = "The pilot must leave Google sign-in available."
  }
}

run "pilot_is_refused_outside_dev" {
  command = plan

  variables {
    environment                    = "test"
    passwordless_email_otp_enabled = true
  }

  expect_failures = [var.passwordless_email_otp_enabled]
}
