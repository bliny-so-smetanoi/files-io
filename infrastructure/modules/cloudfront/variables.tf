variable "name" {
  type = string
}

variable "frontend_domain" {
  type        = string
  description = "Alias of the frontend distribution, e.g. example.com."
}

variable "download_domain" {
  type        = string
  description = "Alias of the download distribution, e.g. download.example.com."
}

variable "api_domain" {
  type        = string
  description = "API host allowed in the frontend CSP connect-src."
}

variable "certificate_arn" {
  type        = string
  description = "Validated us-east-1 ACM certificate covering both aliases."
}

variable "price_class" {
  type    = string
  default = "PriceClass_100"
}

variable "frontend_bucket_id" {
  type = string
}

variable "frontend_bucket_arn" {
  type = string
}

variable "frontend_bucket_regional_domain_name" {
  type = string
}

variable "files_bucket_id" {
  type = string
}

variable "files_bucket_arn" {
  type = string
}

variable "files_bucket_regional_domain_name" {
  type = string
}

variable "download_public_key_pem" {
  type        = string
  description = "RSA 2048 public key (PEM) matching the private key stored in Secrets Manager."
  validation {
    condition     = can(regex("-----BEGIN PUBLIC KEY-----", var.download_public_key_pem)) && !can(regex("PRIVATE KEY", var.download_public_key_pem))
    error_message = "Provide the PUBLIC key in PEM format. Never pass the private key to Terraform."
  }
}

variable "file_lifetime_seconds" {
  type    = number
  default = 86400
}
