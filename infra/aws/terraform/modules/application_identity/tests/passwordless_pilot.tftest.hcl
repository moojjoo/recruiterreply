# #737: the passwordless email code pilot is off by default and Dev-only.
mock_provider "aws" {}

variables {
  environment                   = "dev"
  domain_prefix                 = "recruiterreply-dev-app-synthetic"
  callback_urls                 = ["https://api-dev.example.test/api/auth/cognito/callback"]
  logout_urls                   = ["https://dev.example.test/login"]
  ses_from_email                = "no-reply@example.test"
  ses_source_arn                = "arn:aws:ses:us-east-1:000000000000:identity/example.test"
  managed_login_domain          = "app-auth-dev.recruiterreply.com"
  managed_login_certificate_arn = "arn:aws:acm:us-east-1:000000000000:certificate/00000000-0000-0000-0000-000000000000"
}

run "off_by_default_adds_no_sign_in_policy" {
  command = plan

  assert {
    condition     = length(aws_cognito_user_pool.application.sign_in_policy) == 0
    error_message = "With the pilot off the pool must not manage a sign-in policy."
  }

  assert {
    condition     = aws_cognito_user_pool.application.mfa_configuration == "OFF"
    error_message = "The application pool MFA setting must not change."
  }
}

run "dev_pilot_offers_email_code_and_keeps_password" {
  command = plan

  variables {
    passwordless_email_otp_enabled = true
  }

  assert {
    condition = toset(aws_cognito_user_pool.application.sign_in_policy[0].allowed_first_auth_factors) == toset([
      "PASSWORD", "EMAIL_OTP"
    ])
    error_message = "The pilot must offer exactly password and email one-time code."
  }

  assert {
    condition     = aws_cognito_user_pool.application.user_pool_tier == "ESSENTIALS"
    error_message = "Email one-time codes need the Essentials tier."
  }
}

run "pilot_is_refused_outside_dev" {
  command = plan

  variables {
    environment                    = "test"
    managed_login_domain           = ""
    managed_login_certificate_arn  = ""
    passwordless_email_otp_enabled = true
  }

  expect_failures = [var.passwordless_email_otp_enabled]
}

run "pilot_needs_the_v2_managed_login_domain" {
  command = plan

  variables {
    managed_login_domain           = ""
    managed_login_certificate_arn  = ""
    passwordless_email_otp_enabled = true
  }

  expect_failures = [aws_cognito_user_pool.application]
}
