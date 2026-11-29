data "aws_caller_identity" "current" {}
data "aws_partition" "current" {}

locals {
  name       = "${var.project_name}-${var.environment}"
  account_id = data.aws_caller_identity.current.account_id
  partition  = data.aws_partition.current.partition

  tags = {
    Project     = "FilesIO"
    Environment = var.environment
    ManagedBy   = "Terraform"
  }

  frontend_domain = var.frontend_subdomain == "" ? var.domain_name : "${var.frontend_subdomain}.${var.domain_name}"
  api_domain      = "${var.api_subdomain}.${var.domain_name}"
  download_domain = "${var.download_subdomain}.${var.domain_name}"
  frontend_origin = "https://${local.frontend_domain}"

  log_group_name        = "/${var.project_name}/${var.environment}/api"
  config_parameter_path = "/${var.project_name}/${var.environment}/api"
}

# ------------------------------------------------------------------ network & storage

module "network" {
  source            = "../../modules/network"
  name              = local.name
  availability_zone = var.availability_zone
}

module "storage" {
  source               = "../../modules/storage"
  project_name         = var.project_name
  environment          = var.environment
  account_id           = local.account_id
  file_expiration_days = var.file_expiration_days
  cors_allowed_origins = [local.frontend_origin]
  force_destroy        = var.force_destroy
}

module "ecr" {
  source          = "../../modules/ecr"
  repository_name = var.ecr_repository_name
  force_destroy   = var.force_destroy
}

# ------------------------------------------------------------------ secrets & configuration

# Metadata only: the private key value is uploaded out of band (deploy/scripts/upload-signing-key.sh),
# so it never appears in Terraform state or plans.
resource "aws_secretsmanager_secret" "cloudfront_key" {
  name                    = "${var.project_name}/${var.environment}/cloudfront-key"
  description             = "PEM private key for FilesIO download URL signing"
  recovery_window_in_days = 7
}

# Non-secret API configuration, read by deploy/ec2/deploy-api.sh on every deployment.
# Parameter names are ASP.NET Core environment variable names (":" written as "__").
locals {
  api_settings = {
    "ASPNETCORE_ENVIRONMENT"                  = "Production"
    "ASPNETCORE_URLS"                         = "http://127.0.0.1:8080"
    "ConnectionStrings__FilesIo"              = "Data Source=/data/filesio.db"
    "Storage__BucketName"                     = module.storage.files_bucket_id
    "Storage__Region"                         = var.region
    "Downloads__Mode"                         = "CloudFront"
    "Downloads__CloudFrontDomain"             = local.download_domain
    "Downloads__CloudFrontKeyPairId"          = module.cloudfront.download_key_id
    "Downloads__CloudFrontPrivateKeySecretId" = aws_secretsmanager_secret.cloudfront_key.arn
    "Shares__PublicBaseUrl"                   = "${local.frontend_origin}/f/"
    "Cors__AllowedOrigins__0"                 = local.frontend_origin
    "ReverseProxy__KnownProxies__0"           = "127.0.0.1"
    "Uploads__FileLifetime"                   = "${var.file_expiration_days}.00:00:00"
    "Uploads__MaxFileSizeBytes"               = tostring(var.max_file_size_bytes)
  }
}

resource "aws_ssm_parameter" "api" {
  for_each = local.api_settings
  name     = "${local.config_parameter_path}/${each.key}"
  type     = "String"
  tier     = "Standard"
  value    = each.value
}

# ------------------------------------------------------------------ compute

module "monitoring" {
  source                 = "../../modules/monitoring"
  name                   = local.name
  region                 = var.region
  partition              = local.partition
  log_group_name         = local.log_group_name
  log_retention_days     = var.log_retention_days
  alert_email            = var.alert_email
  enable_instance_alarms = true
  instance_id            = module.ec2.instance_id
}

