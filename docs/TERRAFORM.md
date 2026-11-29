# Files.io — AWS Infrastructure with Terraform

## 1. Цель и ограничения

Развернуть демонстрационный Files.io в eu-central-1 (Frankfurt). Backend — ASP.NET Core, frontend — Angular. Файлы загружаются напрямую в S3 через presigned URL, большие файлы — Multipart Upload. Скачивание — через CloudFront Signed URLs. Не использовать EKS, NAT Gateway, ALB или RDS без отдельного решения. Ориентир бюджета $25–35/месяц при малой нагрузке, не гарантия тарифа. Домен, налоги, превышение лимитов и возможная БД не включены.

Документ является спецификацией и руководством для реализации, а не проверенным готовым Terraform-репозиторием. Исходная draw.io диаграмма не была доступна; решения основаны на архитектуре текущего чата. Все примеры HCL необходимо объединить, объявить переменные и outputs и проверить plan перед apply.

## 2. Архитектура

```mermaid
flowchart TD
  Browser --> CF[CloudFront frontend]
  CF -->|OAC| Front[S3 frontend]
  Browser -->|HTTPS| API[EC2 / Nginx / ASP.NET Core]
  API -->|IAM / presign| Files[S3 files]
  Browser -->|Presigned PUT / multipart| Files
  Browser -->|Signed GET| Download[CloudFront download]
  Download -->|OAC| Files
  ECR --> API
  API --> Logs[CloudWatch]
  GitLab -->|OIDC / SSM| API
  GitLab --> Front
```

Route 53: `example.com` → frontend CloudFront; `api.example.com` → Elastic IP; `download.example.com` → download CloudFront. ACM для CloudFront создаётся в us-east-1. TLS для EC2 — Let's Encrypt. S3 buckets приватные. EC2 в публичной подсети, SSH закрыт, администрирование через SSM. EC2 не проксирует содержимое файлов.

## 3. Структура репозитория

```text
infrastructure/
  bootstrap/
    main.tf
    outputs.tf
  environments/dev/
    versions.tf
    providers.tf
    backend.tf
    backend.hcl.example
    main.tf
    variables.tf
    terraform.tfvars.example
    outputs.tf
  modules/
    network/
    storage/
    iam/
    ec2/
    ecr/
    dns/
    acm/
    cloudfront/
    monitoring/
    cicd/
    budget/
```

Каждый модуль содержит main.tf, variables.tf, outputs.tf, versions.tf при необходимости. EC2 дополнительно содержит user-data.sh. Не создавать provider внутри дочерних модулей. Использовать outputs для зависимостей. Коммитить .terraform.lock.hcl. Не коммитить .terraform/, *.tfstate*, *.tfplan, реальные tfvars, приватные ключи, backend credentials.

## 4. Подготовка AWS

Установить Terraform >= 1.10, AWS CLI v2, Session Manager Plugin, Docker Buildx, Git. Создать AWS account, включить MFA root, не использовать root для Terraform. Настроить IAM Identity Center или другой разрешённый способ получения временных credentials. Пример для Bash/WSL:

```bash
aws configure sso --profile files-io
aws sso login --profile files-io
export AWS_PROFILE=files-io
export AWS_REGION=eu-central-1
aws sts get-caller-identity
terraform version
```

PowerShell: `$env:AWS_PROFILE = "files-io"`. Права Terraform deployment role должны позволять создание перечисленных ресурсов и ограниченный iam:PassRole. Не использовать AdministratorAccess для runtime роли API. Настроить AWS Budget до создания дорогих ресурсов.

## 5. Bootstrap remote state

Отдельный root module, первоначально local state. Bucket name должен быть глобально уникальным.

