variable "zone_id" {
  type        = string
  description = "Cloudflare zone ID of domain_name (dashboard > domain > Overview > API)."
  validation {
    condition     = can(regex("^[0-9a-f]{32}$", var.zone_id))
    error_message = "zone_id must be the 32-character hexadecimal Cloudflare zone ID."
  }
}

variable "domain_name" {
  type        = string
  description = "Apex domain of the zone, e.g. example.com."
}

variable "records" {
  type = map(object({
    name    = string
    type    = string
    content = string
    ttl     = optional(number, 300)
  }))
  description = "Plain records keyed by a static name, e.g. { api = { name = \"api.example.com\", type = \"A\", content = \"203.0.113.10\" } }."
  validation {
    condition     = alltrue([for r in values(var.records) : contains(["A", "AAAA", "CNAME", "TXT"], r.type)])
    error_message = "Supported record types: A, AAAA, CNAME, TXT."
  }
}

variable "caa_issuers" {
  type = list(object({
    tag   = string
    value = string
  }))
  default = [
    { tag = "issue", value = "amazon.com" },
    { tag = "issue", value = "amazontrust.com" },
    { tag = "issue", value = "letsencrypt.org" },
    { tag = "issuewild", value = ";" },
  ]
}
