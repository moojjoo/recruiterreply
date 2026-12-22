variable "create_buckets" {
  type = bool
}

variable "frontend_bucket_names" {
  type = map(string)
}

variable "aws_account_id" {
  type = string
}

variable "cloudfront_aliases" {
  description = "Domain aliases per environment."
  type        = map(string)
  default = {
    dev  = "dev.recruiterreply.com"
    test = "test.recruiterreply.com"
    prod = "recruiterreply.com"
  }
}

variable "cloudfront_acm_certificate_arns" {
  description = "us-east-1 ACM certificate ARN per environment."
  type        = map(string)
  default = {
    dev  = "arn:aws:acm:us-east-1:178522450316:certificate/61c56203-0248-43d7-a408-7c1a3fa6ee3c"
    test = "arn:aws:acm:us-east-1:178522450316:certificate/61c56203-0248-43d7-a408-7c1a3fa6ee3c"
    prod = "arn:aws:acm:us-east-1:178522450316:certificate/0c6632df-cbfc-4563-8627-b50626642d02"
  }
}

variable "prod_www_alias" {
  description = "Production www hostname redirected by the production CloudFront distribution to the apex domain."
  type        = string
  default     = "www.recruiterreply.com"
}

variable "cloudfront_web_acl_ids" {
  description = "Optional WAFv2 WebACL ARN per environment."
  type        = map(string)
  default = {
    dev = "arn:aws:wafv2:us-east-1:178522450316:global/webacl/CreatedByCloudFront-02104336/6a7170c0-d51c-439e-97d7-31523ad776de"
  }
}

# Existing distribution IDs are explicit so bucket policies remain independent
# of unrelated CloudFront distribution configuration updates.
variable "existing_cloudfront_distribution_ids" {
  description = "IDs of existing distributions. Verify against Terraform state before modifying."
  type        = map(string)
  default     = {}
}

variable "enable_private_edge_associations" {
  description = "Associate reviewed versioned Lambda@Edge gates with disabled Dev/Test distributions. Never enables a distribution."
  type        = bool
  default     = false
}

variable "private_edge_association_environments" {
  description = "Dev/Test distributions that receive reviewed Lambda@Edge associations."
  type        = set(string)
  default     = []

  validation {
    condition     = alltrue([for env in var.private_edge_association_environments : contains(["dev", "test"], env)])
    error_message = "Private edge associations may target only dev and/or test."
  }
}

variable "private_edge_function_arns" {
  description = "Numbered Lambda@Edge version ARNs keyed by dev and test."
  type        = map(string)
  default     = {}
}

variable "enable_private_dev_distribution" {
  description = "Explicitly enable Dev only after its private authentication gateway is attached."
  type        = bool
  default     = false
}

variable "enable_private_test_distribution" {
  description = "Explicitly enable Test only after its private authentication gateway is attached."
  type        = bool
  default     = false
}

variable "enable_private_test_api_routing" {
  description = "Route Test /api/* through its authenticated CloudFront distribution."
  type        = bool
  default     = false
}

variable "enable_private_dev_api_routing" {
  description = "Route Dev /api/* through its authenticated CloudFront distribution."
  type        = bool
  default     = false
}

variable "test_api_origin_domain_name" {
  description = "TLS origin for the Test API behavior."
  type        = string
  default     = "api-test.recruiterreply.com"
}

variable "dev_api_origin_domain_name" {
  description = "TLS origin for the Dev API behavior."
  type        = string
  default     = "api-dev.recruiterreply.com"
}

# RR-939: pin the reviewed viewer configuration managed outside this module.
variable "prod_viewer_certificate_arn" {
  description = "Reviewed ACM certificate ARN required when managing Production."
  type        = string
  default     = null

  validation {
    condition     = var.prod_viewer_certificate_arn == null || can(regex("^arn:aws:acm:us-east-1:[0-9]{12}:certificate/[0-9a-f-]{36}$", var.prod_viewer_certificate_arn))
    error_message = "prod_viewer_certificate_arn must be an ACM certificate ARN in us-east-1."
  }
}

variable "prod_viewer_request_function_arn" {
  description = "CloudFront Function ARN for Production viewer requests; null uses the module-managed SPA router."
  type        = string
  default     = null

  validation {
    condition     = var.prod_viewer_request_function_arn == null || can(regex("^arn:aws:cloudfront::[0-9]{12}:function/[A-Za-z0-9_-]+$", var.prod_viewer_request_function_arn))
    error_message = "prod_viewer_request_function_arn must be a CloudFront Function ARN."
  }
}

variable "private_distribution_tags" {
  description = "Legacy defaults retained only on Dev and Test distributions."
  type        = map(string)
  nullable    = false
}
