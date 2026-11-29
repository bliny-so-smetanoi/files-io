output "state_bucket" {
  value       = aws_s3_bucket.state.id
  description = "Use as `bucket` in environments/*/backend.hcl."
}

output "state_bucket_arn" {
  value = aws_s3_bucket.state.arn
}
