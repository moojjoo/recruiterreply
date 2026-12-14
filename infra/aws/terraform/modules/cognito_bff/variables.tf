variable "environment" {
  type = string

  validation {
    condition     = contains(["dev", "test"], var.environment)
    error_message = "The Cognito BFF module may only target dev or test."
  }
}

variable "user_pool_id" {
  description = "Existing Cognito user pool used by this environment."
  type        = string
}

variable "resource_identifier" {
  description = "Environment-specific Cognito resource-server identifier/audience."
  type        = string
}

variable "callback_urls" {
  type = list(string)

  validation {
    condition     = length(var.callback_urls) > 0 && alltrue([for url in var.callback_urls : startswith(url, "https://")])
    error_message = "Cognito BFF callback URLs must be HTTPS."
  }
}

variable "logout_urls" {
  type = list(string)

  validation {
    condition     = length(var.logout_urls) > 0 && alltrue([for url in var.logout_urls : startswith(url, "https://")])
    error_message = "Cognito BFF logout URLs must be HTTPS."
  }
}

variable "supported_identity_providers" {
  description = "Identity providers enabled on the BFF app client. Provider resources must already exist in the user pool."
  type        = list(string)
  # This module fronts application auth. The separate private environment
  # identity module deliberately remains native-Cognito-only.
  default = ["COGNITO", "Google"]

  validation {
    condition     = contains(var.supported_identity_providers, "COGNITO")
    error_message = "The BFF client must retain the native COGNITO identity provider."
  }
}

variable "passwordless_email_otp_enabled" {
  description = "Dev-only pilot (#737): let managed login offer choice-based sign-in (ALLOW_USER_AUTH) on the BFF client. Off by default; when off, the client's auth flows are not managed here."
  type        = bool
  default     = false

  validation {
    condition     = !var.passwordless_email_otp_enabled || var.environment == "dev"
    error_message = "The passwordless email code pilot is approved only for Dev."
  }
}

variable "enable_managed_login_branding" {
  description = "Create default managed-login branding for the interactive BFF client."
  type        = bool
  default     = false

  validation {
    condition     = !var.enable_managed_login_branding || var.environment == "dev"
    error_message = "Managed BFF login branding is approved only for Dev."
  }
}

variable "tags" {
  type    = map(string)
  default = {}
}
