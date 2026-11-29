# CloudFront certificate. Must be created in us-east-1: call with
# providers = { aws = aws.us_east_1, cloudflare = cloudflare }.
# Explicit names instead of a wildcard avoid the duplicate apex/wildcard validation record problem.
# Validation records are written to the Cloudflare zone of the domain.

terraform {
  required_providers {
    aws = {
      source = "hashicorp/aws"
    }
    cloudflare = {
      source = "cloudflare/cloudflare"
    }
  }
}

resource "aws_acm_certificate" "this" {
  domain_name               = var.domain_names[0]
  subject_alternative_names = slice(var.domain_names, 1, length(var.domain_names))
  validation_method         = "DNS"
  key_algorithm             = "RSA_2048"

  lifecycle {
    create_before_destroy = true
  }
}

locals {
  validation = {
    for o in aws_acm_certificate.this.domain_validation_options : o.domain_name => o
  }
}

# Keys come from the static input list, so the plan never depends on provider-computed set keys;
# only the record values are apply-time results. DNS-only (never proxied), or validation fails.
resource "cloudflare_dns_record" "validation" {
  for_each = toset(var.domain_names)

  zone_id = var.zone_id
  name    = trimsuffix(local.validation[each.key].resource_record_name, ".")
  type    = local.validation[each.key].resource_record_type
  content = trimsuffix(local.validation[each.key].resource_record_value, ".")
  ttl     = 300
  proxied = false
  comment = "FilesIO ACM validation (Terraform)"
}

resource "aws_acm_certificate_validation" "this" {
  certificate_arn = aws_acm_certificate.this.arn
  # Checking the records themselves would compare against Cloudflare's normalised names;
  # ACM only needs them to exist, which depends_on guarantees.
  depends_on = [cloudflare_dns_record.validation]

  timeouts {
    create = var.validation_timeout
  }
}