```hcl
terraform {
  required_version = ">= 1.10.0"
  required_providers {
    aws = { source = "hashicorp/aws", version = "~> 6.0" }
  }
}
provider "aws" { region = "eu-central-1" }
data "aws_caller_identity" "current" {}
resource "aws_s3_bucket" "state" {
  bucket = "files-io-tfstate-${data.aws_caller_identity.current.account_id}"
  lifecycle { prevent_destroy = true }
}
resource "aws_s3_bucket_versioning" "state" {
  bucket = aws_s3_bucket.state.id
  versioning_configuration { status = "Enabled" }
}
resource "aws_s3_bucket_public_access_block" "state" {
  bucket = aws_s3_bucket.state.id
  block_public_acls = true
  block_public_policy = true
  ignore_public_acls = true
  restrict_public_buckets = true
}
resource "aws_s3_bucket_server_side_encryption_configuration" "state" {
  bucket = aws_s3_bucket.state.id
  rule {
    apply_server_side_encryption_by_default { sse_algorithm = "AES256" }
  }
}
output "state_bucket" { value = aws_s3_bucket.state.id }
```

```bash
cd infrastructure/bootstrap
terraform init
terraform plan -out=bootstrap.tfplan
terraform apply bootstrap.tfplan
terraform output -raw state_bucket
```

Хранить bootstrap state защищённо, отдельно от dev. Для dev/backend.tf:

```hcl
terraform {
  backend "s3" {}
}
```

backend.hcl (подставить account ID):

```hcl
bucket = "files-io-tfstate-ACCOUNT-ID"
key = "dev/terraform.tfstate"
region = "eu-central-1"
encrypt = true
use_lockfile = true
```

State role: s3:ListBucket с ограничением prefix, GetObject/PutObject на state, GetObject/PutObject/DeleteObject на .tflock. DynamoDB не нужен. State и plan могут содержать секреты даже при sensitive=true. Ограничить доступ к ним.

## 6. Providers и входные параметры

```hcl
terraform {
  required_version = ">= 1.10.0"
  required_providers {
    aws = { source = "hashicorp/aws", version = "~> 6.0" }
  }
}
provider "aws" {
  region = "eu-central-1"
  default_tags {
    tags = { Project = "FilesIO", Environment = "dev", ManagedBy = "Terraform" }
  }
}
provider "aws" {
  alias = "us_east_1"
  region = "us-east-1"
}
```

Не задавать profile в provider: локально AWS_PROFILE, в CI временные credentials OIDC. Объявить типизированные переменные project_name, environment, domain_name, hosted_zone_id (optional), instance_type (default t4g.small), volume_size (20), file_expiration_days (1), alert_email, cloudfront_public_key_pem, gitlab_project_path, gitlab_branch, force_destroy (default false). Реальные секреты не передавать через tfvars.

## 7. Network module

```hcl
resource "aws_vpc" "main" {
  cidr_block = "10.0.0.0/16"
  enable_dns_support = true
  enable_dns_hostnames = true
}
resource "aws_subnet" "public" {
  vpc_id = aws_vpc.main.id
  cidr_block = "10.0.1.0/24"
  availability_zone = "eu-central-1a"
  map_public_ip_on_launch = false
}
resource "aws_internet_gateway" "main" { vpc_id = aws_vpc.main.id }
resource "aws_route_table" "public" {
  vpc_id = aws_vpc.main.id
  route {
    cidr_block = "0.0.0.0/0"
    gateway_id = aws_internet_gateway.main.id
  }
}
resource "aws_route_table_association" "public" {
  subnet_id = aws_subnet.public.id
  route_table_id = aws_route_table.public.id
}
output "vpc_id" { value = aws_vpc.main.id }
output "public_subnet_id" { value = aws_subnet.public.id }
```

## 8. Storage module

Создать два bucket с уникальным суффиксом account ID. Для каждого включить Block Public Access, BucketOwnerEnforced, SSE-S3. Не использовать S3 website endpoint: CloudFront OAC работает с REST origin. Пример ресурсов для files (аналогично frontend):

