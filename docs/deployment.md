# FilesIO — AWS deployment (Terraform + GitHub Actions)

> Status: the configuration is **written and statically verified, not deployed**. `terraform fmt`,
> `init -lockfile=readonly`, `validate` and an offline mocked `terraform test` pass for both roots.
> No `terraform plan` against a real account and no `apply` have been run. Every command below that
> creates resources needs the account owner's explicit go-ahead.

## 1. What gets created

```mermaid
flowchart TD
  Browser --> CF[CloudFront frontend\nexample.com]
  CF -->|OAC| Front[S3 frontend - private]
  Browser -->|HTTPS| NGX[EC2 t4g.small\nNginx + Let's Encrypt]
  NGX -->|127.0.0.1:8080| API[API container\nSQLite on EBS]
  API -->|instance role| Files[S3 files - private]
  Browser -->|presigned multipart PUT| Files
  Browser -->|signed GET| DCF[CloudFront downloads\ndownload.example.com]
  DCF -->|OAC| Files
  API --> SM[Secrets Manager\nsigning key]
  API --> SSMP[SSM Parameter Store\nnon-secret config]
  API --> CW[CloudWatch Logs]
  GL[GitHub Actions] -->|OIDC| ECR[ECR]
  GL -->|OIDC + SSM Run Command| NGX
  GL -->|OIDC| Front
```

| Root / module | Contents |
|---|---|
| `infrastructure/bootstrap` | State bucket: versioning, SSE-S3, public access block, TLS-only policy, `prevent_destroy`, 90-day noncurrent version expiry. Local state. |
| `environments/dev` | Root wiring (AWS + Cloudflare providers), Secrets Manager secret (metadata only), SSM config parameters |
| `modules/network` | VPC, 1 public subnet, IGW, route table; default SG locked down. **No NAT** |
| `modules/storage` | `frontend` + `files` buckets: BPA, BucketOwnerEnforced, SSE-S3, lifecycle (files: expire 1 day + abort MPU 1 day), CORS `PUT` + expose `ETag` |
| `modules/iam` | EC2 role: files bucket `files/*` object actions + `ListBucket`, one secret, one SSM path, one log group, pull from one ECR repo, SSM core |
| `modules/ec2` | AL2023 arm64, IMDSv2 (hop 2), 20 GB gp3 encrypted, standard CPU credits, EIP, SG 80/443 in, 80/443 out, no SSH |
| `modules/ecr` | Immutable tags, scan on push, keep 5 images |
| `modules/dns` | Cloudflare DNS records (DNS-only, never proxied): apex frontend CNAME (flattened) and `download` CNAME to CloudFront, `api` A record to the EIP, CAA for Amazon + Let's Encrypt |
| `modules/acm` | us-east-1 certificate for frontend + download names (no wildcard), DNS validation records in Cloudflare |
| `modules/cloudfront` | Shared OAC, frontend distribution + SPA rewrite function + security headers (CSP/HSTS), download distribution with trusted key group, bucket policies |
| `modules/monitoring` | Log group (7 days), SNS email topic, CPU / CPU-credit / status-check (auto-recover) / API-error alarms |
| `modules/budget` | Monthly cost budget with 50 / 80 % actual and 100 % forecast emails |
| `modules/cicd` | GitHub OIDC provider + `plan` (read-only), `infra`, `backend`, `frontend` roles, each trusting exact `sub` claims (branch or protected environment) |

## 2. Prerequisites

- Registered domain. **Required** — there is no HTTPS without it. This project uses `filesio.dev`, registered with
  **Cloudflare Registrar**, which requires Cloudflare DNS, so DNS is managed with the Cloudflare provider (no Route 53).
  `.dev` is on the HSTS preload list: browsers only ever use HTTPS for it (all endpoints here are HTTPS).
- **Cloudflare API token**: My Profile → API Tokens → Create Token → template *Edit zone DNS*, *Zone Resources* =
  only `filesio.dev`. It is a secret: set it as `$env:CLOUDFLARE_API_TOKEN` in the shell that runs Terraform and as the
  GitHub secret `CLOUDFLARE_API_TOKEN`; never put it in tfvars, code or chat. The **zone ID** (domain → Overview → API)
  is not secret and goes to `cloudflare_zone_id` in tfvars.
- AWS account with MFA on root; an admin identity via IAM Identity Center for the first apply.
- Locally: Terraform ≥ 1.10 (tested with 1.17.2), AWS CLI v2, Session Manager plugin, OpenSSL, jq.

