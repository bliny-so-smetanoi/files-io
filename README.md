# FilesIO

A simple and secure service for sharing temporary files. Upload a file, get a link, and the file
disappears after 24 hours.

**Live demo:** <https://filesio.dev>

FilesIO is a portfolio project that demonstrates AWS, .NET, Angular, infrastructure as code and
CI/CD. It is built for low traffic, with an emphasis on security, reproducibility and low running
cost rather than high availability.

## Features

- **Direct-to-S3 uploads.** The browser splits the file into parts and uploads them straight to a
  private S3 bucket through short-lived presigned URLs. File bytes never pass through the API.
- **Parallel, resumable parts.** Four parts are uploaded at a time, failed parts are retried with
  exponential backoff, and expired part URLs are refreshed automatically. The UI shows progress and
  speed and lets you cancel or retry.
- **Verified completion.** Before it returns a share link, the API checks with S3 that every part
  number, ETag and size matches what was declared.
- **Anonymous sharing by link.** Anyone with the high-entropy share token can download the file.
  Downloads go through CloudFront with signed URLs that last 5 minutes.
- **Automatic expiry.** Files expire 24 hours after the upload starts. The API enforces this itself,
  and S3 lifecycle rules then delete the objects and clean up abandoned multipart uploads.
- **Infrastructure as code.** Everything on AWS and the DNS records on Cloudflare are managed by
  Terraform, and GitHub Actions deploys with OIDC, without long-lived AWS keys.

## Architecture

```mermaid
flowchart LR
  B[Browser] -->|app| CF[CloudFront<br/>filesio.dev]
  CF -->|OAC| FS[(S3 frontend<br/>private)]
  B -->|HTTPS control API| NGX[EC2 t4g.small<br/>Nginx + Let's Encrypt]
  NGX --> API[ASP.NET Core API<br/>Docker]
  API --- DB[(SQLite<br/>encrypted EBS)]
  API -->|instance role| S3[(S3 files<br/>private)]
  B -->|presigned multipart PUT| S3
  B -->|signed GET| DCF[CloudFront<br/>download.filesio.dev]
  DCF -->|OAC| S3
  API --> CW[CloudWatch Logs]
  GH[GitHub Actions] -->|OIDC| ECR[ECR]
  GH -->|OIDC + SSM Run Command| NGX
  GH -->|OIDC| FS
```

| Host | What it serves |
|---|---|
| `filesio.dev` | Angular app (CloudFront → private S3 bucket) |
| `api.filesio.dev` | Control API (Elastic IP → Nginx → API container) |
| `download.filesio.dev` | File downloads (CloudFront with a trusted key group → private S3 bucket) |

Everything runs in `eu-central-1` (Frankfurt). The only exception is the CloudFront certificate,
which ACM requires in `us-east-1`. There is a single EC2 instance in a public subnet with no NAT
gateway, load balancer or managed database. The instance has no SSH access: it is administered
through SSM.

### How an upload works

```mermaid
sequenceDiagram
  participant B as Browser
  participant A as API
  participant S as S3
  B->>A: POST /api/uploads {fileName, size, contentType}
  A->>S: CreateMultipartUpload (generated object key)
  A-->>B: uploadId, uploadToken, partSize, partCount
  B->>A: POST /api/uploads/{id}/parts (Bearer uploadToken)
  A-->>B: presigned part URLs (15 min)
  par up to 4 parts in parallel
    B->>S: PUT part (Blob slice)
    S-->>B: ETag
  end
  B->>A: POST /api/uploads/{id}/complete [{partNumber, eTag}]
  A->>S: ListParts → verify → CompleteMultipartUpload → HeadObject
  A-->>B: shareToken, shareUrl, expiresAt
```

To download, the share page loads the file's metadata from `GET /api/files/{shareToken}`, then asks
`POST /api/files/{shareToken}/download` for a signed CloudFront URL and opens it in the browser. The
file streams straight from CloudFront and is never buffered in JavaScript.