```hcl
resource "aws_s3_bucket" "files" {
  bucket = "${var.project_name}-${var.environment}-files-${var.account_id}"
  force_destroy = var.force_destroy
}
resource "aws_s3_bucket_public_access_block" "files" {
  bucket = aws_s3_bucket.files.id
  block_public_acls = true
  block_public_policy = true
  ignore_public_acls = true
  restrict_public_buckets = true
}
resource "aws_s3_bucket_ownership_controls" "files" {
  bucket = aws_s3_bucket.files.id
  rule { object_ownership = "BucketOwnerEnforced" }
}
resource "aws_s3_bucket_server_side_encryption_configuration" "files" {
  bucket = aws_s3_bucket.files.id
  rule {
    apply_server_side_encryption_by_default { sse_algorithm = "AES256" }
  }
}
resource "aws_s3_bucket_lifecycle_configuration" "files" {
  bucket = aws_s3_bucket.files.id
  rule {
    id = "temporary-files"
    status = "Enabled"
    filter {}
    expiration { days = var.file_expiration_days }
    abort_incomplete_multipart_upload { days_after_initiation = 1 }
  }
}
resource "aws_s3_bucket_cors_configuration" "files" {
  bucket = aws_s3_bucket.files.id
  cors_rule {
    allowed_origins = ["https://${var.domain_name}"]
    allowed_methods = ["PUT", "POST", "GET", "HEAD"]
    allowed_headers = ["*"]
    expose_headers = ["ETag"]
    max_age_seconds = 3600
  }
}
```

Lifecycle не гарантирует удаление ровно через 24 часа. Если нужна строгая недоступность, API не выдаёт новые ссылки после expiresAt; срок подписанной ссылки не должен превышать оставшийся срок жизни файла. Не включать versioning пользовательских файлов без политики удаления noncurrent versions. Outputs: bucket id, arn, bucket_regional_domain_name для обоих buckets.

## 9. IAM runtime module

```hcl
resource "aws_iam_role" "api" {
  name = "files-io-dev-api"
  assume_role_policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{ Effect = "Allow", Principal = { Service = "ec2.amazonaws.com" }, Action = "sts:AssumeRole" }]
  })
}
resource "aws_iam_role_policy" "files" {
  role = aws_iam_role.api.id
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect = "Allow"
      Action = ["s3:PutObject", "s3:GetObject", "s3:DeleteObject", "s3:AbortMultipartUpload", "s3:ListMultipartUploadParts"]
      Resource = "${var.files_bucket_arn}/*"
    }]
  })
}
resource "aws_iam_role_policy_attachment" "ssm" {
  role = aws_iam_role.api.name
  policy_arn = "arn:aws:iam::aws:policy/AmazonSSMManagedInstanceCore"
}
resource "aws_iam_role_policy_attachment" "ecr" {
  role = aws_iam_role.api.name
  policy_arn = "arn:aws:iam::aws:policy/AmazonEC2ContainerRegistryReadOnly"
}
resource "aws_iam_instance_profile" "api" {
  name = "files-io-dev-api"
  role = aws_iam_role.api.name
}
```

Дополнительно разрешить secretsmanager:GetSecretValue только на ARN секрета CloudFront, logs:CreateLogStream и logs:PutLogEvents только на log group API. s3:ListBucket и s3:ListBucketMultipartUploads на bucket ARN добавлять только если API действительно использует эти операции. Не выдавать доступ к frontend bucket runtime роли. Output instance_profile_name.

## 10. EC2 module

```hcl
data "aws_ssm_parameter" "ami" {
  name = "/aws/service/ami-amazon-linux-latest/al2023-ami-kernel-default-arm64"
}
resource "aws_security_group" "api" {
  name = "files-io-dev-api"
  vpc_id = var.vpc_id
  ingress {
    from_port = 443
    to_port = 443
    protocol = "tcp"
    cidr_blocks = ["0.0.0.0/0"]
  }
  ingress {
    from_port = 80
    to_port = 80
    protocol = "tcp"
    cidr_blocks = ["0.0.0.0/0"]
  }
  egress {
    from_port = 0
    to_port = 0
    protocol = "-1"
    cidr_blocks = ["0.0.0.0/0"]
  }
}
resource "aws_instance" "api" {
  ami = data.aws_ssm_parameter.ami.value
  instance_type = var.instance_type
  subnet_id = var.subnet_id
  vpc_security_group_ids = [aws_security_group.api.id]
  iam_instance_profile = var.instance_profile_name
  associate_public_ip_address = true
  user_data = file("${path.module}/user-data.sh")
  root_block_device {
    volume_size = 20
    volume_type = "gp3"
    encrypted = true
  }
  metadata_options {
    http_endpoint = "enabled"
    http_tokens = "required"
    http_put_response_hop_limit = 2
  }
  tags = { Name = "files-io-dev-api" }
}
resource "aws_eip" "api" {
  instance = aws_instance.api.id
  domain = "vpc"
}
```

