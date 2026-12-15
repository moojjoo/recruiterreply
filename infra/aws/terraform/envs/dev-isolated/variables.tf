variable "foundation" {
  description = "Unreviewed foundation input stays null. A reviewed plan can specify a private /24, a pinned x86_64 AMI, and an initial capacity candidate."
  type = object({
    vpc_cidr      = string
    ami_id        = string
    instance_type = string
    pilot         = optional(bool, false)
  })
  default = null

  validation {
    condition = var.foundation == null || try(!var.foundation.pilot || (
      var.foundation.instance_type == "t3.small" &&
      var.foundation.vpc_cidr == "10.240.8.0/24" &&
      var.foundation.ami_id == "ami-0a084a1652a5603a3"
    ), false)
    error_message = "Pilot mode requires the reviewed t3.small, network and Ubuntu AMI from pilot.tfvars."
  }

  validation {
    condition = var.foundation == null || try(
      can(regex("^(10\\.|172\\.(1[6-9]|2[0-9]|3[01])\\.|192\\.168\\.)", var.foundation.vpc_cidr)) &&
      endswith(var.foundation.vpc_cidr, "/24") &&
      cidrhost(var.foundation.vpc_cidr, 0) == trimsuffix(var.foundation.vpc_cidr, "/24") &&
      can(regex("^ami-[0-9a-f]{17}$", var.foundation.ami_id)) &&
      contains(["t3.small", "t3.medium"], var.foundation.instance_type),
      false
    )
    error_message = "Specify a canonical RFC1918 /24, a pinned AMI ID, and t3.small or t3.medium, or leave foundation null."
  }
}
