variable "domain_names" {
  type        = list(string)
  description = "First entry is the primary name, the rest become SANs (e.g. [example.com, download.example.com])."
  validation {
    condition     = length(var.domain_names) > 0 && length(distinct(var.domain_names)) == length(var.domain_names)
    error_message = "domain_names must be a non-empty list of distinct names."
  }
}

variable "zone_id" {
  type        = string
  description = "Cloudflare zone ID that holds the validation records."
}

variable "validation_timeout" {
  type        = string
  default     = "45m"
  description = "How long apply waits for ACM to see the validation records."
}