user-data.sh:

```bash
#!/bin/bash
set -euxo pipefail
dnf install -y docker nginx
systemctl enable --now docker nginx
mkdir -p /opt/files-io
```

Проверить SSM agent и доступ к интернету. AMI из SSM может измениться и вызвать replacement: проверять plan, при необходимости закрепить AMI ID. Для первого запуска использовать ARM64 Docker image. Не открывать 8080/22. API публиковать на 127.0.0.1:8080. Nginx проксирует только API, не файлы. IMDSv2 hop limit 2 нужен для контейнера; запускать только доверенные контейнеры. Outputs instance_id, public_ip (EIP).

## 11. ECR module

```hcl
resource "aws_ecr_repository" "api" {
  name = "files-io-api"
  image_tag_mutability = "IMMUTABLE"
  force_delete = var.force_destroy
  image_scanning_configuration { scan_on_push = true }
}
resource "aws_ecr_lifecycle_policy" "api" {
  repository = aws_ecr_repository.api.name
  policy = jsonencode({ rules = [{
    rulePriority = 1
    description = "Keep last five images"
    selection = { tagStatus = "any", countType = "imageCountMoreThan", countNumber = 5 }
    action = { type = "expire" }
  }] })
}
output "repository_url" { value = aws_ecr_repository.api.repository_url }
```

Использовать commit SHA как immutable tag. Не использовать latest. Для повторного pipeline проверять наличие образа. Хранить предыдущий рабочий digest для rollback.

## 12. DNS и ACM

Создать hosted zone либо использовать существующую по ID (не дублировать). Если домен зарегистрирован вне Route 53, указать NS новой зоны у регистратора и дождаться делегирования. Покупка домена отдельно. ACM создаётся в us-east-1 через alias provider, переданный модулю `providers = { aws = aws.us_east_1 }`.

```hcl
resource "aws_acm_certificate" "main" {
  domain_name = var.domain_name
  subject_alternative_names = ["*.${var.domain_name}"]
  validation_method = "DNS"
  lifecycle { create_before_destroy = true }
}
```

Создать aws_route53_record для domain_validation_options и aws_acm_certificate_validation. Для apex и wildcard ACM может вернуть одинаковую запись: дедуплицировать по имени или запрашивать отдельные SAN frontend/download без wildcard. Не создавать два одинаковых DNS record. CloudFront должен зависеть от успешной валидации сертификата. DNS: A/AAAA alias для обеих distributions (AAAA при IPv6), A для API EIP. Для DNS validation module с двумя providers объявить configuration_aliases и передать оба из root либо разделить сертификат и DNS records в root.

## 13. CloudFront module

Создать два OAC (или один общий) и две distributions. Пример frontend:

```hcl
resource "aws_cloudfront_origin_access_control" "frontend" {
  name = "files-io-frontend"
  origin_access_control_origin_type = "s3"
  signing_behavior = "always"
  signing_protocol = "sigv4"
}
resource "aws_cloudfront_distribution" "frontend" {
  enabled = true
  is_ipv6_enabled = true
  default_root_object = "index.html"
  price_class = "PriceClass_100"
  aliases = [var.domain_name]
  origin {
    domain_name = var.frontend_bucket_domain
    origin_id = "frontend"
    origin_access_control_id = aws_cloudfront_origin_access_control.frontend.id
  }
  default_cache_behavior {
    target_origin_id = "frontend"
    viewer_protocol_policy = "redirect-to-https"
    allowed_methods = ["GET", "HEAD"]
    cached_methods = ["GET", "HEAD"]
    cache_policy_id = "658327ea-f89d-4fab-a63d-7e88639e58f6"
    compress = true
  }
  restrictions {
    geo_restriction { restriction_type = "none" }
  }
  viewer_certificate {
    acm_certificate_arn = var.validated_certificate_arn
    ssl_support_method = "sni-only"
    minimum_protocol_version = "TLSv1.2_2021"
  }
}
```

