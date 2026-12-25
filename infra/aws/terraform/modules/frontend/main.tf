terraform {
  required_providers {
    aws = {
      source                = "hashicorp/aws"
      configuration_aliases = [aws.distribution]
    }
  }
}

data "aws_region" "current" {}

data "aws_default_tags" "distribution" {
  provider = aws.distribution
}

locals {
  buckets = var.create_buckets ? var.frontend_bucket_names : {}

  # RR-939: derive per-environment values from the input map, not from
  # aws_s3_bucket.this. Keying counts, for_each and data sources off the
  # resource collection made every read wait for unrelated bucket changes
  # (a pending Test deletion deferred the Route 53 zone lookup and forced
  # certificate validation replacements) and pulled orphaned instances into
  # targeted plans. The values are identical to the bucket attributes.
  origin_bucket_domains = {
    for key, name in local.buckets :
    key => "${name}.s3.${data.aws_region.current.region}.amazonaws.com"
  }

  origin_bucket_arns = {
    for key, name in local.buckets :
    key => "arn:aws:s3:::${name}"
  }

  # prod's distribution predates the CachePolicyId API and still uses legacy ForwardedValues.
  # Production values match the live distribution (RR-939 reconciliation).
  cloudfront_config = {
    dev = {
      allowed_methods       = ["HEAD", "GET"]
      use_forwarded_values  = false
      comment               = "dev frontend recruiterreply.com"
      error_caching_min_ttl = 10
    }
    test = {
      allowed_methods       = ["HEAD", "GET"]
      use_forwarded_values  = false
      comment               = "test frontend recruiterreply.com"
      error_caching_min_ttl = 10
    }
    prod = {
      allowed_methods       = ["HEAD", "GET", "OPTIONS"]
      use_forwarded_values  = true
      comment               = "recruiterreply production frontend"
      error_caching_min_ttl = 60
    }
  }

  # Production keeps the origin ID and origin access control identity it was
  # created with; renaming either would rewrite the live distribution.
  origin_ids = {
    for key, name in local.buckets :
    key => key == "prod" ? "prod-frontend-s3-origin" : "${name}-origin"
  }

  origin_access_controls = {
    for key, name in local.buckets :
    key => key == "prod" ? {
      name        = "recruiterreply-prod-oac"
      description = "OAC for recruiterreply production frontend bucket"
      } : {
      name        = "oac-${name}"
      description = "OAC for ${name}"
    }
  }

  manages_prod = contains(keys(local.buckets), "prod")
}

resource "aws_s3_bucket" "this" {
  for_each = local.buckets

  bucket = each.value

  tags = merge({
    Name        = each.value
    BucketLabel = each.key
  }, module.resource_tags.by_environment[each.key])
}

resource "aws_s3_bucket_ownership_controls" "this" {
  for_each = aws_s3_bucket.this

  bucket = each.value.id

  rule {
    object_ownership = "BucketOwnerEnforced"
  }
}

resource "aws_s3_bucket_public_access_block" "this" {
  for_each = aws_s3_bucket.this

  bucket                  = each.value.id
  block_public_acls       = true
  block_public_policy     = true
  ignore_public_acls      = true
  restrict_public_buckets = true
}

resource "aws_s3_bucket_versioning" "this" {
  for_each = aws_s3_bucket.this

  bucket = each.value.id

  versioning_configuration {
    status = "Enabled"
  }
}

resource "aws_s3_bucket_server_side_encryption_configuration" "this" {
  for_each = aws_s3_bucket.this

  bucket = each.value.id

  rule {
    apply_server_side_encryption_by_default {
      sse_algorithm = "AES256"
    }
  }
}

resource "aws_cloudfront_origin_access_control" "this" {
  for_each = local.origin_access_controls

  name                              = each.value.name
  description                       = each.value.description
  signing_protocol                  = "sigv4"
  signing_behavior                  = "always"
  origin_access_control_origin_type = "s3"
}

# Production www support requires a certificate that covers both hostnames.
# Applying this remains a separately approved production infrastructure action.
data "aws_route53_zone" "prod" {
  count        = local.manages_prod ? 1 : 0
  name         = "recruiterreply.com."
  private_zone = false
}

resource "aws_acm_certificate" "prod_frontend" {
  tags  = module.resource_tags.by_environment["prod"]
  count = local.manages_prod ? 1 : 0

  domain_name               = var.cloudfront_aliases["prod"]
  subject_alternative_names = [var.prod_www_alias]
  validation_method         = "DNS"

  lifecycle {
    create_before_destroy = true
  }
}

