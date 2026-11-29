# FilesIO — implementation instructions for Claude Code

## 1. Mission and constraints
Build FilesIO (Files.io), a portfolio-grade temporary file-sharing application demonstrating AWS, .NET, Angular, infrastructure as code and CI/CD skills. This is a low-traffic demonstration, not a public production-scale service. Prefer simplicity, security, reproducibility and low recurring cost over high availability.

Previously established project decisions: AWS Frankfurt (`eu-central-1`); single EC2 `t4g.small` ARM64 with Elastic IP; Docker, Nginx and ASP.NET Core API; no database; `IMemoryCache`; private S3 storage; Angular frontend on S3 + CloudFront; browser-direct multipart upload with presigned URLs; Terraform; automatic file expiration after one day. Do not introduce EKS, ECS, NAT Gateway, ALB, RDS, Redis or other paid infrastructure without approval.

Implementation defaults proposed here (not previously confirmed requirements): .NET 10, Angular 22, GitHub Actions, anonymous capability-based sharing, configurable file limit (40 MiB, confirmed by the user), 24-hour logical expiry, 16 MiB upload parts and four concurrent parts. Inspect existing code and diagrams before applying these defaults; flag conflicts and ask before changing established architecture. Verify toolchain availability and compatibility; do not silently downgrade versions.

## 2. Working rules
- Inspect repository, existing architecture diagrams and git status first. Preserve existing user changes and naming conventions.
- Implement in small vertical slices. Build, lint and test each slice before proceeding. Do not merely scaffold placeholders or claim unrun tests passed.
- Keep infrastructure and application configuration separate. Never commit credentials, private keys, signed URLs, Terraform state, `.env` or generated build artifacts.
- Do not run `terraform apply`, `destroy`, deploy to AWS, create billable resources or push commits without explicit approval. Generate plans and commands for review instead.
- Use official AWS SDKs and Terraform providers. Pin compatible dependencies and commit lockfiles. Prefer boring, maintainable code; no unnecessary microservices, CQRS frameworks or repositories for nonexistent databases.
- Document assumptions, security limitations, costs and tradeoffs in README. Maintain a checklist of completed and remaining work.

## 3. Target architecture
```mermaid
flowchart LR
  B[Browser] --> CF[CloudFront frontend]
  CF --> FS[Private S3 frontend bucket]
  B -->|HTTPS control requests| API[Nginx + ASP.NET Core on EC2 ARM64]
  API -->|IAM instance profile| S3[Private S3 files bucket]
  B -->|Presigned multipart PUT| S3
  B -->|Signed download URL| DCF[CloudFront downloads]
  DCF --> S3
  API --> CW[CloudWatch logs]
  CI[GitHub Actions OIDC] --> ECR[ECR]
  CI --> SSM[SSM deployment]
  SSM --> API
```
DNS: the domain `filesio.dev` is registered with Cloudflare Registrar (requires Cloudflare DNS), so DNS records are managed with the Cloudflare Terraform provider, DNS-only (not proxied); this replaces the earlier Route 53 decision (approved by the user). CloudFront certificates use ACM in `us-east-1`. API HTTPS terminates at Nginx using Let's Encrypt (proposed choice; ACM certificates for CloudFront do not automatically secure EC2). Domain names are configurable; chosen layout: `filesio.dev` (frontend), `api.filesio.dev`, `download.filesio.dev`. Use a single EC2 in a public subnet with an Internet Gateway, 20 GB encrypted gp3 EBS and Elastic IP. Restrict security groups to necessary HTTPS/HTTP; use SSM instead of public SSH. No high availability guarantee.

## 4. Repository layout
```text
CLAUDE.md
README.md
backend/
  src/FilesIO.Api/
  src/FilesIO.Application/
  src/FilesIO.Infrastructure/
  tests/FilesIO.UnitTests/
  tests/FilesIO.IntegrationTests/
frontend/
infrastructure/
  bootstrap/
  environments/dev/
  modules/{network,ec2,s3,cloudfront,iam,ecr,dns,observability}/
deploy/
  nginx/
  compose.yaml
.github/workflows/
docs/
```
Adapt to existing repository structure rather than creating duplicate projects. Keep application abstractions independent of AWS SDK; implement S3 operations in Infrastructure.