Для SPA добавить CloudFront Function viewer-request, переписывающую только extensionless routes на /index.html (предпочтительнее глобального превращения всех 403/404 в 200). Для download distribution: отдельный S3 origin, alias download.<domain>, без SPA rewrite, GET/HEAD, trusted_key_groups. Установить cache policy с TTL согласно сроку хранения, не допускать выдачу просроченных ссылок. При необходимости запретить кеширование ответов в браузере. Для каждого bucket создать aws_s3_bucket_policy в root или CloudFront module, чтобы избежать циклической зависимости storage ↔ cloudfront:

```hcl
resource "aws_s3_bucket_policy" "frontend" {
  bucket = var.frontend_bucket_id
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect = "Allow"
      Principal = { Service = "cloudfront.amazonaws.com" }
      Action = "s3:GetObject"
      Resource = "${var.frontend_bucket_arn}/*"
      Condition = { StringEquals = { "AWS:SourceArn" = aws_cloudfront_distribution.frontend.arn } }
    }]
  })
}
```

Аналогичная policy для download distribution и files bucket. Добавить Deny aws:SecureTransport=false для обоих buckets, объединив statements в одну policy на bucket.

### Signed URLs

```bash
openssl genrsa -out cloudfront-private.pem 2048
openssl rsa -in cloudfront-private.pem -pubout -out cloudfront-public.pem
```

Приватный ключ не коммитить и не генерировать через tls_private_key в Terraform (попадёт в state). Terraform создаёт только metadata секрета aws_secretsmanager_secret и public key:

```hcl
resource "aws_cloudfront_public_key" "download" {
  name = "files-io-download"
  encoded_key = var.cloudfront_public_key_pem
}
resource "aws_cloudfront_key_group" "download" {
  name = "files-io-download"
  items = [aws_cloudfront_public_key.download.id]
}
```

В default_cache_behavior download добавить `trusted_key_groups = [aws_cloudfront_key_group.download.id]`. После apply загрузить приватный ключ отдельно: `aws secretsmanager put-secret-value --secret-id files-io/dev/cloudfront-key --secret-string file://cloudfront-private.pem`. Backend получает ключ через SDK и подписывает URL с public key ID. При ротации временно доверять обоим ключам, дождаться истечения старых ссылок. Не выводить ключ в логи.

## 14. Monitoring и Budget

```hcl
resource "aws_cloudwatch_log_group" "api" {
  name = "/files-io/dev/api"
  retention_in_days = 7
}
resource "aws_cloudwatch_metric_alarm" "cpu" {
  alarm_name = "files-io-high-cpu"
  comparison_operator = "GreaterThanThreshold"
  evaluation_periods = 2
  metric_name = "CPUUtilization"
  namespace = "AWS/EC2"
  period = 300
  statistic = "Average"
  threshold = 80
  dimensions = { InstanceId = var.instance_id }
  treat_missing_data = "notBreaching"
}
resource "aws_budgets_budget" "monthly" {
  name = "files-io-monthly"
  budget_type = "COST"
  limit_amount = "25"
  limit_unit = "USD"
  time_unit = "MONTHLY"
  notification {
    comparison_operator = "GREATER_THAN"
    threshold = 80
    threshold_type = "PERCENTAGE"
    notification_type = "ACTUAL"
    subscriber_email_addresses = [var.alert_email]
  }
  notification {
    comparison_operator = "GREATER_THAN"
    threshold = 100
    threshold_type = "PERCENTAGE"
    notification_type = "FORECASTED"
    subscriber_email_addresses = [var.alert_email]
  }
}
```

Budget не ограничивает расходы автоматически. Без cost_filters бюджет относится ко всему аккаунту. Для уведомлений alarm добавить SNS topic и email subscription, подтвердить email. Docker awslogs driver направить в существующую log group. Не логировать presigned URLs, токены и персональные данные. CPU credits T4g в Unlimited могут создавать дополнительные расходы; рассмотреть standard credit mode.

## 15. Root module wiring

Пример части environments/dev/main.tf (контракты остальных модулей реализовать по аналогии):

