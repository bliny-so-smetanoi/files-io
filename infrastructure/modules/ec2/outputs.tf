output "instance_id" {
  value = aws_instance.api.id
}

output "instance_arn" {
  value = aws_instance.api.arn
}

output "public_ip" {
  value       = aws_eip.api.public_ip
  description = "Elastic IP of the API host (target of the api.<domain> A record)."
}

output "security_group_id" {
  value = aws_security_group.api.id
}