## 5. Backend (.NET 10)
Use ASP.NET Core Web API, dependency injection, async/await, CancellationToken, typed options with startup validation, AWS SDK for S3, structured logging, ProblemDetails, OpenAPI, health checks and rate limiting. Use IAM instance profile via default AWS credential chain in EC2; local development uses AWS profile or emulator. Never pass file bytes through API or Nginx. Do not use `IFormFile` for the primary upload flow.

### Proposed API contract
| Method | Route | Purpose |
|---|---|---|
| POST | /api/uploads | Validate file and initiate multipart upload |
| POST | /api/uploads/{id}/parts | Issue short-lived URLs for requested part numbers |
| POST | /api/uploads/{id}/complete | Verify parts and complete upload |
| DELETE | /api/uploads/{id} | Abort incomplete upload |
| GET | /api/files/{shareToken} | Return safe metadata and expiry |
| POST | /api/files/{shareToken}/download | Issue short-lived signed download URL |
| GET | /health/live | Liveness |
| GET | /health/ready | Readiness |

Initiation request: `fileName`, `size`, `contentType`. Response: `uploadId` (application identifier), `uploadToken` (secret capability), `partSize`, `expiresAt`. Parts request: `partNumbers`; response: array of `partNumber`, `url`, `expiresAt`. Completion request: array of `partNumber`, `eTag`; response: `shareToken`, `shareUrl`, `expiresAt`. Use a bearer upload capability on mutation endpoints, never trust client-supplied S3 key or AWS upload ID. Return 400 for invalid input, 404 for unknown capability, 409 for invalid state, 410 for known expiry, 429 for rate limit, and sanitized 5xx for upstream failures.

### Upload algorithm
1. Validate filename, declared size and content type. Generate cryptographically random opaque IDs/tokens; use generated S3 object keys, not filenames. CreateMultipartUpload with safe metadata and attachment disposition.
2. Store upload session in `IMemoryCache`: object key, AWS upload ID, capability hash, expected size, part size/count, state and expiration. Bound cache size and session lifetime. Use per-session synchronization for complete/abort; no global lock across network operations.
3. Presign only valid requested part numbers, in bounded batches. Use short URL TTL (default 15 min). S3 multipart rules: at most 10,000 parts, minimum 5 MiB except final part. Calculate part size from configured limits.
4. Browser slices file and uploads directly to S3. On completion, call ListParts (paginate), validate actual part numbers, ETags and byte sizes against expected total; do not rely on client claims. CompleteMultipartUpload with ordered parts. Verify final object via HeadObject; delete or quarantine unexpected objects. Handle retries and ambiguous completion outcomes by checking object state. Never return a share URL before successful verification.
5. Persist minimal immutable file metadata in S3 object metadata where possible, so completed shares survive API restart. Derive the object key from an unguessable share token or use a deterministic hash of it. Never expose upload capabilities or AWS credentials. Cache metadata only as an optimization. No DB. Active upload sessions may be lost on restart; document that the user must restart upload and lifecycle cleans orphaned parts. Do not claim durable resumability.
6. Download endpoint verifies object exists and logical expiry, then issues signed CloudFront URL. Use a trusted key group and securely provision signing key (e.g. SSM SecureString, not Terraform state). Limit URL TTL to remaining file lifetime. For local development only, allow S3 presigned GET as an explicit configuration mode. Serve as attachment, not executable inline content.