More detail is in [docs/FILES_UPLOAD.md](docs/FILES_UPLOAD.md) and
[docs/implementation-plan.md](docs/implementation-plan.md).

## Tech stack

| Area | Technology |
|---|---|
| Backend | .NET 10, ASP.NET Core minimal APIs, AWS SDK for .NET (S3), EF Core + SQLite, xUnit |
| Frontend | Angular 22 (standalone components, signals, strict TypeScript), RxJS, Vitest |
| Infrastructure | AWS: EC2 (ARM64), S3, CloudFront, ACM, ECR, IAM, SSM, Secrets Manager, CloudWatch, Budgets |
| DNS | Cloudflare (DNS-only records, managed by Terraform) |
| IaC | Terraform ≥ 1.10, S3 remote state with native locking |
| Delivery | Docker (linux/arm64), Nginx, Let's Encrypt, GitHub Actions with OIDC |

## Repository layout

```text
FilesIoBackend/          .NET solution
  FilesIo/                 API host: endpoints, hosting, health checks, rate limiting
  FilesIo.Application/     upload/share logic, options, abstractions (no AWS SDK)
  FilesIo.Infrastructure/  S3 adapter, CloudFront/S3 URL signers, SQLite persistence
  tests/                   unit and integration tests
  Dockerfile
files-io-web/            Angular app (Home, About, share page)
infrastructure/
  bootstrap/               Terraform state bucket (run once)
  environments/dev/        root module, tfvars and backend examples
  modules/                 network, storage, iam, ec2, ecr, dns, acm, cloudfront, monitoring, budget, cicd
deploy/
  ec2/                     API deploy script, Nginx + TLS setup
  nginx/                   Nginx site template
  scripts/                 SSM helper, frontend deploy, signing-key upload
.github/workflows/       ci, infrastructure, backend, frontend
docs/                    design notes, Terraform and deployment guides
```

## Local development

### Prerequisites

- .NET SDK 10
- Node.js with npm 11 (the version is pinned in `packageManager`)
- Docker, for the S3 emulator tests and for building the image
- An S3-compatible endpoint. Local development uses `http://localhost:9000` with path-style
  addressing, a bucket named `filesio-local` and credentials from the default AWS chain (for
  example `AWS_ACCESS_KEY_ID` / `AWS_SECRET_ACCESS_KEY`). For browser uploads the endpoint's CORS
  must allow `PUT` from `http://localhost:4200` and expose the `ETag` header.

### Backend

```bash
cd FilesIoBackend
dotnet restore
dotnet run --project FilesIo          # http://localhost:5041
```

The Development profile ([appsettings.Development.json](FilesIoBackend/FilesIo/appsettings.Development.json))
stores SQLite at `data/filesio.dev.db`, uses S3 presigned GET URLs for downloads instead of
CloudFront, and allows CORS from `http://localhost:4200`. EF Core migrations are applied on startup.
[FilesIo.http](FilesIoBackend/FilesIo/FilesIo.http) contains ready-made requests for every endpoint.

### Frontend

```bash
cd files-io-web
npm ci
npm start                             # http://localhost:4200
```

The API address and the client-side size limit come from
[public/config.json](files-io-web/public/config.json), which is loaded at runtime. That way one build
works in any environment, and the deploy workflow just rewrites this file.

### Tests

```bash
# backend: unit + API integration tests
cd FilesIoBackend && dotnet test

# backend: real S3 adapter against the Versity S3 Gateway emulator (needs Docker)
FILESIO_S3_EMULATOR_TESTS=1 dotnet test

# frontend
cd files-io-web && npx ng test --watch=false && npx ng build
```

The emulator tests prove the multipart flow and SigV4 signing, but not IAM, CORS or CloudFront
signing. Those are only verified against real AWS.

## Configuration

The API uses standard ASP.NET Core configuration, so every key can be set through an environment
variable with `__` as the separator (for example `Uploads__MaxFileSizeBytes`). In AWS, non-secret
values come from SSM Parameter Store and the CloudFront private key comes from Secrets Manager.