module "iam" {
  source                    = "../../modules/iam"
  name                      = local.name
  partition                 = local.partition
  files_bucket_arn          = module.storage.files_bucket_arn
  signing_key_secret_arn    = aws_secretsmanager_secret.cloudfront_key.arn
  config_parameter_path_arn = "arn:${local.partition}:ssm:${var.region}:${local.account_id}:parameter${local.config_parameter_path}"
  log_group_arn             = module.monitoring.log_group_arn
  ecr_repository_arn        = module.ecr.repository_arn
}

module "ec2" {
  source                 = "../../modules/ec2"
  name                   = local.name
  vpc_id                 = module.network.vpc_id
  subnet_id              = module.network.public_subnet_id
  instance_profile_name  = module.iam.instance_profile_name
  instance_type          = var.instance_type
  volume_size            = var.volume_size
  cpu_credits            = var.cpu_credits
  termination_protection = var.termination_protection
}

# ------------------------------------------------------------------ DNS (Cloudflare), certificates, CDN

module "acm" {
  source       = "../../modules/acm"
  providers    = { aws = aws.us_east_1, cloudflare = cloudflare }
  domain_names = [local.frontend_domain, local.download_domain]
  zone_id      = var.cloudflare_zone_id
}

module "cloudfront" {
  source                               = "../../modules/cloudfront"
  name                                 = local.name
  frontend_domain                      = local.frontend_domain
  download_domain                      = local.download_domain
  api_domain                           = local.api_domain
  certificate_arn                      = module.acm.certificate_arn
  frontend_bucket_id                   = module.storage.frontend_bucket_id
  frontend_bucket_arn                  = module.storage.frontend_bucket_arn
  frontend_bucket_regional_domain_name = module.storage.frontend_bucket_regional_domain_name
  files_bucket_id                      = module.storage.files_bucket_id
  files_bucket_arn                     = module.storage.files_bucket_arn
  files_bucket_regional_domain_name    = module.storage.files_bucket_regional_domain_name
  download_public_key_pem              = var.cloudfront_public_key_pem
  file_lifetime_seconds                = var.file_expiration_days * 86400
}

# Cloudflare flattens the apex CNAME, so the frontend can live on the bare domain.
# All records are DNS-only (see modules/dns).
module "dns" {
  source      = "../../modules/dns"
  zone_id     = var.cloudflare_zone_id
  domain_name = var.domain_name
  records = {
    api      = { name = local.api_domain, type = "A", content = module.ec2.public_ip }
    frontend = { name = local.frontend_domain, type = "CNAME", content = module.cloudfront.frontend_distribution_domain_name }
    download = { name = local.download_domain, type = "CNAME", content = module.cloudfront.download_distribution_domain_name }
  }
}

# ------------------------------------------------------------------ budget & CI/CD

module "budget" {
  source       = "../../modules/budget"
  name         = local.name
  limit_usd    = var.budget_limit_usd
  alert_emails = [var.alert_email]
  project_tag  = var.budget_project_tag_filter ? local.tags.Project : null
}

module "cicd" {
  source                     = "../../modules/cicd"
  name                       = local.name
  account_id                 = local.account_id
  region                     = var.region
  partition                  = local.partition
  github_repository          = var.github_repository
  github_branch              = var.github_branch
  github_owner_id            = var.github_owner_id
  github_repository_id       = var.github_repository_id
  app_environment            = var.github_app_environment
  infra_environment          = var.github_infra_environment
  create_oidc_provider       = var.create_github_oidc_provider
  existing_oidc_provider_arn = var.existing_github_oidc_provider_arn
  state_bucket_arn           = "arn:${local.partition}:s3:::${var.state_bucket_name}"
  state_key_prefix           = "${var.environment}/"
  bucket_prefix              = "${local.name}-"
  ecr_repository_arn         = module.ecr.repository_arn
  instance_arn               = module.ec2.instance_arn
  frontend_bucket_arn        = module.storage.frontend_bucket_arn
  frontend_distribution_arn  = module.cloudfront.frontend_distribution_arn
}
