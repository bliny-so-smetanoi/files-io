# No secret values are output. The signing key secret ARN is only an identifier.

output "frontend_url" {
  value = local.frontend_origin
}

output "api_url" {
  value = "https://${local.api_domain}"
}

output "download_url" {
  value = "https://${local.download_domain}"
}

output "instance_id" {
  value = module.ec2.instance_id
}

output "api_public_ip" {
  value = module.ec2.public_ip
}

output "ecr_repository_url" {
  value = module.ecr.repository_url
}

output "frontend_bucket_name" {
  value = module.storage.frontend_bucket_id
}

output "files_bucket_name" {
  value = module.storage.files_bucket_id
}

output "frontend_distribution_id" {
  value = module.cloudfront.frontend_distribution_id
}

output "download_distribution_id" {
  value = module.cloudfront.download_distribution_id
}

output "download_key_id" {
  value = module.cloudfront.download_key_id
}

output "secret_arn" {
  value       = aws_secretsmanager_secret.cloudfront_key.arn
  description = "Upload the private key with deploy/scripts/upload-signing-key.sh after the first apply."
}

output "api_config_parameter_path" {
  value = local.config_parameter_path
}

output "log_group_name" {
  value = module.monitoring.log_group_name
}

output "github_role_arns" {
  value = {
    plan     = module.cicd.plan_role_arn
    infra    = module.cicd.infra_role_arn
    backend  = module.cicd.backend_role_arn
    frontend = module.cicd.frontend_role_arn
  }
  description = "GitHub repository variables AWS_ROLE_ARN_PLAN / _INFRA / _BACKEND / _FRONTEND."
}

output "github_variables" {
  value = {
    AWS_ROLE_ARN_PLAN        = module.cicd.plan_role_arn
    AWS_ROLE_ARN_INFRA       = module.cicd.infra_role_arn
    AWS_ROLE_ARN_BACKEND     = module.cicd.backend_role_arn
    AWS_ROLE_ARN_FRONTEND    = module.cicd.frontend_role_arn
    ECR_REPOSITORY_URL       = module.ecr.repository_url
    API_INSTANCE_ID          = module.ec2.instance_id
    API_BASE_URL             = "https://${local.api_domain}"
    FRONTEND_BUCKET          = module.storage.frontend_bucket_id
    FRONTEND_DISTRIBUTION_ID = module.cloudfront.frontend_distribution_id
    MAX_FILE_SIZE_BYTES      = tostring(var.max_file_size_bytes)
  }
  description = "Copy into GitHub > Settings > Secrets and variables > Actions > Variables (none are secrets)."
}

output "frontend_runtime_config" {
  value = jsonencode({
    apiBaseUrl       = "https://${local.api_domain}"
    maxFileSizeBytes = var.max_file_size_bytes
  })
  description = "Content of config.json published with the frontend."
}

output "max_file_size_bytes" {
  value = var.max_file_size_bytes
}
