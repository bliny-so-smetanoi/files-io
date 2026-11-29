# DNS records in the Cloudflare zone of the domain (registered with Cloudflare Registrar, which
# requires Cloudflare DNS). Records are DNS-only: proxying CloudFront or the API through Cloudflare
# would add a second CDN/TLS layer in front of signed URLs and Let's Encrypt.

terraform {
  required_providers {
    cloudflare = {
      source = "cloudflare/cloudflare"
    }
  }
}

resource "cloudflare_dns_record" "this" {
  for_each = var.records

  zone_id = var.zone_id
  name    = each.value.name
  type    = each.value.type
  # CNAME targets are written without the trailing dot Cloudflare would strip anyway.
  content = trimsuffix(each.value.content, ".")
  ttl     = each.value.ttl
  proxied = false
  comment = "FilesIO (Terraform)"
}

# Only Amazon (CloudFront/ACM) and Let's Encrypt (api.<domain> on EC2) may issue certificates.
resource "cloudflare_dns_record" "caa" {
  for_each = { for i, c in var.caa_issuers : "${c.tag}-${i}" => c }

  zone_id = var.zone_id
  name    = var.domain_name
  type    = "CAA"
  ttl     = 3600
  proxied = false
  comment = "FilesIO (Terraform)"
  data = {
    flags = 0
    tag   = each.value.tag
    value = each.value.value
  }
}