### Security and operational controls
- S3 Block Public Access, bucket owner enforced, encryption at rest, HTTPS-only bucket policy; CloudFront Origin Access Control (OAC) scoped to distribution ARN. IAM least privilege for API, deployment and CI roles.
- CORS: exact frontend origin; S3 allows required PUT/GET/HEAD (POST only if actually needed), required request headers, expose `ETag`; API allows only needed methods/headers. No wildcard credentials.
- Anonymous sharing is a proposed MVP: possession of a share token grants access. Use high-entropy tokens, rate limits, bounded active sessions and file size. Presigned URLs are bearer secrets; never log them. Declared size and post-upload verification do not prevent all malicious S3 transfer/storage costs; document residual abuse risk and keep demo access restricted if necessary.
- Sanitize filename for Content-Disposition; no user-controlled paths, HTML rendering or public bucket ACLs. No malware scanning in baseline; clearly warn that uploaded files are untrusted. Do not claim antivirus protection.
- Enforce 24-hour logical expiry independently of S3 lifecycle (lifecycle is asynchronous). Abort incomplete multipart uploads after one day; expire completed objects after one day. Disable versioning on temporary files bucket unless noncurrent version cleanup is explicitly configured. Never use temporary file bucket for Terraform state.
- Log correlation ID, operation, duration and outcome, not filenames/tokens/URLs. Add CloudWatch log retention (7 days proposed), alarms for errors and budget thresholds. Health endpoints must not expose secrets.

## 6. Frontend (Angular 22)
Use standalone components, strict TypeScript, Angular Router, HttpClient, RxJS and reactive forms. Keep styling lightweight and responsive; no heavy UI library unless already selected. Provide upload page and share/download page. Suggested feature layout: `core/api`, `features/upload`, `features/share`, `shared`.

Upload UI: file picker and drag/drop, filename/size, validation, progress, upload speed, retry/cancel, copy share link, expiry notice. Use explicit state machine: idle → initiating → uploading → completing → completed; error/cancel paths. Do not store secrets in localStorage or analytics. A refresh can lose the active session; explain this to users.

Upload service: slice `File` into Blob parts; upload using HttpClient with progress reporting and XHR backend where necessary (Fetch backend does not report upload progress). Use RxJS bounded concurrency (default 4), exponential backoff with jitter for transient failures, refresh expired part URLs through API, capture ETag response header and preserve its value. Aggregate progress by bytes, avoid double-counting retried parts. Cancel subscriptions/requests and call abort endpoint; handle race with completion. Never read entire file into an ArrayBuffer or base64. Complete only after every part succeeded. Use browser navigation to signed download URL rather than buffering download in JS. Do not log signed URLs.

Frontend config: environment-specific API base URL, no secrets. Build static output; upload to private S3. Cache hashed assets long-term, index.html short/no cache; CloudFront SPA fallback should apply only to frontend distribution, not downloads. Use rewrite for extensionless app routes or equivalent safe SPA routing.

## 7. Terraform
Use Terraform >=1.10 (compatible pinned release) and pinned AWS provider. Default region `eu-central-1`; aliased provider `us-east-1` for CloudFront ACM. Use modules with typed variables, outputs and consistent tags (`Project=FilesIO`, `Environment=dev`, `ManagedBy=Terraform`). No hardcoded account ID, domain or secrets.

Bootstrap separately: dedicated S3 remote state bucket with versioning, encryption, public access block, restricted IAM and native S3 lockfile (`use_lockfile=true`). Bootstrap starts with local state, then migrate deliberately; protect state bucket from accidental destruction. Do not store signing private key in Terraform variables/resources/state. Document external secret provisioning. State and plan files are sensitive.

Modules/resources:
- network: VPC, public subnet, IGW, route table, security group; no NAT.
- ec2: ARM64 Ubuntu or Amazon Linux compatible AMI (verify), `t4g.small`, encrypted 20 GB gp3, IMDSv2 required, EIP, IAM profile, SSM, cloud-init for Docker and deployment prerequisites. No app secrets in user data. Use ARM64-compatible packages and images.
- s3: private frontend and user-file buckets; lifecycle, CORS, encryption and scoped policies as above.
- cloudfront: frontend and download distributions with OAC, TLS, separate cache behaviors; trusted key group for downloads. Do not cache API responses or private error pages. Configure DNS aliases and ACM validation.
- iam/ecr: least-privilege instance role, ECR repo with lifecycle policy, CI OIDC role restricted to repository/branch or environment, separate deploy and infrastructure permissions.
- observability: CloudWatch retention, basic EC2 metrics and budget alert with configurable email/threshold. Avoid expensive default dashboards and verbose logs.

