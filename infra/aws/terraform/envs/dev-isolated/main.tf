locals {
  create = var.foundation == null ? 0 : 1
}

resource "aws_vpc" "dev" {
  count                = local.create
  cidr_block           = var.foundation.vpc_cidr
  enable_dns_support   = true
  enable_dns_hostnames = true

  tags = { Name = "recruiterreply-dev-isolated" }
}

resource "aws_subnet" "dev" {
  count                   = local.create
  vpc_id                  = aws_vpc.dev[0].id
  cidr_block              = cidrsubnet(var.foundation.vpc_cidr, 2, 0)
  map_public_ip_on_launch = false

  tags = { Name = "recruiterreply-dev-isolated-private" }
}

# No Internet gateway, endpoint, peering or route to the shared stack in this slice.
resource "aws_security_group" "dev" {
  count       = local.create
  name        = "recruiterreply-dev-isolated-deny-all"
  description = "Disconnected Dev review foundation; no inbound or outbound rules"
  vpc_id      = aws_vpc.dev[0].id
  ingress     = []
  egress      = []
}

# Deliberately no instance profile, key, user_data or delivery wiring.
resource "aws_instance" "dev" {
  count                                = local.create
  ami                                  = var.foundation.ami_id
  instance_type                        = var.foundation.instance_type
  subnet_id                            = aws_subnet.dev[0].id
  vpc_security_group_ids               = [aws_security_group.dev[0].id]
  associate_public_ip_address          = false
  disable_api_termination              = true
  instance_initiated_shutdown_behavior = "stop"

  credit_specification {
    cpu_credits = "standard"
  }

  metadata_options {
    http_endpoint               = "enabled"
    http_tokens                 = "required"
    http_put_response_hop_limit = 1
  }

  root_block_device {
    encrypted             = true
    volume_type           = "gp3"
    volume_size           = 10
    delete_on_termination = true
  }

  tags = { Name = "recruiterreply-dev-isolated" }
}

# Keep the eventual Dev database disk independent of instance termination.
# Bootstrap, mounting, PostgreSQL and its Dev-only roles are not in this slice.
resource "aws_ebs_volume" "dev_data" {
  count             = local.create
  availability_zone = aws_instance.dev[0].availability_zone
  encrypted         = true
  size              = 20
  type              = "gp3"

  lifecycle {
    prevent_destroy = true
  }

  tags = { Name = "recruiterreply-dev-isolated-data" }
}

resource "aws_volume_attachment" "dev_data" {
  count       = local.create
  device_name = "/dev/sdf"
  instance_id = aws_instance.dev[0].id
  volume_id   = aws_ebs_volume.dev_data[0].id
}
