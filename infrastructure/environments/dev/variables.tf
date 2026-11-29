variable "project_name" {
  type    = string
  default = "files-io"
  validation {
    condition     = can(regex("^[a-z0-9-]{3,20}$", var.project_name))
    error_message = "project_name: 3-20 lowercase letters, digits or hyphens (used in bucket and role names)."
  }
}

variable "environment" {
  type    = string
  default = "dev"
}

variable "region" {
  type    = string
  default = "eu-central-1"
}

variable "availability_zone" {
  type    = string
  default = "eu-central-1a"
}

# ------------------------------------------------------------------ DNS

variable "domain_name" {
  type        = string
  description = "Registered apex domain, e.g. example.com. Required: ACM, CloudFront aliases and Let's Encrypt need it."
  validation {
    condition     = can(regex("^([a-z0-9-]+\\.)+[a-z]{2,}$", var.domain_name))
    error_message = "domain_name must be a lowercase DNS name such as example.com."
  }
}

variable "cloudflare_zone_id" {
  type        = string
  description = "Cloudflare zone ID of domain_name (dashboard > domain > Overview > API). Not a secret. The API token comes from CLOUDFLARE_API_TOKEN."
  validation {
    condition     = can(regex("^[0-9a-f]{32}$", var.cloudflare_zone_id))
    error_message = "cloudflare_zone_id must be the 32-character hexadecimal Cloudflare zone ID."
  }
}

variable "frontend_subdomain" {
  type        = string
  default     = ""
  description = "Empty = frontend on the apex (example.com), as in TERRAFORM.md; or e.g. \"app\"."
}

variable "api_subdomain" {
  type    = string
  default = "api"
}

variable "download_subdomain" {
  type    = string
  default = "download"
}

# ------------------------------------------------------------------ compute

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
}

variable "cpu_credits" {
  type        = string
  default     = "standard"
  description = "standard avoids T4g surplus credit charges; unlimited allows sustained bursts at extra cost."
}

variable "termination_protection" {
  type    = bool
  default = false
}

# ------------------------------------------------------------------ application

variable "max_file_size_bytes" {
  type        = number
  default     = 41943040 # 40 MiB
  description = "Largest accepted upload. Sent to the API (Uploads__MaxFileSizeBytes) and to the frontend config.json."
  validation {
    condition     = var.max_file_size_bytes >= 1 && var.max_file_size_bytes <= 5368709120
    error_message = "max_file_size_bytes must be between 1 byte and 5 GiB."
  }
}

variable "file_expiration_days" {
  type    = number
  default = 1
}

variable "cloudfront_public_key_pem" {
  type        = string
  description = "PUBLIC key (PEM) for download URL signing. The private key goes to Secrets Manager out of band."
  validation {
    condition     = can(regex("-----BEGIN PUBLIC KEY-----", var.cloudfront_public_key_pem)) && !can(regex("PRIVATE KEY", var.cloudfront_public_key_pem))
    error_message = "Provide the PUBLIC key in PEM format. Never pass the private key to Terraform."
  }
}

variable "ecr_repository_name" {
  type    = string
  default = "files-io-api"
}

# ------------------------------------------------------------------ operations

variable "alert_email" {
  type        = string
  description = "Receives budget and alarm notifications (SNS subscription must be confirmed)."
}

variable "budget_limit_usd" {
  type    = number
  default = 25
}

variable "budget_project_tag_filter" {
  type        = bool
  default     = false
  description = "Count only Project=FilesIO costs. Activate the Project cost allocation tag in Billing first."
}

variable "log_retention_days" {
  type    = number
  default = 7
}

# ------------------------------------------------------------------ GitHub Actions

variable "github_repository" {
  type        = string
  description = "owner/repo of the GitHub repository allowed to plan and deploy."
}

variable "github_branch" {
  type    = string
  default = "master"
}

variable "github_owner_id" {
  type        = number
  default     = null
  description = "Numeric owner ID for OIDC sub claims with immutable IDs (repo:owner@ID/name@ID:...). Public: api.github.com/repos/OWNER/REPO -> owner.id."
}

variable "github_repository_id" {
  type        = number
  default     = null
  description = "Numeric repository ID for OIDC sub claims with immutable IDs. Public: api.github.com/repos/OWNER/REPO -> id."
  validation {
    condition     = (var.github_owner_id == null) == (var.github_repository_id == null)
    error_message = "Set both github_owner_id and github_repository_id, or neither."
  }
}

variable "github_app_environment" {
  type        = string
  default     = "dev"
  description = "GitHub environment of the backend/frontend deploy jobs."
}

variable "github_infra_environment" {
  type        = string
  default     = "dev-infrastructure"
  description = "GitHub environment of the terraform apply job."
}

variable "create_github_oidc_provider" {
  type        = bool
  default     = true
  description = "False if the account already has the token.actions.githubusercontent.com OIDC provider."
}

variable "existing_github_oidc_provider_arn" {
  type    = string
  default = null
}

variable "state_bucket_name" {
  type        = string
  description = "Remote state bucket from infrastructure/bootstrap (scopes the CI infra role)."
}

# ------------------------------------------------------------------ safety

variable "force_destroy" {
  type        = bool
  default     = false
  description = "Allow terraform destroy to delete non-empty buckets and ECR images."
}