resource "aws_route53_record" "prod_frontend_cert_validation" {
  for_each = local.manages_prod ? {
    for option in aws_acm_certificate.prod_frontend[0].domain_validation_options : option.domain_name => {
      name   = option.resource_record_name
      record = option.resource_record_value
      type   = option.resource_record_type
    }
  } : {}

  allow_overwrite = true
  zone_id         = data.aws_route53_zone.prod[0].zone_id
  name            = each.value.name
  type            = each.value.type
  ttl             = 60
  records         = [each.value.record]
}

resource "aws_acm_certificate_validation" "prod_frontend" {
  count = local.manages_prod ? 1 : 0

  certificate_arn         = aws_acm_certificate.prod_frontend[0].arn
  validation_record_fqdns = [for record in aws_route53_record.prod_frontend_cert_validation : record.fqdn]
}

# Route known SPA paths before S3 is queried and leave unknown paths to the
# origin error mapping so they become real 404 responses instead of soft 404s.
resource "aws_cloudfront_function" "spa_router" {
  tags     = module.resource_tags.by_environment[each.key]
  for_each = local.buckets
  name     = "recruiterreply-${each.key}-spa-router"
  runtime  = "cloudfront-js-2.0"
  comment  = "Route known ${each.key} SPA paths and legacy SEO redirects"
  publish  = true
  code     = <<-JS
    function handler(event) {
      var request = event.request;
      var uri = request.uri;

      var redirects = {
        '/seo-recruiter-replies.html': '/guides/how-to-reply-to-a-recruiter',
        '/seo-job-offer-comparison.html': '/guides/compare-job-offers',
        '/seo-salary-negotiation.html': '/guides/salary-negotiation-email'
      };

      var host = request.headers.host && request.headers.host.value;
      if (host === '${var.prod_www_alias}') {
        return {
          statusCode: 301,
          statusDescription: 'Moved Permanently',
          headers: { location: { value: 'https://${var.cloudfront_aliases["prod"]}' + uri } }
        };
      }

      if (redirects[uri]) {
        return {
          statusCode: 301,
          statusDescription: 'Moved Permanently',
          headers: { location: { value: 'https://recruiterreply.com' + redirects[uri] } }
        };
      }

      var prerendered = [
        '/pricing', '/policy', '/terms', '/cookies', '/login', '/register',
        '/forgot-password', '/reset-password', '/404',
        '/guides/how-to-reply-to-a-recruiter', '/guides/compare-job-offers',
        '/guides/salary-negotiation-email'
      ];
      if (prerendered.indexOf(uri) !== -1) {
        request.uri = uri + '/index.html';
        return request;
      }

      var appRoutes = [
        '/dashboard', '/analyze', '/reply', '/compare', '/profile',
        '/opportunities', '/career-profile', '/recruiter-inbox',
        '/gmail/connected', '/auth/google/callback'
      ];
      if (appRoutes.indexOf(uri) !== -1) request.uri = '/index.html';
      return request;
    }
  JS
}

# Viewer-response function adds noindex to normal Dev/Test responses.
# CloudFront viewer-response functions do not run on every error response.
# Dev/Test use the CloudFront Free plan, which does not support custom response
# headers policies. Keep robots.txt restrictive and verify live responses.
resource "aws_cloudfront_function" "noindex" {
  tags     = module.resource_tags.by_environment[each.key]
  for_each = { for key, name in local.buckets : key => name if contains(["dev", "test"], key) }
  name     = "recruiterreply-${each.key}-noindex"
  runtime  = "cloudfront-js-2.0"
  comment  = "Prevent indexing of ${each.key} environment"
  publish  = true
  code     = <<-JS
    function handler(event) {
      var response = event.response;
      response.headers['x-robots-tag'] = {value: 'noindex, nofollow'};
      return response;
    }
  JS
}

# Production readiness #653: recruiterreply.com served no HSTS, nosniff,
# framing or referrer headers. Applied to the public Production site only;
# private Dev/Test responses keep their edge-function headers.
resource "aws_cloudfront_response_headers_policy" "prod_security" {
  count   = local.manages_prod ? 1 : 0
  name    = "recruiterreply-prod-security-headers"
  comment = "Security headers for the public Production site"

  security_headers_config {
    strict_transport_security {
      access_control_max_age_sec = 31536000
      # Subdomains are not forced to HTTPS here; api.* already redirects.
      include_subdomains = false
      preload            = false
      override           = true
    }
    content_type_options {
      override = true
    }
    frame_options {
      frame_option = "DENY"
      override     = true
    }
    referrer_policy {
      referrer_policy = "strict-origin-when-cross-origin"
      override        = true
    }
  }
}

