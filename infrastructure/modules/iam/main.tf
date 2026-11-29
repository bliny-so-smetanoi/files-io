# Runtime role of the EC2 instance (API container + Docker daemon). No access to the frontend bucket.

terraform {
  required_providers {
    aws = {
      source = "hashicorp/aws"
    }
  }
}

resource "aws_iam_role" "api" {
  name        = "${var.name}-api"
  description = "FilesIO API EC2 instance role"
  assume_role_policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Effect    = "Allow"
      Principal = { Service = "ec2.amazonaws.com" }
      Action    = "sts:AssumeRole"
    }]
  })
}

data "aws_iam_policy_document" "api" {
  # Multipart upload lifecycle and presigning (presigned URLs carry the role's permissions).
  # PutObject covers CreateMultipartUpload, UploadPart and CompleteMultipartUpload.
  statement {
    sid = "FilesObjects"
    actions = [
      "s3:PutObject",
      "s3:GetObject",
      "s3:DeleteObject",
      "s3:AbortMultipartUpload",
      "s3:ListMultipartUploadParts",
    ]
    resources = ["${var.files_bucket_arn}/${var.files_key_prefix}*"]
  }

  # Needed because the API uses HeadBucket (readiness) and HeadObject must return 404, not 403,
  # for missing keys when deciding ambiguous completions.
  statement {
    sid       = "FilesBucket"
    actions   = ["s3:ListBucket"]
    resources = [var.files_bucket_arn]
  }

  statement {
    sid       = "CloudFrontSigningKey"
    actions   = ["secretsmanager:GetSecretValue"]
    resources = [var.signing_key_secret_arn]
  }

  statement {
    sid       = "ApiConfiguration"
    actions   = ["ssm:GetParametersByPath", "ssm:GetParameters"]
    resources = [var.config_parameter_path_arn, "${var.config_parameter_path_arn}/*"]
  }

  # Docker awslogs driver.
  statement {
    sid       = "ApiLogs"
    actions   = ["logs:CreateLogStream", "logs:PutLogEvents", "logs:DescribeLogStreams"]
    resources = ["${var.log_group_arn}:*"]
  }

  # Pull-only access to the single API repository (instead of the broad AmazonEC2ContainerRegistryReadOnly).
  statement {
    sid       = "EcrAuth"
    actions   = ["ecr:GetAuthorizationToken"]
    resources = ["*"]
  }

  statement {
    sid       = "EcrPull"
    actions   = ["ecr:BatchGetImage", "ecr:GetDownloadUrlForLayer", "ecr:BatchCheckLayerAvailability"]
    resources = [var.ecr_repository_arn]
  }
}

resource "aws_iam_role_policy" "api" {
  name   = "${var.name}-api"
  role   = aws_iam_role.api.id
  policy = data.aws_iam_policy_document.api.json
}

# Session Manager access instead of SSH, and SSM Run Command for deployments.
resource "aws_iam_role_policy_attachment" "ssm" {
  role       = aws_iam_role.api.name
  policy_arn = "arn:${var.partition}:iam::aws:policy/AmazonSSMManagedInstanceCore"
}

resource "aws_iam_instance_profile" "api" {
  name = "${var.name}-api"
  role = aws_iam_role.api.name
}
