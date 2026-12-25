terraform {
  required_version = ">= 1.7.0"

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = ">= 5.0"
    }
  }
}

provider "aws" {
  region = var.aws_region
}

provider "aws" {
  alias  = "use1"
  region = "us-east-1"
}

# The global frontend owns the distribution and origin. Keep the serving
# certificate and viewer function at their existing local addresses.
data "aws_cloudfront_distribution" "prod" {
  id = var.prod_cloudfront_distribution_id

  lifecycle {
    postcondition {
      condition     = self.enabled && toset(self.aliases) == toset([var.domain_name, "www.${var.domain_name}"])
      error_message = "Expected the enabled Production distribution with the apex and www aliases."
    }
  }
}

variable "aws_region" {
  description = "AWS region for Route 53 operations."
  type        = string
  default     = "us-east-1"
}

variable "domain_name" {
  description = "Root domain managed in Route 53."
  type        = string
  default     = "recruiterreply.com"
}

variable "api_target_ipv4" {
  description = "Shared API host Elastic IP from envs/dev output ec2_elastic_ip."
  type        = string
}

variable "cloudfront_zone_id" {
  description = "CloudFront hosted zone ID (usually Z2FDTNDATAQYW2)."
  type        = string
  default     = "Z2FDTNDATAQYW2"
}

variable "prod_cloudfront_distribution_id" {
  description = "Existing Production distribution ID verified against the global frontend."
  type        = string
  nullable    = false
}

variable "prod_frontend_bucket_name" {
  description = "Existing Production origin bucket name verified against the global frontend."
  type        = string
  nullable    = false

  validation {
    condition     = length(trimspace(var.prod_frontend_bucket_name)) > 0
    error_message = "Provide the existing Production origin bucket name."
  }
}

variable "create_frontend_records" {
  description = "Create frontend Route 53 alias records to CloudFront distributions. Set false until CloudFront is ready."
  type        = bool
  default     = false
}

variable "dev_cloudfront_domain_name" {
  description = "CloudFront domain for dev frontend (for example d111111abcdef8.cloudfront.net)."
  type        = string
  default     = ""
}

variable "prod_cloudfront_domain_name" {
  description = "CloudFront domain for prod frontend (for example d333333abcdef8.cloudfront.net)."
  type        = string
  default     = ""
}

resource "aws_route53_zone" "root" {
  tags = module.resource_tags.by_environment["shared"]
  name = var.domain_name
}

# Frontend domains to CloudFront distributions.
resource "aws_route53_record" "frontend_dev" {
  count   = var.create_frontend_records && var.dev_cloudfront_domain_name != "" ? 1 : 0
  zone_id = aws_route53_zone.root.zone_id
  name    = "dev.${var.domain_name}"
  type    = "A"

  alias {
    name                   = var.dev_cloudfront_domain_name
    zone_id                = var.cloudfront_zone_id
    evaluate_target_health = false
  }
}

resource "aws_route53_record" "frontend_prod" {
  count   = var.create_frontend_records ? 1 : 0
  zone_id = aws_route53_zone.root.zone_id
  name    = var.domain_name
  type    = "A"

  alias {
    name                   = var.prod_cloudfront_domain_name != "" ? var.prod_cloudfront_domain_name : data.aws_cloudfront_distribution.prod.domain_name
    zone_id                = var.cloudfront_zone_id
    evaluate_target_health = false
  }
}

resource "aws_route53_record" "frontend_prod_www" {
  count   = var.create_frontend_records ? 1 : 0
  zone_id = aws_route53_zone.root.zone_id
  name    = "www.${var.domain_name}"
  type    = "A"

  alias {
    name                   = var.prod_cloudfront_domain_name != "" ? var.prod_cloudfront_domain_name : data.aws_cloudfront_distribution.prod.domain_name
    zone_id                = var.cloudfront_zone_id
    evaluate_target_health = false
  }
}

# API domains to EC2 public IP/EIP.
resource "aws_route53_record" "api_dev" {
  zone_id = aws_route53_zone.root.zone_id
  name    = "api-dev.${var.domain_name}"
  type    = "A"
  ttl     = 300
  records = [var.api_target_ipv4]
}

resource "aws_route53_record" "api_prod" {
  zone_id = aws_route53_zone.root.zone_id
  name    = "api.${var.domain_name}"
  type    = "A"
  ttl     = 300
  records = [var.api_target_ipv4]
}

