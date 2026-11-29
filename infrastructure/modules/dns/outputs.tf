output "record_hostnames" {
  value = { for k, r in cloudflare_dns_record.this : k => r.name }
}

output "records" {
  value       = { for k, r in cloudflare_dns_record.this : k => { name = r.name, type = r.type, content = r.content, proxied = r.proxied } }
  description = "Managed records (no secrets), mainly for tests and troubleshooting."
}

output "caa_record_count" {
  value = length(cloudflare_dns_record.caa)
}
