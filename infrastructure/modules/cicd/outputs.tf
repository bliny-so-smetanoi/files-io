output "plan_role_arn" {
  value = aws_iam_role.this["plan"].arn
}

output "infra_role_arn" {
  value = aws_iam_role.this["infra"].arn
}

output "backend_role_arn" {
  value = aws_iam_role.this["backend"].arn
}

output "frontend_role_arn" {
  value = aws_iam_role.this["frontend"].arn
}

output "oidc_provider_arn" {
  value = local.provider_arn
}

output "trust_subjects" {
  value       = local.subjects
  description = "OIDC `sub` values each role accepts (for review and tests)."
}
