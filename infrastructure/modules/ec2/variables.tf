variable "name" {
  type = string
}

variable "vpc_id" {
  type = string
}

variable "subnet_id" {
  type = string
}

variable "instance_profile_name" {
  type = string
}

variable "instance_type" {
  type    = string
  default = "t4g.small"
  validation {
    condition     = can(regex("^(t4g|c7g|m7g|c8g|m8g)\\.", var.instance_type))
    error_message = "Use an ARM64 (Graviton) instance type: the AMI and container image are arm64."
  }
}

variable "volume_size" {
  type    = number
  default = 20
  validation {
    condition     = var.volume_size >= 8 && var.volume_size <= 100
    error_message = "volume_size must be between 8 and 100 GiB."
  }
}

variable "cpu_credits" {
  type    = string
  default = "standard"
  validation {
    condition     = contains(["standard", "unlimited"], var.cpu_credits)
    error_message = "cpu_credits must be standard or unlimited."
  }
}

variable "termination_protection" {
  type        = bool
  default     = false
  description = "Enable to protect the SQLite database on the root volume from accidental termination."
}
