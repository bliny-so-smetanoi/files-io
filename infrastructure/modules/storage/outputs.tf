output "frontend_bucket_id" {
  value = aws_s3_bucket.this["frontend"].id
}

output "frontend_bucket_arn" {
  value = aws_s3_bucket.this["frontend"].arn
}

output "frontend_bucket_regional_domain_name" {
  value = aws_s3_bucket.this["frontend"].bucket_regional_domain_name
}

output "files_bucket_id" {
  value = aws_s3_bucket.this["files"].id
}

output "files_bucket_arn" {
  value = aws_s3_bucket.this["files"].arn
}

output "files_bucket_regional_domain_name" {
  value       = aws_s3_bucket.this["files"].bucket_regional_domain_name
  description = "Also the host browsers PUT parts to (needed in the frontend CSP connect-src)."
}
