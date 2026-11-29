output "frontend_distribution_id" {
  value = aws_cloudfront_distribution.frontend.id
}

output "frontend_distribution_arn" {
  value = aws_cloudfront_distribution.frontend.arn
}

output "frontend_distribution_domain_name" {
  value = aws_cloudfront_distribution.frontend.domain_name
}

output "download_distribution_id" {
  value = aws_cloudfront_distribution.download.id
}

output "download_distribution_domain_name" {
  value = aws_cloudfront_distribution.download.domain_name
}

output "download_key_id" {
  value       = aws_cloudfront_public_key.download.id
  description = "Key-Pair-Id used by the API when signing download URLs."
}
