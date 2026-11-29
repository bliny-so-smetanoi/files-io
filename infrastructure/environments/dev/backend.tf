# Partial configuration: values come from backend.hcl (terraform init -backend-config=backend.hcl).
terraform {
  backend "s3" {}
}
