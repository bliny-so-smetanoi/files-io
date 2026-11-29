variable "name" {
  type = string
}
variable "limit_usd" {
  type    = number
  default = 25
}
variable "alert_emails" {
  type = list(string)
}
variable "project_tag" {
  type        = string
  default     = null
  description = "When set, only costs tagged Project=<value> count. Requires activating the Project cost allocation tag in Billing first; otherwise leave null (whole account)."
}
