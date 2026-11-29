variable "name" {
  type        = string
  description = "Name prefix, e.g. files-io-dev."
}

variable "partition" {
  type    = string
  default = "aws"
}

variable "files_bucket_arn" {
  type = string
}

variable "files_key_prefix" {
  type        = string
  default     = "files/"
  description = "Object key prefix used by the API (FilesIo SecureTokens.ObjectKeyForShareToken)."
}

variable "signing_key_secret_arn" {
  type        = string
  description = "Secrets Manager secret holding the CloudFront private key PEM."
}

variable "config_parameter_path_arn" {
  type        = string
  description = "ARN of the SSM parameter path with non-secret API configuration (without trailing slash)."
}

variable "log_group_arn" {
  type = string
}

variable "ecr_repository_arn" {
  type = string
}
