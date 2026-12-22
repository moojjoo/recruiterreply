mock_provider "aws" {
  mock_data "aws_iam_policy_document" {
    override_during = plan
    defaults        = { json = "{}" }
  }
  mock_data "aws_region" {
    defaults = { region = "us-east-1" }
  }
  mock_resource "aws_acm_certificate" {
    override_during = plan
    defaults        = { domain_validation_options = [] }
  }
}

mock_provider "aws" {
  alias = "distribution"
  mock_data "aws_default_tags" {
    defaults = { tags = {} }
  }
}

variables {
  create_buckets            = true
  aws_account_id            = "000000000000"
  frontend_bucket_names     = { dev = "example-dev", test = "example-test", prod = "example-prod" }
  private_distribution_tags = { Application = "fixture", ManagedBy = "terraform", Environment = "global" }
  existing_cloudfront_distribution_ids = {
    dev = "EXAMPLEDEV", test = "EXAMPLETEST", prod = "EXAMPLEPROD"
  }
  prod_viewer_certificate_arn = "arn:aws:acm:us-east-1:000000000000:certificate/00000000-0000-0000-0000-000000000000"
}

run "identify_frontend_environments" {
  command = plan
  assert {
    condition = alltrue([
      for env, label in { dev = "development", test = "test", prod = "production" } :
      aws_cloudfront_distribution.this[env].tags == tomap(merge(
        env == "prod" ? {} : var.private_distribution_tags,
        {
          "recruiterreply:application-id"   = "recruiterreply"
          "recruiterreply:environment-type" = label
        }
      )) &&
      aws_s3_bucket.this[env].tags["recruiterreply:environment-type"] == label &&
      aws_s3_bucket.this[env].tags["Name"] == var.frontend_bucket_names[env] &&
      aws_s3_bucket.this[env].tags["BucketLabel"] == env &&
      aws_cloudfront_function.spa_router[env].tags["recruiterreply:environment-type"] == label
    ])
    error_message = "Preserve legacy tags and add only the two identification keys on the Production distribution."
  }
  assert {
    condition = (
      aws_acm_certificate.prod_frontend[0].tags["recruiterreply:environment-type"] == "production" &&
      aws_cloudfront_function.noindex["dev"].tags["recruiterreply:environment-type"] == "development" &&
      aws_cloudfront_function.noindex["test"].tags["recruiterreply:environment-type"] == "test"
    )
    error_message = "Identify the Production certificate and both private noindex functions."
  }
}

run "reject_provider_defaults" {
  command = plan
  override_data {
    target = data.aws_default_tags.distribution
    values = { tags = { Unexpected = "default" } }
  }
  expect_failures = [aws_cloudfront_distribution.this]
}
