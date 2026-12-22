terraform {
  required_version = ">= 1.14.3, < 2.0.0"

  backend "s3" {
    bucket              = "recruiterreply-terraform-state-178522450316"
    key                 = "recruiterreply/isolated-dev-iam/bootstrap.tfstate"
    region              = "us-east-1"
    use_lockfile        = true
    encrypt             = true
    allowed_account_ids = ["178522450316"]
  }

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 6.58"
    }
  }
}

provider "aws" {
  region              = "us-east-1"
  allowed_account_ids = ["178522450316"]

  default_tags {
    tags = merge({
      Application = "recruiterreply"
      Environment = "dev-isolated"
      ManagedBy   = "terraform"
    }, module.resource_tags.by_environment["dev-isolated"])
  }
}

module "resource_tags" {
  source = "../modules/resource_tags"
}
