# No profile or credentials here: locally use AWS_PROFILE (IAM Identity Center),
# in GitHub Actions the OIDC role from aws-actions/configure-aws-credentials.

provider "aws" {
  region = var.region

  default_tags {
    tags = local.tags
  }
}

# CloudFront certificates must live in us-east-1.
provider "aws" {
  alias  = "us_east_1"
  region = "us-east-1"

  default_tags {
    tags = local.tags
  }
}

# DNS for the Cloudflare-registered domain. The token is read from CLOUDFLARE_API_TOKEN
# (locally: $env:CLOUDFLARE_API_TOKEN, in CI: the CLOUDFLARE_API_TOKEN secret); scope it to
# Zone > DNS > Edit on this zone only.
provider "cloudflare" {}
