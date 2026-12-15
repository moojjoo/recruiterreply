variable "app_name" {
  type    = string
  default = "recruiterreply"
}

variable "environments" {
  description = "Environment name to CloudWatch retention days."
  type        = map(number)
  default     = { dev = 7, test = 14, prod = 30 }
}

variable "tags" {
  type    = map(string)
  default = {}
}

variable "alert_topic_arn" {
  description = "Optional existing SNS topic for backend alarms. Takes precedence over alert_email."
  type        = string
  default     = null
}

variable "alert_email" {
  description = "Optional email for a module-owned SNS alert topic. The recipient must confirm the subscription email. Pass at apply time; do not commit it."
  type        = string
  default     = null
}

variable "log_delivery_environments" {
  description = "Environments that alarm when their backend log group stops receiving events."
  type        = list(string)
  default     = ["prod"]
}

variable "log_delivery_missing_hours" {
  description = "Consecutive hours without backend log events before the log delivery alarm fires."
  type        = number
  default     = 3

  validation {
    condition     = var.log_delivery_missing_hours >= 1 && var.log_delivery_missing_hours <= 24
    error_message = "log_delivery_missing_hours must be between 1 and 24."
  }
}