| Key | Default | Purpose |
|---|---|---|
| `ConnectionStrings:FilesIo` | `Data Source=/data/filesio.db` | SQLite database (upload sessions and file records) |
| `Uploads:MaxFileSizeBytes` | `41943040` (40 MiB) | Maximum file size |
| `Uploads:PartSizeBytes` | `16777216` (16 MiB) | Multipart part size |
| `Uploads:PartUrlLifetime` | `00:15:00` | Lifetime of presigned part URLs |
| `Uploads:SessionLifetime` | `06:00:00` | How long an unfinished upload may stay active |
| `Uploads:FileLifetime` | `1.00:00:00` | Logical file lifetime (24 h) |
| `Uploads:MaxActiveSessions` | `200` | Limit on concurrent uploads |
| `Shares:PublicBaseUrl` | — | Base of share links, e.g. `https://filesio.dev/f/` |
| `Shares:DownloadUrlLifetime` | `00:05:00` | Maximum lifetime of signed download URLs |
| `Storage:BucketName`, `Storage:Region` | —, `eu-central-1` | Files bucket |
| `Storage:ServiceUrl`, `Storage:ForcePathStyle` | — | S3-compatible endpoint for local development |
| `Downloads:Mode` | `CloudFront` | `CloudFront`, or `S3Presigned` for local development only |
| `Downloads:CloudFrontDomain`, `Downloads:CloudFrontKeyPairId` | — | Download distribution and public key ID |
| `Downloads:CloudFrontPrivateKeySecretId` | — | Secrets Manager ID of the signing key (never stored in Terraform) |
| `Cors:AllowedOrigins` | — | Exact frontend origins |
| `ReverseProxy:KnownProxies` / `KnownNetworks` | — | Trusted proxies for forwarded headers |
| `RateLimiting:*PerMinute` | 10 / 240 / 60 | Per-IP limits for initiate, upload and file endpoints |

The frontend's `config.json` holds `apiBaseUrl` and `maxFileSizeBytes`. It contains no secrets.

## API

| Method | Route | Purpose |
|---|---|---|
| `POST` | `/api/uploads` | Validate the file and start a multipart upload |
| `POST` | `/api/uploads/{id}/parts` | Issue presigned URLs for the requested part numbers |
| `POST` | `/api/uploads/{id}/complete` | Verify the parts and complete the upload |
| `DELETE` | `/api/uploads/{id}` | Abort an unfinished upload |
| `GET` | `/api/files/{shareToken}` | File name, size, type and expiry |
| `POST` | `/api/files/{shareToken}/download` | Short-lived signed download URL |
| `GET` | `/health/live`, `/health/ready` | Liveness; readiness (includes storage) |

Mutating upload endpoints require `Authorization: Bearer <uploadToken>`. Errors are returned as RFC
9457 problem details: 400 for invalid input, 401 when the token is missing, 404 for an unknown
token, 409 for an invalid state, 410 for an expired file, 429 when rate-limited, and sanitized 5xx
responses for upstream failures.

```bash
curl -X POST https://api.filesio.dev/api/uploads \
  -H 'Content-Type: application/json' \
  -d '{"fileName":"report.pdf","size":20971520,"contentType":"application/pdf"}'
```

## Deployment

The full procedure, from the state bucket to the first apply, TLS, GitHub setup, rollback, key
rotation and destroy, is in [docs/deployment.md](docs/deployment.md). Design decisions for the
Terraform code are in [docs/TERRAFORM.md](docs/TERRAFORM.md). In short:

1. `infrastructure/bootstrap`: create the remote-state bucket (local state, run once).
2. Generate the CloudFront signing key pair outside the repository.
3. `infrastructure/environments/dev`: fill in `dev.tfvars`, then run
   `terraform plan -var-file=dev.tfvars -out=tfplan` and apply the reviewed plan.