```hcl
data "aws_caller_identity" "current" {}
module "network" { source = "../../modules/network" }
module "storage" {
  source = "../../modules/storage"
  project_name = var.project_name
  environment = var.environment
  account_id = data.aws_caller_identity.current.account_id
  domain_name = var.domain_name
  file_expiration_days = var.file_expiration_days
  force_destroy = var.force_destroy
}
module "iam" {
  source = "../../modules/iam"
  files_bucket_arn = module.storage.files_bucket_arn
  # Передать также ARN секрета и log group после их создания.
}
module "ec2" {
  source = "../../modules/ec2"
  vpc_id = module.network.vpc_id
  subnet_id = module.network.public_subnet_id
  instance_profile_name = module.iam.instance_profile_name
  instance_type = var.instance_type
}
module "ecr" {
  source = "../../modules/ecr"
  force_destroy = var.force_destroy
}
```

Не создавать цикл: log group и secret не должны зависеть от EC2; CPU alarm зависит от EC2. Root связывает DNS zone → ACM validation → CloudFront → DNS aliases; S3 → IAM → EC2; S3 → CloudFront → bucket policy. Outputs: instance_id, api_public_ip, ecr_repository_url, frontend_bucket_name, files_bucket_name, frontend_distribution_id, download_distribution_id, download_key_id, secret_arn, frontend_url, api_url, download_url. Не выводить private key.

## 16. Первый deployment

```bash
cd infrastructure/environments/dev
cp terraform.tfvars.example terraform.tfvars
# Заполнить домен, email, public key и прочие параметры.
terraform init -backend-config=backend.hcl
terraform fmt -recursive ../../
terraform validate
terraform plan -out=tfplan
terraform show tfplan
terraform apply tfplan
terraform output
```

Проверить отсутствие неожиданных replacement и дорогих ресурсов. Если DNS zone новая, сначала создать её отдельным DNS root либо выполнить первоначальный apply с ожидающей ACM validation и настроить NS у регистратора параллельно; предпочтительно выделить DNS bootstrap. Не использовать -target для обычных deployment. CloudFront и DNS validation могут занимать десятки минут. При ошибке исправить причину и повторить plan/apply, не удалять state.

## 17. Развёртывание backend

Terraform создаёт инфраструктуру, CI/CD доставляет приложение. Первоначальная ручная проверка:

```bash
ECR=$(terraform output -raw ecr_repository_url)
REGISTRY=${ECR%%/*}
TAG=$(git rev-parse HEAD)
aws ecr get-login-password --region eu-central-1 | docker login --username AWS --password-stdin "$REGISTRY"
# Из корня репозитория; адаптировать путь к Dockerfile.
docker buildx build --platform linux/arm64 -t "$ECR:$TAG" --push ./backend
```

Подключиться к EC2: `aws ssm start-session --target INSTANCE_ID --region eu-central-1`. На EC2 выполнить ECR login (runtime IAM role), docker pull и запуск:

```bash
sudo docker run -d --name files-io-api --restart unless-stopped \
  -p 127.0.0.1:8080:8080 \
  -e ASPNETCORE_HTTP_PORTS=8080 \
  -e AWS__Region=eu-central-1 \
  -e Storage__BucketName=FILES_BUCKET \
  --log-driver awslogs --log-opt awslogs-region=eu-central-1 \
  --log-opt awslogs-group=/files-io/dev/api \
  ECR_REPOSITORY:COMMIT_SHA
```

Подставить значения из outputs; имена конфигурации согласовать с кодом. Nginx server_name api.example.com; location / → proxy_pass http://127.0.0.1:8080; передавать Host, X-Forwarded-For, X-Forwarded-Proto. ASP.NET Core должен доверять только известному reverse proxy. Установить Certbot подходящим для AL2023 способом, выпустить сертификат HTTP-01 после DNS A record, включить HTTPS redirect и автоматическое renewal с reload nginx. Проверить `nginx -t`, `curl -f https://api.example.com/health`. Не считать user-data завершённым до `cloud-init status --wait`. Если нужна БД для upload sessions, пользователей или metadata, выбрать её отдельно; текущая архитектура не содержит БД. Не хранить обязательное состояние только в памяти API.

## 18. Frontend deployment

```bash
npm ci
npm run build
aws s3 sync DIST_BROWSER_PATH/ s3://FRONTEND_BUCKET/ --delete
aws s3 cp DIST_BROWSER_PATH/index.html s3://FRONTEND_BUCKET/index.html --cache-control 'no-cache, max-age=0' --content-type text/html
aws cloudfront create-invalidation --distribution-id FRONTEND_DISTRIBUTION_ID --paths '/*'
```

