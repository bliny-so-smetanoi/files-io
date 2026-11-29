# Offline plan test with mocked AWS providers: no credentials, no API calls, nothing created.
# Catches dependency cycles, unknown-value count/for_each errors, variable validation and wiring mistakes.
# Does NOT prove IAM, CloudFront, DNS or quota behaviour - a real `terraform plan` is still required.
#   terraform -chdir=infrastructure/environments/dev init -backend=false
#   terraform -chdir=infrastructure/environments/dev test

mock_provider "aws" {
  mock_data "aws_caller_identity" {
    defaults = {
      account_id = "123456789012"
    }
  }
  mock_data "aws_partition" {
    defaults = {
      partition = "aws"
    }
  }
  mock_data "aws_iam_policy_document" {
    defaults = {
      json = "{\"Version\":\"2012-10-17\",\"Statement\":[]}"
    }
  }
  mock_data "aws_ssm_parameter" {
    defaults = {
      insecure_value = "ami-0123456789abcdef0"
    }
  }
  mock_resource "aws_s3_bucket" {
    defaults = {
      arn                         = "arn:aws:s3:::mock-bucket"
      bucket_regional_domain_name = "mock-bucket.s3.eu-central-1.amazonaws.com"
    }
  }
  mock_resource "aws_cloudfront_distribution" {
    defaults = {
      arn         = "arn:aws:cloudfront::123456789012:distribution/EMOCK"
      domain_name = "dmock.cloudfront.net"
    }
  }
  mock_resource "aws_cloudfront_key_group" {
    defaults = {
      id = "mock-key-group"
    }
  }
  mock_resource "aws_iam_openid_connect_provider" {
    defaults = {
      arn = "arn:aws:iam::123456789012:oidc-provider/token.actions.githubusercontent.com"
    }
  }
  mock_resource "aws_eip" {
    defaults = {
      public_ip = "203.0.113.10"
    }
  }
}

mock_provider "aws" {
  alias = "us_east_1"
  mock_resource "aws_acm_certificate" {
    defaults = {
      arn = "arn:aws:acm:us-east-1:123456789012:certificate/mock"
    }
  }
}

mock_provider "cloudflare" {}

variables {
  domain_name               = "example.com"
  cloudflare_zone_id        = "0123456789abcdef0123456789abcdef"
  alert_email               = "alerts@example.com"
  github_repository         = "my-org/files-io"
  state_bucket_name         = "files-io-tfstate-123456789012"
  cloudfront_public_key_pem = "-----BEGIN PUBLIC KEY-----\nMOCK\n-----END PUBLIC KEY-----\n"
}

run "plan_default_layout" {
  command = plan

  assert {
    condition     = output.frontend_url == "https://example.com"
    error_message = "Frontend should be served on the apex domain by default."
  }

  assert {
    condition     = output.api_url == "https://api.example.com" && output.download_url == "https://download.example.com"
    error_message = "API and download domains do not follow api./download. subdomains."
  }

  assert {
    condition     = module.ec2 != null && var.instance_type == "t4g.small"
    error_message = "Default instance type must stay t4g.small."
  }

  assert {
    condition     = aws_ssm_parameter.api["Shares__PublicBaseUrl"].value == "https://example.com/f/"
    error_message = "Share links must point at the frontend /f/ route."
  }

  assert {
    condition     = aws_ssm_parameter.api["ASPNETCORE_URLS"].value == "http://127.0.0.1:8080"
    error_message = "The API must listen on loopback only."
  }

  assert {
    condition = jsonencode({ for k, r in module.dns.record_hostnames : k => r }) == jsonencode({
      api      = "api.example.com"
      download = "download.example.com"
      frontend = "example.com"
    })
    error_message = "Expected Cloudflare records for the apex frontend, api. and download."
  }

  assert {
    condition     = alltrue([for r in values(module.dns.records) : r.proxied == false])
    error_message = "Records must be DNS-only: Cloudflare proxying breaks CloudFront signed URLs and Let's Encrypt."
  }

  assert {
    condition     = module.dns.records["frontend"].type == "CNAME" && module.dns.records["download"].type == "CNAME" && module.dns.records["api"].type == "A"
    error_message = "Frontend and download must be (flattened) CNAMEs to CloudFront, api an A record to the Elastic IP."
  }

  assert {
    condition     = module.dns.caa_record_count == 4
    error_message = "CAA records for Amazon and Let's Encrypt are missing."
  }

  assert {
    condition     = aws_ssm_parameter.api["Uploads__MaxFileSizeBytes"].value == "41943040"
    error_message = "API upload limit must default to 40 MiB."
  }

  assert {
    condition     = jsondecode(output.frontend_runtime_config).maxFileSizeBytes == 41943040
    error_message = "Frontend config.json must carry the same 40 MiB limit as the API."
  }

  assert {
    condition = jsonencode(module.cicd.trust_subjects) == jsonencode({
      plan     = ["repo:my-org/files-io:pull_request", "repo:my-org/files-io:ref:refs/heads/master"]
      infra    = ["repo:my-org/files-io:environment:dev-infrastructure"]
      backend  = ["repo:my-org/files-io:ref:refs/heads/master", "repo:my-org/files-io:environment:dev"]
      frontend = ["repo:my-org/files-io:environment:dev"]
    })
    error_message = "GitHub OIDC trust subjects changed unexpectedly."
  }
}

run "rejects_oversized_limit" {
  command = plan

  variables {
    max_file_size_bytes = 6000000000
  }

  expect_failures = [var.max_file_size_bytes]
}

run "plan_with_app_subdomain" {
  command = plan

  variables {
    frontend_subdomain = "app"
  }

  assert {
    condition     = output.frontend_url == "https://app.example.com" && module.dns.record_hostnames["frontend"] == "app.example.com"
    error_message = "frontend_subdomain is not applied."
  }
}

run "rejects_invalid_zone_id" {
  command = plan

  variables {
    cloudflare_zone_id = "filesio.dev"
  }

  expect_failures = [var.cloudflare_zone_id]
}

run "rejects_private_key_as_public_key" {
  command = plan

  variables {
    cloudfront_public_key_pem = "-----BEGIN PRIVATE KEY-----\nMOCK\n-----END PRIVATE KEY-----\n"
  }

  expect_failures = [var.cloudfront_public_key_pem]
}

run "rejects_x86_instance_type" {
  command = plan

  variables {
    instance_type = "t3.small"
  }

  expect_failures = [var.instance_type]
}

# Newer repositories receive sub claims with immutable owner/repository IDs.
run "oidc_subjects_with_immutable_ids" {
  command = plan

  variables {
    github_owner_id      = 123
    github_repository_id = 456
  }

  assert {
    condition = jsonencode(module.cicd.trust_subjects) == jsonencode({
      plan     = ["repo:my-org@123/files-io@456:pull_request", "repo:my-org@123/files-io@456:ref:refs/heads/master"]
      infra    = ["repo:my-org@123/files-io@456:environment:dev-infrastructure"]
      backend  = ["repo:my-org@123/files-io@456:ref:refs/heads/master", "repo:my-org@123/files-io@456:environment:dev"]
      frontend = ["repo:my-org@123/files-io@456:environment:dev"]
    })
    error_message = "ID-based OIDC subjects are not built as repo:owner@id/name@id:..."
  }
}

run "rejects_half_configured_github_ids" {
  command = plan

  variables {
    github_owner_id = 123
  }

  expect_failures = [var.github_repository_id]
}
