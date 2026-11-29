# GitHub Actions -> AWS via OIDC (no long-lived keys). Four roles, each trusting exact `sub` claims:
#   plan     : read-only terraform plan on pull requests and master        (repo:R:pull_request, repo:R:ref:refs/heads/master)
#   infra    : terraform apply, only from the protected infra environment  (repo:R:environment:<infra env>)
#   backend  : ECR push (master) and SSM deploy (protected app environment) (repo:R:ref:refs/heads/master, repo:R:environment:<app env>)
#   frontend : S3 sync + CloudFront invalidation (protected app env)       (repo:R:environment:<app env>)
# A job that declares `environment:` gets the environment subject, so required reviewers on that
# GitHub environment gate every role that can change something.
#
# R is "owner/repo", or "owner@<owner id>/repo@<repo id>" when the IDs are set: GitHub now issues
# sub claims with immutable IDs for new repositories (e.g. repo:octo@123/app@456:ref:refs/heads/master),
# which also stops a re-created repository with the same name from assuming these roles.

terraform {
  required_providers {
    aws = {
      source = "hashicorp/aws"
    }
  }
}

locals {
  issuer_host  = "token.actions.githubusercontent.com"
  provider_arn = var.create_oidc_provider ? aws_iam_openid_connect_provider.github[0].arn : var.existing_oidc_provider_arn

  owner_name = split("/", var.github_repository)[0]
  repo_name  = split("/", var.github_repository)[1]
  repo = (var.github_owner_id != null && var.github_repository_id != null
    ? "repo:${local.owner_name}@${var.github_owner_id}/${local.repo_name}@${var.github_repository_id}"
  : "repo:${var.github_repository}")
  subjects = {
    plan     = ["${local.repo}:pull_request", "${local.repo}:ref:refs/heads/${var.github_branch}"]
    infra    = ["${local.repo}:environment:${var.infra_environment}"]
    backend  = ["${local.repo}:ref:refs/heads/${var.github_branch}", "${local.repo}:environment:${var.app_environment}"]
    frontend = ["${local.repo}:environment:${var.app_environment}"]
  }
}

# Only one provider per issuer can exist per account: set create_oidc_provider = false to reuse one.
# AWS validates GitHub's certificate through its trusted CA library; no thumbprint pinning is needed.
resource "aws_iam_openid_connect_provider" "github" {
  count          = var.create_oidc_provider ? 1 : 0
  url            = "https://${local.issuer_host}"
  client_id_list = ["sts.amazonaws.com"]
}

data "aws_iam_policy_document" "trust" {
  for_each = local.subjects

  statement {
    actions = ["sts:AssumeRoleWithWebIdentity"]
    principals {
      type        = "Federated"
      identifiers = [local.provider_arn]
    }
    condition {
      test     = "StringEquals"
      variable = "${local.issuer_host}:aud"
      values   = ["sts.amazonaws.com"]
    }
    condition {
      test     = "StringEquals"
      variable = "${local.issuer_host}:sub"
      values   = each.value
    }
  }
}

resource "aws_iam_role" "this" {
  for_each             = local.subjects
  name                 = "${var.name}-github-${each.key}"
  description          = "GitHub Actions ${each.key} role for ${var.name}"
  assume_role_policy   = data.aws_iam_policy_document.trust[each.key].json
  max_session_duration = 3600
}

# ---------------------------------------------------------------- plan (read-only)

# ReadOnlyAccess can read object data; explicitly deny user files and secret values.
resource "aws_iam_role_policy_attachment" "plan_read_only" {
  role       = aws_iam_role.this["plan"].name
  policy_arn = "arn:${var.partition}:iam::aws:policy/ReadOnlyAccess"
}

data "aws_iam_policy_document" "plan" {
  statement {
    sid       = "StateRead"
    actions   = ["s3:GetObject", "s3:ListBucket"]
    resources = [var.state_bucket_arn, "${var.state_bucket_arn}/${var.state_key_prefix}*"]
  }

  statement {
    sid       = "DenyUserData"
    effect    = "Deny"
    actions   = ["s3:GetObject", "s3:GetObjectVersion"]
    resources = ["arn:${var.partition}:s3:::${var.bucket_prefix}files-*/*"]
  }

  # Plan must still read plain String parameters (AMI ID, API config); SecureStrings need kms:Decrypt.
  statement {
    sid       = "DenySecretValues"
    effect    = "Deny"
    actions   = ["secretsmanager:GetSecretValue", "kms:Decrypt"]
    resources = ["*"]
  }
}

resource "aws_iam_role_policy" "plan" {
  name   = "terraform-plan"
  role   = aws_iam_role.this["plan"].id
  policy = data.aws_iam_policy_document.plan.json
}

# ---------------------------------------------------------------- backend deploy

data "aws_iam_policy_document" "backend" {
  statement {
    sid       = "EcrAuth"
    actions   = ["ecr:GetAuthorizationToken"]
    resources = ["*"]
  }

  statement {
    sid = "EcrPushPull"
    actions = [
      "ecr:BatchCheckLayerAvailability",
      "ecr:InitiateLayerUpload",
      "ecr:UploadLayerPart",
      "ecr:CompleteLayerUpload",
      "ecr:PutImage",
      "ecr:BatchGetImage",
      "ecr:GetDownloadUrlForLayer",
      "ecr:DescribeImages",
    ]
    resources = [var.ecr_repository_arn]
  }

  # SendCommand is remote code execution on the host: restricted to one instance and one document.
  statement {
    sid     = "SsmDeploy"
    actions = ["ssm:SendCommand"]
    resources = [
      var.instance_arn,
      "arn:${var.partition}:ssm:${var.region}::document/AWS-RunShellScript",
    ]
  }

  statement {
    sid       = "SsmDeployStatus"
    actions   = ["ssm:GetCommandInvocation", "ssm:ListCommandInvocations", "ssm:ListCommands"]
    resources = ["*"] # no resource-level permissions for these read actions
  }
}

resource "aws_iam_role_policy" "backend" {
  name   = "deploy"
  role   = aws_iam_role.this["backend"].id
  policy = data.aws_iam_policy_document.backend.json
}

# ---------------------------------------------------------------- frontend deploy

data "aws_iam_policy_document" "frontend" {
  statement {
    sid       = "ListFrontend"
    actions   = ["s3:ListBucket"]
    resources = [var.frontend_bucket_arn]
  }

  statement {
    sid       = "WriteFrontend"
    actions   = ["s3:PutObject", "s3:GetObject", "s3:DeleteObject"]
    resources = ["${var.frontend_bucket_arn}/*"]
  }

  statement {
    sid       = "Invalidate"
    actions   = ["cloudfront:CreateInvalidation", "cloudfront:GetInvalidation"]
    resources = [var.frontend_distribution_arn]
  }
}

resource "aws_iam_role_policy" "frontend" {
  name   = "deploy"
  role   = aws_iam_role.this["frontend"].id
  policy = data.aws_iam_policy_document.frontend.json
}
