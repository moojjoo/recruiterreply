variable "app_name" {
  type = string
}

variable "environments" {
  type = set(string)
}

variable "tags" {
  type    = map(string)
  default = {}
}

variable "retain_test_key" {
  description = "Retain the existing Test key and alias independently of session table management."
  type        = bool
  default     = false
  nullable    = false
}