4. Upload the private key to Secrets Manager and set up Nginx TLS with
   [deploy/scripts](deploy/scripts) and [deploy/ec2](deploy/ec2).
5. Copy the Terraform outputs into GitHub variables and secrets, then push to `master`.

### CI/CD

| Workflow | Trigger | What it does |
|---|---|---|
| [ci.yml](.github/workflows/ci.yml) | every PR and push to `master` | .NET build/test + vulnerable-package check, Angular Prettier check/test/`npm audit`/build, Terraform fmt/validate/offline test, ShellCheck |
| [infrastructure.yml](.github/workflows/infrastructure.yml) | changes under `infrastructure/**` | Read-only plan; apply of the exact saved plan after approval |
| [backend.yml](.github/workflows/backend.yml) | backend changes | arm64 image tagged with the commit SHA → ECR → deploy over SSM, health check, automatic rollback |
| [frontend.yml](.github/workflows/frontend.yml) | frontend changes | Hashed assets first, then `config.json` and `index.html`, targeted CloudFront invalidation |

Each workflow assumes its own least-privilege IAM role through GitHub OIDC. The roles trust only
specific branches or protected environments. Third-party actions are pinned to commit SHAs.

## Security

- Both buckets are private, with Block Public Access, BucketOwnerEnforced, SSE-S3 encryption and
  HTTPS-only policies. CloudFront reads them through Origin Access Control.
- Object keys are derived from a SHA-256 hash of the share token, so file names never become paths.
  Files are stored as `application/octet-stream` and served with `Content-Disposition: attachment`.
- Upload tokens are stored only as hashes. Tokens, presigned URLs and file names are never logged.
- The EC2 instance requires IMDSv2, its security group allows only 80/443, and it has no SSH. IAM
  policies are scoped to individual buckets, prefixes, secrets and repositories.
- The frontend is served with CSP and HSTS headers. The CORS rules on the API and on S3 allow only
  the exact frontend origin.

## Costs

A rough estimate for low traffic in `eu-central-1` is **about USD 21–23 per month**: EC2 t4g.small
(~14), the public IPv4 address (~3.65), 20 GB of EBS (~1.9), plus small amounts for Secrets Manager,
CloudWatch, S3, CloudFront and ECR. Cloudflare DNS is free. CPU credits are set to `standard`, so
there are no T4g surplus charges. Budget alerts notify you but do not stop spending. Abuse traffic
(S3 PUTs and egress) is the main cost risk. See the cost section of
[docs/deployment.md](docs/deployment.md#7-cost-estimate-eu-central-1-low-traffic-unverified-list-prices).

## Known limitations

- **Single instance, no high availability.** Per-upload locking is in-process, so the API must run
  as exactly one instance.
- **SQLite lives on the instance's EBS volume and is not backed up.** If the instance is replaced,
  active uploads and share records are lost (the files themselves expire within a day anyway).
- **No malware scanning.** Uploaded files are untrusted, and the UI says so.
- **Anonymous access.** Possession of a link grants access. Rate limits, a 40 MiB size cap and
  bounded sessions reduce abuse, but a presigned part URL cannot limit the body size, so an
  oversized part is only rejected at completion, after it has already been stored and transferred.
- **Expiry is measured from when the upload starts**, not when it completes. S3 lifecycle deletion is
  asynchronous, so an object can stay in the bucket for up to about 48 hours, but the API refuses to
  serve it after 24.
- **Reloading the page during an upload loses it.** The upload token lives only in memory, and the
  page warns before you leave.
- **Emulators don't prove everything.** IAM, CORS and CloudFront signing are only verified against
  real AWS.

## Documentation

- [docs/deployment.md](docs/deployment.md): AWS deployment, GitHub setup, rollback, troubleshooting
- [docs/TERRAFORM.md](docs/TERRAFORM.md): infrastructure design
- [docs/FILES_UPLOAD.md](docs/FILES_UPLOAD.md): upload and download design
- [docs/implementation-plan.md](docs/implementation-plan.md): decisions, deviations, risks and progress checklist