Проверить фактический Angular output path и API URL. Для production deployment сначала загружать hashed assets, затем index.html; не удалять старые assets до завершения rollout. Настроить API CORS только для frontend origin. S3 CORS для upload уже настроен. Для download через fetch настроить CloudFront response headers CORS; обычная навигация по ссылке не требует CORS.

## 19. GitLab CI/CD и OIDC

Создать IAM OIDC provider для https://gitlab.com (или фактического issuer). Не дублировать существующий provider. Audience sts.amazonaws.com должен совпадать в GitLab id_tokens и IAM client_id_list. Trust policy роли ограничить точным проектом и веткой:

```json
{
  "Version": "2012-10-17",
  "Statement": [{
    "Effect": "Allow",
    "Principal": {"Federated": "arn:aws:iam::ACCOUNT_ID:oidc-provider/gitlab.com"},
    "Action": "sts:AssumeRoleWithWebIdentity",
    "Condition": {"StringEquals": {
      "gitlab.com:aud": "sts.amazonaws.com",
      "gitlab.com:sub": "project_path:GROUP/PROJECT:ref_type:branch:ref:main"
    }}
  }]
}
```

Раздельные роли infra, backend deploy, frontend deploy. Infra role управляет ресурсами и state; backend role push в конкретный ECR и SSM SendCommand только на нужный EC2/документ; frontend role ListBucket/PutObject/DeleteObject на frontend bucket и CreateInvalidation на frontend distribution. Не выдавать frontend доступ к files bucket. SSM SendCommand фактически даёт выполнение команд на EC2: ограничить protected branch/environment, approvals и IAM.

Пример общего шаблона GitLab job (образ должен содержать AWS CLI и нужные инструменты):

```yaml
.aws-auth:
  id_tokens:
    AWS_OIDC_TOKEN:
      aud: sts.amazonaws.com
  before_script:
    - unset AWS_ACCESS_KEY_ID AWS_SECRET_ACCESS_KEY AWS_SESSION_TOKEN AWS_PROFILE
    - export AWS_DEFAULT_REGION=eu-central-1
    - export AWS_WEB_IDENTITY_TOKEN_FILE="$CI_PROJECT_DIR/.aws-oidc-token"
    - printf '%s' "$AWS_OIDC_TOKEN" > "$AWS_WEB_IDENTITY_TOKEN_FILE"
    - chmod 600 "$AWS_WEB_IDENTITY_TOKEN_FILE"
    - aws sts get-caller-identity
  after_script:
    - rm -f "$CI_PROJECT_DIR/.aws-oidc-token"
```

AWS_ROLE_ARN задать для каждого job. Не сохранять token file в artifacts/cache. Infrastructure pipeline: fmt -check, validate, plan, manual apply сохранённого plan; plan artifact защищён и с коротким TTL. Для apply использовать resource_group, protected environment. Backend pipeline: test → buildx ARM64 → ECR push → SSM deploy → health check → rollback при ошибке. SSM deployment должен дождаться завершения команды (`aws ssm wait command-executed`, затем get-command-invocation). Frontend: npm ci/test/build → S3 upload → CloudFront invalidation. Для OIDC bootstrap нужен первоначальный локальный apply. Не запускать Terraform при каждом изменении приложения.

## 20. Проверка upload/download

- API создаёт уникальный object key и проверяет авторизацию, размер, квоты, допустимые типы файлов. Не доверять filename как пути.
- Для небольших файлов выдаёт presigned PUT с коротким TTL; для больших — CreateMultipartUpload, presigned UploadPart URLs, CompleteMultipartUpload с ETag каждого part. Не передавать AWS credentials браузеру.
- Проверить принадлежность uploadId и key пользователю/сессии при завершении. Проверять фактический размер и состояние объекта через HeadObject. Presigned PUT сам по себе не гарантирует лимит размера; при необходимости presigned POST с content-length-range или проверка/удаление после загрузки. Ограничить параллелизм и число незавершённых uploads.
- Скачать через CloudFront signed URL после проверки прав. Срок ссылки не больше срока жизни объекта. Прямой анонимный S3 GET и неподписанный CloudFront download должны возвращать 403.
- Проверить multipart на файле > 100 МБ, retry part, отмену upload, CORS, просроченную ссылку, неверный ключ, очистку lifecycle. Не использовать публичные ACL.

