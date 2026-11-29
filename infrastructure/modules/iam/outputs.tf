output "instance_profile_name" {
  value = aws_iam_instance_profile.api.name
}

output "role_arn" {
  value = aws_iam_role.api.arn
}

output "role_name" {
  value = aws_iam_role.api.name
}
