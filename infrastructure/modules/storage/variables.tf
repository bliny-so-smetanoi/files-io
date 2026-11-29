variable "project_name" {
  type = string
}

variable "environment" {
  type = string
}

variable "account_id" {
  type        = string
  description = "Suffix that makes bucket names globally unique."
}

variable "file_expiration_days" {
  type    = number
  default = 1
  validation {
    condition     = var.file_expiration_days >= 1
    error_message = "S3 lifecycle expiration is at least 1 day."
  }
}

variable "cors_allowed_origins" {
  type        = list(string)
  description = "Exact frontend origins allowed to PUT parts, e.g. [\"https://example.com\"]."
  validation {
    condition     = alltrue([for o in var.cors_allowed_origins : can(regex("^https?://[^/*]+$", o))])
    error_message = "Origins must be exact scheme://host[:port] values without wildcards or paths."
  }
}

variable "force_destroy" {
  type        = bool
  default     = false
  description = "Allow destroying non-empty buckets. Keep false outside throwaway environments."
}