resource "aws_cloudfront_distribution" "this" {
  provider = aws.distribution
  for_each = local.buckets
  tags     = merge(each.key == "prod" ? {} : var.private_distribution_tags, module.resource_tags.by_environment[each.key])

  lifecycle {
    precondition {
      condition     = try(length(data.aws_default_tags.distribution.tags), 0) == 0
      error_message = "Remove inherited AWS provider tags before planning the explicitly tagged distributions."
    }
    precondition {
      condition     = each.key != "prod" || var.prod_viewer_certificate_arn != null
      error_message = "Supply the reviewed Production viewer certificate through the private audit inputs."
    }
  }

  comment = local.cloudfront_config[each.key].comment
  # Emergency lockdown #356: nonproduction distributions stay disabled until the
  # reviewed edge authentication gate is deployed and validated.
  enabled = (
    each.key == "prod" ||
    (
      each.key == "dev" &&
      var.enable_private_dev_distribution &&
      var.enable_private_edge_associations &&
      contains(var.private_edge_association_environments, each.key)
    ) ||
    (
      each.key == "test" &&
      var.enable_private_test_distribution &&
      var.enable_private_edge_associations &&
      contains(var.private_edge_association_environments, each.key)
    )
  )
  is_ipv6_enabled     = true
  default_root_object = "index.html"
  price_class         = "PriceClass_All"
  http_version        = "http2"
  aliases             = each.key == "prod" ? [var.cloudfront_aliases[each.key], var.prod_www_alias] : [var.cloudfront_aliases[each.key]]
  web_acl_id          = lookup(var.cloudfront_web_acl_ids, each.key, null)

  origin {
    domain_name              = local.origin_bucket_domains[each.key]
    origin_id                = local.origin_ids[each.key]
    origin_access_control_id = aws_cloudfront_origin_access_control.this[each.key].id
  }

  dynamic "origin" {
    for_each = (
      (each.key == "dev" && var.enable_private_dev_api_routing) ||
      (each.key == "test" && var.enable_private_test_api_routing)
    ) ? [1] : []
    content {
      domain_name = each.key == "dev" ? var.dev_api_origin_domain_name : var.test_api_origin_domain_name
      origin_id   = "${each.key}-api-origin"

      custom_origin_config {
        http_port                = 80
        https_port               = 443
        origin_protocol_policy   = "https-only"
        origin_ssl_protocols     = ["TLSv1.2"]
        origin_read_timeout      = 60
        origin_keepalive_timeout = 5
      }
    }
  }

  dynamic "ordered_cache_behavior" {
    for_each = (
      (each.key == "dev" && var.enable_private_dev_api_routing) ||
      (each.key == "test" && var.enable_private_test_api_routing)
    ) ? [1] : []
    content {
      path_pattern           = "/api/*"
      target_origin_id       = "${each.key}-api-origin"
      viewer_protocol_policy = "redirect-to-https"
      allowed_methods        = ["DELETE", "GET", "HEAD", "OPTIONS", "PATCH", "POST", "PUT"]
      cached_methods         = ["GET", "HEAD"]
      compress               = true
      cache_policy_id        = "4135ea2d-6df8-44a3-9df3-4b5a84be39ad"
      # Use the API origin's Host for TLS and nginx virtual-host routing while
      # forwarding viewer Authorization, signed origin headers and query data.
      origin_request_policy_id = "b689b0a8-53d0-40ab-baf2-68738e2966ac"

      lambda_function_association {
        event_type   = "viewer-request"
        lambda_arn   = lookup(var.private_edge_function_arns, each.key, "")
        include_body = false
      }

      lambda_function_association {
        event_type   = "origin-request"
        lambda_arn   = lookup(var.private_edge_function_arns, each.key, "")
        include_body = false
      }

      lambda_function_association {
        event_type   = "origin-response"
        lambda_arn   = lookup(var.private_edge_function_arns, each.key, "")
        include_body = false
      }
    }
  }

  default_cache_behavior {
    target_origin_id       = local.origin_ids[each.key]
    viewer_protocol_policy = "redirect-to-https"
    allowed_methods        = local.cloudfront_config[each.key].allowed_methods
    cached_methods         = ["HEAD", "GET"]
    compress               = true
    dynamic "function_association" {
      for_each = !(var.enable_private_edge_associations && contains(var.private_edge_association_environments, each.key)) ? [1] : []
      content {
        event_type = "viewer-request"
        # Production keeps its live router until the duplicate is retired (RR-939).
        function_arn = each.key == "prod" && var.prod_viewer_request_function_arn != null ? var.prod_viewer_request_function_arn : aws_cloudfront_function.spa_router[each.key].arn
      }
    }
    dynamic "function_association" {
      for_each = contains(["dev", "test"], each.key) && !(var.enable_private_edge_associations && contains(var.private_edge_association_environments, each.key)) ? [1] : []
      content {
        event_type   = "viewer-response"
        function_arn = aws_cloudfront_function.noindex[each.key].arn
      }
    }

    dynamic "lambda_function_association" {
      for_each = contains(var.private_edge_association_environments, each.key) && var.enable_private_edge_associations ? {
        viewer-request  = var.private_edge_function_arns[each.key]
        origin-response = var.private_edge_function_arns[each.key]
      } : {}
      content {
        event_type   = lambda_function_association.key
        lambda_arn   = lambda_function_association.value
        include_body = false
      }
    }
    cache_policy_id            = local.cloudfront_config[each.key].use_forwarded_values ? null : "658327ea-f89d-4fab-a63d-7e88639e58f6"
    response_headers_policy_id = each.key == "prod" ? aws_cloudfront_response_headers_policy.prod_security[0].id : null

    dynamic "forwarded_values" {
      for_each = local.cloudfront_config[each.key].use_forwarded_values ? [1] : []
      content {
        query_string = false
        cookies {
          forward = "none"
        }
      }
    }
  }

  dynamic "custom_error_response" {
    for_each = toset([403, 404])
    content {
      error_code            = custom_error_response.value
      response_code         = 404
      response_page_path    = "/404/index.html"
      error_caching_min_ttl = local.cloudfront_config[each.key].error_caching_min_ttl
    }
  }

  restrictions {
    geo_restriction {
      restriction_type = "none"
    }
  }

  viewer_certificate {
    acm_certificate_arn      = each.key == "prod" ? var.prod_viewer_certificate_arn : var.cloudfront_acm_certificate_arns[each.key]
    ssl_support_method       = "sni-only"
    minimum_protocol_version = "TLSv1.2_2021"
  }
}

