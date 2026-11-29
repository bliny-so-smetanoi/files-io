# Permissions for terraform apply in GitHub Actions (infra role). Terraform must create and change every resource of this
# environment, so this role is inherently privileged. It is scoped to the project's resource
# names where AWS supports it; services without useful resource-level permissions use "*".
# Protect it with: branch protection on master and required reviewers on the infra GitHub environment.
# Note: it may manage IAM roles named "<name>-*", which includes the CI roles themselves.

data "aws_iam_policy_document" "infra" {
  # --- Terraform state (S3 native locking)
  statement {
    sid       = "StateList"
    actions   = ["s3:ListBucket"]
    resources = [var.state_bucket_arn]
    condition {
      test     = "StringLike"
      variable = "s3:prefix"
      values   = ["${var.state_key_prefix}*"]
    }
  }

  statement {
    sid       = "StateReadWrite"
    actions   = ["s3:GetObject", "s3:PutObject", "s3:DeleteObject"]
    resources = ["${var.state_bucket_arn}/${var.state_key_prefix}*"]
  }

  # --- Services without practical resource-level scoping, limited to the deployment region where possible
  statement {
    sid       = "RegionalServices"
    actions   = ["ec2:*", "cloudwatch:*", "sns:*", "logs:*", "ssm:*", "secretsmanager:*", "ecr:*"]
    resources = ["*"]
    condition {
      test     = "StringEquals"
      variable = "aws:RequestedRegion"
      values   = [var.region]
    }
  }

  statement {
    sid       = "GlobalServices"
    actions   = ["cloudfront:*", "acm:*", "budgets:*", "tag:GetResources", "sts:GetCallerIdentity"]
    resources = ["*"]
  }

  statement {
    sid       = "ProjectBuckets"
    actions   = ["s3:*"]
    resources = ["arn:${var.partition}:s3:::${var.bucket_prefix}*", "arn:${var.partition}:s3:::${var.bucket_prefix}*/*"]
  }

  statement {
    sid       = "ListAllBuckets"
    actions   = ["s3:ListAllMyBuckets", "s3:GetBucketLocation"]
    resources = ["*"]
  }

  statement {
    sid     = "ProjectIam"
    actions = ["iam:*"]
    resources = [
      "arn:${var.partition}:iam::${var.account_id}:role/${var.name}-*",
      "arn:${var.partition}:iam::${var.account_id}:instance-profile/${var.name}-*",
      "arn:${var.partition}:iam::${var.account_id}:oidc-provider/${local.issuer_host}",
    ]
  }

  statement {
    sid       = "IamRead"
    actions   = ["iam:Get*", "iam:List*"]
    resources = ["*"]
  }

  statement {
    sid       = "PassApiRoleToEc2Only"
    actions   = ["iam:PassRole"]
    resources = ["arn:${var.partition}:iam::${var.account_id}:role/${var.name}-api"]
    condition {
      test     = "StringEquals"
      variable = "iam:PassedToService"
      values   = ["ec2.amazonaws.com"]
    }
  }

  # Guard rails against privilege escalation through the IAM permissions above.
  statement {
    sid    = "DenyAdminPolicies"
    effect = "Deny"
    actions = [
      "iam:AttachRolePolicy",
      "iam:DetachRolePolicy",
    ]
    resources = ["*"]
    condition {
      test     = "ArnLike"
      variable = "iam:PolicyARN"
      values = [
        "arn:${var.partition}:iam::aws:policy/AdministratorAccess",
        "arn:${var.partition}:iam::aws:policy/IAMFullAccess",
        "arn:${var.partition}:iam::aws:policy/PowerUserAccess",
      ]
    }
  }

  statement {
    sid       = "DenyUserAndKeyCreation"
    effect    = "Deny"
    actions   = ["iam:CreateUser", "iam:CreateAccessKey", "iam:CreateLoginProfile"]
    resources = ["*"]
  }
}

resource "aws_iam_role_policy" "infra" {
  name   = "terraform"
  role   = aws_iam_role.this["infra"].id
  policy = data.aws_iam_policy_document.infra.json
}
