# Single ARM64 API host. No SSH: administration through SSM Session Manager.

terraform {
  required_providers {
    aws = {
      source = "hashicorp/aws"
    }
  }
}

# Latest Amazon Linux 2023 ARM64. The value changes with every AMI release; ignore_changes below
# prevents an unplanned instance replacement (which would also wipe the SQLite database on the root volume).
data "aws_ssm_parameter" "ami" {
  name = "/aws/service/ami-amazon-linux-latest/al2023-ami-kernel-default-arm64"
}

resource "aws_security_group" "api" {
  name        = "${var.name}-api"
  description = "FilesIO API: HTTPS and ACME HTTP-01 only"
  vpc_id      = var.vpc_id

  tags = { Name = "${var.name}-api" }
}

resource "aws_vpc_security_group_ingress_rule" "https" {
  security_group_id = aws_security_group.api.id
  description       = "HTTPS to Nginx"
  ip_protocol       = "tcp"
  from_port         = 443
  to_port           = 443
  cidr_ipv4         = "0.0.0.0/0"
}

resource "aws_vpc_security_group_ingress_rule" "http" {
  security_group_id = aws_security_group.api.id
  description       = "HTTP for Lets Encrypt HTTP-01 and redirect to HTTPS"
  ip_protocol       = "tcp"
  from_port         = 80
  to_port           = 80
  cidr_ipv4         = "0.0.0.0/0"
}

# Outbound HTTPS is needed for SSM, ECR, S3, Secrets Manager, CloudWatch, Let's Encrypt and dnf;
# HTTP for some package mirrors. DNS and NTP go to the VPC resolver / Amazon Time Sync (link-local).
resource "aws_vpc_security_group_egress_rule" "https" {
  security_group_id = aws_security_group.api.id
  ip_protocol       = "tcp"
  from_port         = 443
  to_port           = 443
  cidr_ipv4         = "0.0.0.0/0"
}

resource "aws_vpc_security_group_egress_rule" "http" {
  security_group_id = aws_security_group.api.id
  ip_protocol       = "tcp"
  from_port         = 80
  to_port           = 80
  cidr_ipv4         = "0.0.0.0/0"
}

resource "aws_instance" "api" {
  ami                         = data.aws_ssm_parameter.ami.insecure_value
  instance_type               = var.instance_type
  subnet_id                   = var.subnet_id
  vpc_security_group_ids      = [aws_security_group.api.id]
  iam_instance_profile        = var.instance_profile_name
  associate_public_ip_address = true
  user_data                   = file("${path.module}/user-data.sh")
  user_data_replace_on_change = false
  disable_api_termination     = var.termination_protection

  # Standard mode: no surplus CPU credit charges (T4g defaults to unlimited).
  credit_specification {
    cpu_credits = var.cpu_credits
  }

  root_block_device {
    volume_size           = var.volume_size
    volume_type           = "gp3"
    encrypted             = true
    delete_on_termination = true
    tags                  = { Name = "${var.name}-api-root" }
  }

  metadata_options {
    http_endpoint               = "enabled"
    http_tokens                 = "required" # IMDSv2 only
    http_put_response_hop_limit = 2          # containers reach IMDS through the Docker bridge
    instance_metadata_tags      = "disabled"
  }

  tags = { Name = "${var.name}-api" }

  lifecycle {
    ignore_changes = [ami, user_data]
  }
}

resource "aws_eip" "api" {
  domain = "vpc"
  tags   = { Name = "${var.name}-api" }
}

resource "aws_eip_association" "api" {
  instance_id   = aws_instance.api.id
  allocation_id = aws_eip.api.id
}