```powershell
aws configure sso --profile files-io
aws sso login --profile files-io
$env:AWS_PROFILE = "files-io"; $env:AWS_REGION = "eu-central-1"
aws sts get-caller-identity
```

## 3. First deployment (manual, once)

1. **State bucket** (local state; keep `bootstrap/terraform.tfstate` private and backed up):
   ```bash
   cd infrastructure/bootstrap
   terraform init && terraform plan -out=bootstrap.tfplan
   terraform apply bootstrap.tfplan          # needs approval
   terraform output -raw state_bucket
   ```
2. **Signing key pair** (outside the repository):
   ```bash
   openssl genrsa -out cloudfront-private.pem 2048
   openssl rsa -in cloudfront-private.pem -pubout -out cloudfront-public.pem
   ```
3. **Configure** `environments/dev`: copy `backend.hcl.example` → `backend.hcl` and
   `terraform.tfvars.example` → `dev.tfvars` (domain, `cloudflare_zone_id`, alert email, public key, GitHub repository
   and its numeric `github_owner_id` / `github_repository_id`, state bucket, `max_file_size_bytes`). Use `dev.tfvars`, not
   `terraform.tfvars`: `terraform test` auto-loads `terraform.tfvars` and the real values would change the offline tests.
   Newer GitHub repositories issue OIDC `sub` claims with immutable IDs (`repo:owner@ID/name@ID:...`); with the IDs set
   the roles trust exactly that form (check CloudTrail `AssumeRoleWithWebIdentity` errors if a workflow cannot assume a role).
4. **Plan and apply** (the first apply must be local: the GitHub OIDC roles do not exist yet):
   ```bash
   cd infrastructure/environments/dev
   $env:CLOUDFLARE_API_TOKEN = "<token>"                  # PowerShell; bash: export CLOUDFLARE_API_TOKEN=...
   terraform init -backend-config=backend.hcl
   terraform plan -var-file=dev.tfvars -out=tfplan && terraform show tfplan   # review: no unexpected replacements
   terraform apply tfplan                                 # needs approval
   ```
   ACM validation records are written to Cloudflare in the same apply; validation usually takes a few minutes
   (timeout 45 min). Records must stay DNS-only (grey cloud): enabling the Cloudflare proxy breaks ACM validation,
   CloudFront signed URLs and the Let's Encrypt HTTP-01 challenge.
5. **Confirm the SNS email** subscription (alarms) — budget emails need no confirmation.
6. **Upload the private key** (never through Terraform):
   ```bash
   bash deploy/scripts/upload-signing-key.sh "$(terraform output -raw secret_arn)" cloudfront-private.pem
   ```
7. **TLS for the API** (after `api.<domain>` resolves to the EIP; check `cloud-init status --wait` via Session Manager first):
   ```bash
   bash deploy/scripts/ssm-run.sh "$(terraform output -raw instance_id)" \
     --file deploy/nginx/files-io-api.conf.template \
     deploy/ec2/setup-nginx-tls.sh api.example.com    # optional 2nd argument: ACME contact email
   ```
8. **GitHub** (repository Settings):
   - **Variables** (Actions → Variables): every key of `terraform output github_variables`
     (`AWS_ROLE_ARN_PLAN/_INFRA/_BACKEND/_FRONTEND`, `ECR_REPOSITORY_URL`, `API_INSTANCE_ID`, `API_BASE_URL`,
     `FRONTEND_BUCKET`, `FRONTEND_DISTRIBUTION_ID`, `MAX_FILE_SIZE_BYTES`) plus `TF_STATE_BUCKET` and `FRONTEND_URL`.
     None of these are secrets.
   - **Secrets**: `TF_VARS` (full content of `dev.tfvars`; CI writes it to `terraform.tfvars`), `TF_PLAN_PASSPHRASE` (random, ≥ 32 chars;
     encrypts the saved plan artifact), `CLOUDFLARE_API_TOKEN` (used by the plan and apply jobs; PR plans from
     branches of this repository can read it, so only trusted collaborators should have write access).
   - **Environments**: `dev` and `dev-infrastructure`, each with *required reviewers* and
     *deployment branches = master only*. The OIDC roles trust these environment names exactly.
   - **Branch protection** on `master` (PR + passing CI required).
9. Merge to `master`: the workflows build and deploy the API image and the frontend.

## 4. Workflows (`.github/workflows`)