resource "aws_route53_record" "prod_www" {
  for_each = local.manages_prod ? toset(["A", "AAAA"]) : toset([])

  zone_id = data.aws_route53_zone.prod[0].zone_id
  name    = var.prod_www_alias
  type    = each.value

  alias {
    name                   = aws_cloudfront_distribution.this["prod"].domain_name
    zone_id                = aws_cloudfront_distribution.this["prod"].hosted_zone_id
    evaluate_target_health = false
  }
}

data "aws_iam_policy_document" "cloudfront_read" {
  for_each = local.buckets

  statement {
    # Production matches its live policy statement (RR-939); StringEquals on
    # the exact distribution ARN is at least as strict as ArnLike.
    sid       = each.key == "prod" ? "AllowCloudFrontServicePrincipalReadOnly" : "AllowCloudFrontServicePrincipal"
    effect    = "Allow"
    actions   = ["s3:GetObject"]
    resources = ["${local.origin_bucket_arns[each.key]}/*"]

    principals {
      type        = "Service"
      identifiers = ["cloudfront.amazonaws.com"]
    }

    condition {
      test     = each.key == "prod" ? "StringEquals" : "ArnLike"
      variable = "AWS:SourceArn"
      # Use the existing ID to avoid a deferred policy read whenever the
      # distribution is updated in place for unrelated cache/header changes.
      values = ["arn:aws:cloudfront::${var.aws_account_id}:distribution/${var.existing_cloudfront_distribution_ids[each.key]}"]
    }
  }
}

resource "aws_s3_bucket_policy" "this" {
  for_each = local.buckets

  bucket = aws_s3_bucket.this[each.key].id
  policy = data.aws_iam_policy_document.cloudfront_read[each.key].json
}

check "private_test_api_prerequisites" {
  assert {
    condition = !var.enable_private_test_api_routing || (
      var.enable_private_test_distribution &&
      var.enable_private_edge_associations &&
      contains(var.private_edge_association_environments, "test") &&
      can(regex("^arn:aws:lambda:us-east-1:[0-9]{12}:function:", lookup(var.private_edge_function_arns, "test", "")))
    )
    error_message = "Test API routing requires the explicitly enabled Test distribution and its reviewed private edge function association."
  }
}

check "private_dev_api_prerequisites" {
  assert {
    condition = !var.enable_private_dev_api_routing || (
      var.enable_private_dev_distribution &&
      var.enable_private_edge_associations &&
      contains(var.private_edge_association_environments, "dev") &&
      can(regex("^arn:aws:lambda:us-east-1:[0-9]{12}:function:", lookup(var.private_edge_function_arns, "dev", "")))
    )
    error_message = "Dev API routing requires the explicitly enabled Dev distribution and its reviewed private edge function association."
  }
}

module "resource_tags" {
  source = "../resource_tags"
}
