variable "name" {
  type        = string
  description = "Name prefix of the environment, e.g. files-io-dev."
}

variable "account_id" {
  type = string
}

variable "region" {
  type = string
}

variable "partition" {
  type    = string
  default = "aws"
}

variable "github_repository" {
  type        = string
  description = "owner/repo allowed to assume the roles (case-sensitive as in the sub claim)."
  validation {
    condition     = can(regex("^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", var.github_repository))
    error_message = "github_repository must look like owner/repo."
  }
}

variable "github_branch" {
  type        = string
  default     = "master"
  description = "Default branch whose workflows may build images and plan."
}

variable "app_environment" {
  type        = string
  default     = "dev"
  description = "GitHub environment used by the application deploy jobs (configure required reviewers)."
}

variable "infra_environment" {
  type        = string
  default     = "dev-infrastructure"
  description = "GitHub environment used by terraform apply (configure required reviewers)."
}

variable "create_oidc_provider" {
  type        = bool
  default     = true
  description = "False when the account already has the token.actions.githubusercontent.com provider."
}

variable "existing_oidc_provider_arn" {
  type    = string
  default = null
}

variable "state_bucket_arn" {
  type = string
}

variable "state_key_prefix" {
  type        = string
  default     = "dev/"
  description = "State object prefix of this environment (covers terraform.tfstate and .tflock)."
}

variable "bucket_prefix" {
  type        = string
  description = "Prefix of the environment's S3 buckets, e.g. files-io-dev-."
}

variable "ecr_repository_arn" {
  type = string
}

variable "instance_arn" {
  type = string
}

variable "frontend_bucket_arn" {
  type = string
}

variable "frontend_distribution_arn" {
  type = string
}

variable "github_owner_id" {
  type        = number
  default     = null
  description = "Numeric GitHub owner ID (api.github.com/repos/OWNER/REPO -> owner.id). Set together with github_repository_id when the repository's OIDC sub claim contains IDs."
}

variable "github_repository_id" {
  type        = number
  default     = null
  description = "Numeric GitHub repository ID (api.github.com/repos/OWNER/REPO -> id)."
}