| Workflow / job | Trigger | OIDC subject → AWS role |
|---|---|---|
| `ci.yml`: backend, frontend, terraform (fmt/validate/mocked test), shellcheck | every PR and push to master | none |
| `infrastructure.yml` → `plan` (no lock, summary only, encrypted plan artifact on master) | PR / push to master touching `infrastructure/**`, manual | `pull_request` or `ref:refs/heads/master` → plan (read-only) |
| `infrastructure.yml` → `apply` (exact saved plan) | after plan on master, approval on `dev-infrastructure` | `environment:dev-infrastructure` → infra |
| `backend.yml` → `image` (buildx linux/arm64, tag = commit SHA, skipped if present) | push to master touching backend | `ref:refs/heads/master` → backend |
| `backend.yml` → `deploy` (SSM → `deploy-api.sh`, health check, auto rollback, external `/health/ready`) | after image; manual with `image_tag` = rollback | `environment:dev` → backend |
| `frontend.yml` → `deploy` (hashed assets, then `config.json` + `index.html`, invalidate 3 paths) | push to master touching frontend, manual | `environment:dev` → frontend |

Third-party actions are pinned to commit SHAs. Fork PRs get no OIDC token and skip the plan job.

## 5. Rollback

- **API**: automatic on failed health check. Manual: run the *Backend* workflow with `image_tag = <old commit SHA>`, or
  `ssm-run.sh <instance> deploy/ec2/deploy-api.sh <ecr-url>:<old-sha>` (ECR keeps the last 5 images).
  Caveat: EF Core migrations run on startup; rolling back across a schema change needs a compatible
  migration (none exist beyond the initial one yet).
- **Frontend**: re-run the *Frontend* workflow of an older commit (Actions → run → Re-run all jobs). Old hashed assets are not deleted, so
  cached pages keep working. Clean very old assets manually if the bucket grows.
- **Infrastructure**: revert the commit and apply the new plan. Never edit or delete state by hand.

## 6. Signing key rotation

1. Generate a new pair; add the new public key as a second `aws_cloudfront_public_key` in the key group (code change), apply.
2. Upload the new private key, update the `Downloads__CloudFrontKeyPairId` parameter, redeploy the API.
3. After the longest URL lifetime (5 min), remove the old public key and apply.

## 7. Cost estimate (eu-central-1, low traffic, unverified list prices)

| Item | ≈ USD/month |
|---|---|
| EC2 t4g.small on-demand (standard credits) | 14.0 |
| Public IPv4 (Elastic IP) | 3.65 |
| EBS gp3 20 GB | 1.9 |
| Secrets Manager (1 secret) | 0.40 |
| CloudWatch logs (7 days), 6 alarms | 0.5–1 |
| S3, CloudFront, ECR (small volumes) | 0.5–2 |
| **Total** | **≈ 21–23** (+ domain, tax, traffic; Cloudflare DNS is free) |

Budget alerts never stop spending. Main risk is abuse traffic (S3 PUT/egress, CloudFront); the 40 MiB
upload limit (`max_file_size_bytes`) bounds the size of each accepted file, but a presigned part URL cannot
bind the body size, so oversized parts are only rejected at completion. Check
https://calculator.aws/ and Billing. Stopping the instance does not stop EIP/EBS charges.

## 8. Destroy

```bash
terraform plan -destroy -out=destroy.tfplan && terraform show destroy.tfplan
terraform apply destroy.tfplan     # needs approval
```
With `force_destroy = false`, empty the buckets and ECR first. CloudFront disabling takes minutes.
The secret stays recoverable for 7 days. The state bucket, the domain and the Cloudflare zone are not removed (Terraform deletes only its own records). Afterwards check Billing for EIPs, volumes, snapshots, log groups and secrets.

## 9. Troubleshooting

| Symptom | Check |
|---|---|
| CloudFront 403 on download | URL expired, wrong `Key-Pair-Id`, key group, OAC, files bucket policy `SourceArn` |
| Upload: "no ETag" in UI | S3 CORS `ExposeHeaders: ETag`, exact frontend origin |
| Upload blocked in browser console | CSP `connect-src` must contain the files bucket regional domain |
| API fails to start | `aws logs tail /files-io/dev/api`; missing secret value (step 6), parameters under `/files-io/dev/api` |
| SSM command never runs | instance role, `aws ssm describe-instance-information`, outbound 443 |
| `exec format error` | image not built for `linux/arm64` |
| State lock held | wait for the other job; `force-unlock` only when no Terraform run is active |