## 21. Эксплуатация и диагностика

```bash
terraform state list
terraform plan -refresh-only
aws ssm describe-instance-information
aws logs tail /files-io/dev/api --follow
aws ec2 describe-instance-status --instance-ids INSTANCE_ID
```

На EC2: `sudo docker ps`, `sudo docker logs files-io-api` (если драйвер поддерживает чтение), `sudo journalctl -u docker`, `sudo tail -n 100 /var/log/cloud-init-output.log`, `sudo nginx -t`. 403 CloudFront: проверить OAC, SourceArn, bucket policy, key group, срок URL. SSM offline: IAM role, agent, DNS, outbound HTTPS, public IP/route. ECR exec format error: проверить linux/arm64. Terraform lock: дождаться другого job; force-unlock только после подтверждения отсутствия активного процесса.

## 22. Стоимость и teardown

Оценка из чата: EC2 ~$14, EBS ~$2, IPv4 ~$3.65, остальные ~$2–5, суммарно около $22–25 при малой нагрузке; резерв $25–35. Тарифы и бесплатные лимиты не проверены на текущую дату. Проверить https://calculator.aws/ и Billing. Остановка EC2 не прекращает оплату EBS/EIP. Не полагаться на временные акции. Проверить CloudFront, S3 requests, egress, CPU credits, ECR, logs и Secrets Manager.

Перед удалением сохранить нужные файлы, отключить CI deploy, проверить state и план:

```bash
terraform plan -destroy -out=destroy.tfplan
terraform show destroy.tfplan
terraform apply destroy.tfplan
```

При force_destroy=false очистить S3/ECR осознанно (включая versions/delete markers, если включено versioning). CloudFront сначала отключается, затем удаляется; это может занять время. Secrets Manager может оставить секрет в recovery window. State bucket, DNS bootstrap и домен не удалять автоматически. Проверить Billing, EIP, EBS, snapshots, ECR, hosted zones, log groups, secrets после destroy. Повторное развёртывание требует нового apply и загрузки приложений/секрета.

## 23. Acceptance criteria для Claude Code

1. Создать все модули и root, заполнить variables/outputs, README и tfvars.example без секретов.
2. `terraform fmt -check -recursive`, `terraform init -backend=false`, `terraform validate` проходят для каждого root. Проверить реальный plan с AWS credentials отдельно; не запускать apply без явного разрешения владельца.
3. State bucket защищён, locking работает, provider lockfile закоммичен.
4. EC2 доступен через SSM, SSH закрыт, IMDSv2 обязателен, EBS encrypted.
5. Оба S3 buckets приватные; OAC работает; неподписанный download запрещён.
6. HTTPS для frontend, API, download; DNS validation автоматизирована после делегирования зоны.
7. Backend ARM64 развёртывается через ECR/SSM, frontend через S3/CloudFront; OIDC без постоянных ключей.
8. Health check, CloudWatch logs, budget alerts, lifecycle и rollback проверены.
9. Документировать все ручные шаги, решения, ограничения, стоимость и порядок destroy. Не добавлять RDS, EKS, ALB, NAT Gateway без согласования.
10. Не выдавать примеры за протестированную инфраструктуру: сообщить результаты validate/plan, ошибки и оставшиеся ручные действия.

## 24. Документация

- https://developer.hashicorp.com/terraform/language/backend/s3
- https://registry.terraform.io/providers/hashicorp/aws/latest/docs
- https://docs.aws.amazon.com/AmazonCloudFront/latest/DeveloperGuide/private-content-restricting-access-to-s3.html
- https://docs.aws.amazon.com/AmazonCloudFront/latest/DeveloperGuide/private-content-signed-urls.html
- https://docs.aws.amazon.com/AmazonS3/latest/userguide/mpuoverview.html
- https://docs.gitlab.com/ci/cloud_services/aws/
- https://calculator.aws/
