provider "aws" {
  region = var.aws_region

  default_tags {
    tags = local.common_tags
  }
}

# The Production distribution has no legacy global tags. Supply only the two
# identification keys there and retain existing defaults on private distributions.
provider "aws" {
  alias               = "distribution"
  region              = var.aws_region
  allowed_account_ids = [data.aws_caller_identity.current.account_id]
}