# #954: retire only duplicate state bindings. These seven resource blocks
# cover eight instances, including both DNS validation records. Review the
# exact instance list and both states before any separately approved apply.
removed {
  from = aws_cloudfront_distribution.prod_frontend
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_cloudfront_origin_access_control.prod_frontend
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_s3_bucket_policy.prod_frontend
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_s3_bucket_public_access_block.prod_frontend
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_s3_bucket_ownership_controls.prod_frontend
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_s3_bucket.prod_frontend
  lifecycle {
    destroy = false
  }
}

removed {
  from = aws_route53_record.prod_frontend_cert_validation
  lifecycle {
    destroy = false
  }
}

resource "aws_acm_certificate" "prod_frontend" {
  tags     = module.resource_tags.by_environment["prod"]
  count    = 1
  provider = aws.use1

  domain_name               = var.domain_name
  subject_alternative_names = ["www.${var.domain_name}"]
  validation_method         = "DNS"

  lifecycle {
    create_before_destroy = true
    prevent_destroy       = true
  }
}

resource "aws_cloudfront_function" "prod_frontend_router" {
  tags    = module.resource_tags.by_environment["prod"]
  count   = 1
  name    = "recruiterreply-prod-route53-router"
  runtime = "cloudfront-js-2.0"
  comment = "Redirect www and route known production SPA paths"
  publish = true

  lifecycle {
    prevent_destroy = true
  }

  code = <<-JS
    function handler(event) {
      var request = event.request;
      var host = request.headers.host && request.headers.host.value;
      if (host === 'www.${var.domain_name}') {
        return {
          statusCode: 301,
          statusDescription: 'Moved Permanently',
          headers: { location: { value: 'https://${var.domain_name}' + request.uri } }
        };
      }

      var redirects = {
        '/seo-recruiter-replies.html': '/guides/how-to-reply-to-a-recruiter',
        '/seo-job-offer-comparison.html': '/guides/compare-job-offers',
        '/seo-salary-negotiation.html': '/guides/salary-negotiation-email'
      };
      if (redirects[request.uri]) {
        return {
          statusCode: 301,
          statusDescription: 'Moved Permanently',
          headers: { location: { value: 'https://${var.domain_name}' + redirects[request.uri] } }
        };
      }

      var prerendered = [
        '/pricing', '/policy', '/terms', '/cookies', '/login', '/register',
        '/forgot-password', '/reset-password', '/404',
        '/guides/how-to-reply-to-a-recruiter', '/guides/compare-job-offers',
        '/guides/salary-negotiation-email'
      ];
      if (prerendered.indexOf(request.uri) !== -1) {
        request.uri = request.uri + '/index.html';
        return request;
      }

      var appRoutes = [
        '/dashboard', '/analyze', '/reply', '/compare', '/profile',
        '/opportunities', '/career-profile', '/recruiter-inbox',
        '/gmail/connected', '/auth/google/callback'
      ];
      if (appRoutes.indexOf(request.uri) !== -1) request.uri = '/index.html';
      return request;
    }
  JS
}

resource "aws_acm_certificate_validation" "prod_frontend" {
  count    = 1
  provider = aws.use1

  certificate_arn = aws_acm_certificate.prod_frontend[0].arn
  validation_record_fqdns = [
    for option in aws_acm_certificate.prod_frontend[0].domain_validation_options :
    trimsuffix(option.resource_record_name, ".")
  ]
}

output "route53_hosted_zone_id" {
  description = "Hosted zone ID for the domain."
  value       = aws_route53_zone.root.zone_id
}

output "route53_name_servers" {
  description = "Name servers to set at Network Solutions for delegation."
  value       = aws_route53_zone.root.name_servers
}

output "prod_frontend_bucket_name" {
  description = "S3 bucket name used by the production CloudFront distribution."
  value       = var.prod_frontend_bucket_name
}

output "prod_cloudfront_distribution_id" {
  description = "CloudFront distribution ID for production frontend."
  value       = data.aws_cloudfront_distribution.prod.id
}

output "prod_cloudfront_domain_name" {
  description = "CloudFront domain name for production frontend."
  value       = data.aws_cloudfront_distribution.prod.domain_name
}

output "prod_acm_certificate_arn" {
  description = "ACM certificate ARN attached to production CloudFront distribution."
  value       = aws_acm_certificate_validation.prod_frontend[0].certificate_arn
}

module "resource_tags" {
  source = "../terraform/modules/resource_tags"
}
