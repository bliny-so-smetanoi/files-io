variable "name" {
  type = string
}

variable "region" {
  type = string
}

variable "partition" {
  type    = string
  default = "aws"
}

variable "log_group_name" {
  type    = string
  default = "/files-io/dev/api"
}

variable "log_retention_days" {
  type    = number
  default = 7
}

variable "alert_email" {
  type = string
  validation {
    condition     = can(regex("^[^@\\s]+@[^@\\s]+\\.[^@\\s]+$", var.alert_email))
    error_message = "alert_email must be an email address."
  }
}

variable "instance_id" {
  type        = string
  default     = null
  description = "EC2 instance to alarm on (required when enable_instance_alarms = true)."
}

variable "cpu_threshold" {
  type    = number
  default = 80
}

variable "error_threshold" {
  type    = number
  default = 10
}

variable "enable_instance_alarms" {
  type        = bool
  default     = true
  description = "Static switch for EC2 alarms (count cannot depend on the instance ID known only after apply)."
}