Outputs: frontend URL, API URL, download domain, ECR URL, instance ID, bucket names, distribution IDs. No secret outputs. Provide `terraform.tfvars.example` and backend config example. Run fmt, init, validate and plan when credentials are available; never claim plan is verified if credentials/domain are missing. Document cost drivers: EC2, public IPv4, EBS, S3, CloudFront, ECR, CloudWatch and possible T4g surplus CPU charges. No exact monthly guarantee; prior estimate for t4g.micro does not apply unchanged to t4g.small.

## 8. Docker, Nginx and deployment
Multi-stage .NET Dockerfile, ARM64 runtime image, non-root user, health check, minimal image, no build secrets. Docker Compose runs API and Nginx; API port internal only. Nginx forwards HTTPS requests to API, preserves required forwarded headers; configure ASP.NET trusted proxies explicitly. Set small request body limit for JSON control endpoints, timeouts, security headers and certificate renewal. Provide documented first-deploy TLS bootstrap and renewal procedure; do not assume certificate files exist before Nginx starts.

GitHub Actions is proposed; if repository already uses GitLab CI, preserve it and adapt OIDC/deploy steps. Workflows:
1. PR: restore/build/test .NET, Angular npm ci/lint/test/build, Terraform fmt/validate, dependency/security checks.
2. Infrastructure: plan on PR, manual approved apply using OIDC; never expose credentials or sensitive plans in public logs.
3. Backend: build ARM64 image with Buildx, tag immutable commit SHA, push ECR, deploy via SSM Run Command to EC2, pull image, compose up, check health. Roll back to previous image on failed health check. No public SSH or long-lived AWS keys.
4. Frontend: build, upload hashed assets first then index.html, invalidate only needed CloudFront paths; avoid deleting assets still referenced by cached pages. Document rollback.
Use environment protection and concurrency controls for deployment. Keep infra and application deployment independently runnable.

## 9. Testing and acceptance
Backend unit tests: validation, part sizing, token checks, expiration, state transitions, retries, invalid part lists and cancellation. Integration tests: API contracts and S3 multipart flow using emulator where supported; real AWS smoke tests only with approval, because emulators do not prove IAM, CORS, CloudFront or signing behavior. Frontend tests: progress, retry, cancellation, expired URLs, completion and share UI. End-to-end: upload small file and multi-part file, verify downloaded bytes/hash, test expiry, invalid token, wrong origin, unauthorized direct S3 access, interrupted upload, API restart and duplicate completion. Test ARM64 deployment and TLS renewal separately.

Definition of done: build/tests pass; private buckets verified; browser transfers bytes directly to S3; API memory does not scale with file size; completed share works after API restart; expiry enforced; orphan cleanup configured; Terraform reproducible; CI/CD documented; no secrets committed; known limitations explicitly recorded.

## 10. Execution order
1. Inspect existing repository/diagram and produce short implementation plan plus conflicts and assumptions.
2. Implement backend contracts, S3 adapter, cache sessions and unit/integration tests.
3. Implement Angular upload/download vertical slice; run locally against configured S3/emulator.
4. Add Docker/Nginx and local compose; verify end-to-end behavior.
5. Implement Terraform bootstrap and modules; validate without deploying.
6. Add CI/CD, security checks, observability and documentation.
7. Present deployment plan, expected cost drivers and commands for user approval; only then deploy if explicitly requested.

## 11. Documentation deliverables
README: purpose, architecture diagram, stack, quick start, environment variables, AWS prerequisites, deployment/rollback, API examples, cost considerations and limitations. `docs/architecture.md`: upload sequence, IAM boundaries, cache restart behavior, signed downloads and tradeoffs. `docs/deployment.md`: state bootstrap, DNS/certificates, secret provisioning, Terraform plan/apply/destroy, SSM, troubleshooting and cleanup (including nonempty buckets). Record decisions and unresolved questions rather than inventing requirements. Optional SQS/Lambda processing is outside baseline until a concrete asynchronous use case is approved.
