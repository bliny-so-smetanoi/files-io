# FilesIO — implementation plan

Status date: 2026-11-29. Source of requirements: `CLAUDE.md`.

## 0. Repository inspection (findings)

| Item | Found | Consequence |
|---|---|---|
| Root folder | Not a git repository | CI (Phase 5) needs one repo; decision needed (see Q1) |
| `FilesIoBackend/` | `FilesIo.sln` + one template project `FilesIo` (net10.0, OpenAPI 10.0.0), empty `ApplicationDbContext` | Reuse; add Application/Infrastructure/test projects next to it. Empty DbContext contradicts "no database" → removed |
| `files-io-web/` | Angular 22.3 + TS 6 + Vitest, standalone, **own git repo** with one commit and one uncommitted change (`app.html`) | Reuse as the frontend; preserve the uncommitted change |
| `infrastructure/` | Empty | Create bootstrap / environments / modules per CLAUDE.md |
| Diagrams | None in the repo | CLAUDE.md diagram is the only architecture source |
| Toolchain | .NET SDK 10.0.100 (runtime 10.0.0), Node 26.13, npm 11.20, Docker CLI 25 (**daemon not running**), git 2.47 | **Terraform and AWS CLI not installed**; S3-emulator tests cannot run until Docker Desktop is started |

Naming: the existing code uses `FilesIo` (not `FilesIO`). To follow "preserve naming conventions" and "adapt to existing structure", the backend stays in `FilesIoBackend/` and new projects are named `FilesIo.*`. The existing `FilesIo` project becomes the API host (equivalent of `FilesIO.Api`).

```text
FilesIoBackend/
  FilesIo.sln
  FilesIo/                         # API host (existing project)
  FilesIo.Application/             # domain + use cases, no AWS SDK
  FilesIo.Infrastructure/          # S3 + CloudFront adapters
  tests/FilesIo.UnitTests/
  tests/FilesIo.IntegrationTests/
files-io-web/                      # Angular app (existing)
infrastructure/{bootstrap,environments/dev,modules/*}
deploy/{nginx,compose.yaml}
.github/workflows/
docs/
```

## 1. Phase 1 — Backend (.NET 10)

Slices, each built and tested before the next:

1. **Solution restructure**: add projects, remove `ApplicationDbContext`, drop `UseHttpsRedirection` (TLS terminates at Nginx), pin packages, `.gitignore`.
2. **Application layer** (no AWS types):
   - Abstractions: `IObjectStorage` (create/list/complete/abort multipart, presign part, head, delete, ping), `IDownloadUrlSigner`.
   - Options with startup validation: `UploadOptions` (max size 40 MiB, part size 16 MiB, max parts per URL batch, part URL TTL 15 min, session lifetime, max active sessions, file lifetime 24 h), `ShareOptions` (public share URL base).
   - Domain: `PartPlan` (part size/count calc within S3 limits: ≤10,000 parts, ≥5 MiB except last), `FileNameSanitizer`, `SecureTokens` (256-bit random, base64url, SHA-256 hash, constant-time compare), `UploadSession` + state machine (`Uploading → Completing → Completed`, `Aborted`, `Failed`) with per-session `SemaphoreSlim`.
   - `UploadSessionStore` on `IMemoryCache` (SizeLimit + `NeverRemove` priority gives a hard bound; absolute expiry = session lifetime).
   - `UploadService`: initiate, issue part URLs, complete (ListParts with pagination, verify part numbers/ETags/sizes, complete ordered, HeadObject verify, delete on mismatch, ambiguous-outcome check, idempotent duplicate completion), abort.
   - `FileShareService`: metadata from S3 object metadata (survives restart), logical expiry check (410), download URL with TTL ≤ remaining lifetime; metadata cached briefly.
   - Object key = `files/{hex(SHA-256(shareToken))}` — not reversible to the token, deterministic for lookup after restart.
   - Result/error type mapped to 400/404/409/410/429/5xx.
3. **Infrastructure layer**: `S3ObjectStorage` (AWSSDK.S3 v4, default credential chain, optional `ServiceUrl`/path-style for emulator), `CloudFrontDownloadUrlSigner` (canned policy, key from configuration/SSM — never Terraform), `S3PresignedDownloadUrlSigner` (explicit local-dev mode only).
4. **API host**: minimal API endpoints from the contract, bearer upload capability, ProblemDetails, OpenAPI (dev only), health checks (`/health/live`, `/health/ready` → S3 reachability), per-IP rate limiting (stricter on initiation), CORS with exact origins, forwarded headers with explicit known proxies, small request body limit, JSON console logging, correlation ID, no tokens/URLs/filenames in logs.
5. **Tests**: unit (validation, part sizing, tokens, expiry, state transitions, invalid part lists, duplicate completion, abort/complete race, cancellation) with an in-memory fake storage and `FakeTimeProvider`; integration (API contracts through `WebApplicationFactory` + fake storage; S3 multipart flow against an S3 emulator via Testcontainers — runs only when Docker is available, otherwise reported as skipped).

## 2. Phase 2 — Frontend (Angular 22)
`core/api` (typed client, config), `features/upload` (picker + drag/drop, explicit state machine, progress, speed, retry/cancel, copy link, expiry notice), `features/share` (metadata, download via browser navigation), `shared`. Upload engine: Blob slicing, `HttpClient` with **XHR backend** for upload progress, `mergeMap` concurrency 4, exponential backoff + jitter, re-request expired part URLs, capture `ETag`, byte-accurate progress without double counting, cancel → abort endpoint. Vitest unit tests for engine and components. Runtime config (`config.json`) for API base URL. Preserve the existing uncommitted `app.html` change (it will be replaced by the real layout — confirm).

## 3. Phase 3 — Docker and Nginx
Multi-stage Dockerfile (`linux/arm64` + `amd64` for local), non-root, healthcheck; `deploy/compose.yaml` (api internal only + nginx); Nginx TLS, security headers, 64 KB body limit, timeouts, forwarded headers, access log without request URI tokens; first-deploy TLS bootstrap (HTTP-01 with certbot webroot, Nginx starts with HTTP-only config until certs exist) and renewal timer. Local compose with an S3 emulator for end-to-end checks.

## 4. Phase 4 — Terraform
`bootstrap/` (state bucket, versioning, encryption, PAB, `prevent_destroy`, `use_lockfile=true`), `environments/dev/` (root module, `terraform.tfvars.example`, `backend.hcl.example`), modules: network, ec2 (AL2023 ARM64 via SSM parameter, IMDSv2, gp3 20 GB encrypted, EIP, cloud-init Docker), s3, cloudfront (frontend + downloads, OAC, key group, response-headers policy), iam (instance role, GitHub OIDC deploy/infra roles), ecr, dns, observability (log retention 7 days, alarms, budget). `fmt`/`validate` locally; `plan` only with credentials and domain. **No apply without approval.**

## 5. Phase 5 — CI/CD (GitHub Actions)
`ci.yml` (PR: dotnet build/test, npm ci/lint/test/build, terraform fmt/validate, dependency audit), `infra.yml` (plan on PR, manual approved apply via OIDC), `backend-deploy.yml` (Buildx ARM64, SHA tags, ECR push, SSM Run Command, health check, rollback), `frontend-deploy.yml` (hashed assets then `index.html`, targeted invalidation). Environment protection + concurrency groups.

## 6. Phase 6 — Testing and security
E2E (Playwright or scripted): small + multi-part upload, hash verification, expiry, invalid token, wrong origin, direct S3 access denied, interrupted upload, API restart, duplicate completion. Security review: IAM policy review, CORS, headers, log redaction, dependency audit. ARM64 deployment and TLS renewal tested separately (after approval).

## 7. Phase 7 — Documentation
`README.md` (purpose, diagram, quick start, env vars, prerequisites, deployment/rollback, API examples, costs, limitations, checklist), `docs/architecture.md`, `docs/deployment.md`.

## Missing requirements / open questions
- **Q1 Repository layout & git**: root is not a repo; `files-io-web` has its own repo. GitHub Actions workflows need a single monorepo (proposed: init root repo and import `files-io-web` history, or keep two repos with separate pipelines).
- **Q2 Domain** (resolved: `filesio.dev`, Cloudflare DNS): none supplied initially. Blocks ACM, CloudFront aliases, Route 53 and Let's Encrypt for the API. Without a domain only CloudFront default domains work for frontend/downloads and the API would have no trusted certificate (browser mixed-content block).
- **Q3 Share semantics**: unspecified — download limit (unlimited within 24 h assumed), single file per share (assumed), deletion by uploader (not in contract; not implemented), password protection (none).
- **Q4 Expiry anchor**: 24 h measured from upload **initiation** (S3 metadata is fixed at `CreateMultipartUpload`; re-stamping on completion needs a full `CopyObject`). Proposed and documented.
- **Q5 Session lifetime** for active uploads: proposed 6 h (configurable).
- **Q6 Abuse controls**: anonymous upload; proposal is rate limit + bounded sessions + optional allow-list/basic-auth on the demo frontend.
- **Q7 Content types**: no allow/deny list given; all accepted, stored as `application/octet-stream` with attachment disposition; declared type kept only as metadata.

## Conflicts between CLAUDE.md and FILES_UPLOAD.md (resolved)
| Topic | CLAUDE.md | FILES_UPLOAD.md | Chosen |
|---|---|---|---|
| Metadata | No DB, IMemoryCache | SQLite + EF Core recommended | SQLite (user request) |
| API contract | `/api/uploads` multipart | `/api/files/init-upload` single PUT + multipart ≥100 MiB | Existing multipart for all sizes |
| Share link | not specified | `/f/{id}` | `/f/{shareToken}` (opaque token, not a GUID) |
| Max size | 2 GiB | 5 GiB | **40 MiB = 41 943 040 bytes** (user decision; `Uploads:MaxFileSizeBytes`, Terraform `max_file_size_bytes`) |
| CI | GitHub Actions | GitLab CI | **GitHub Actions** (user decision) |
| Overwrite of a published object via reused part URL | — | must be prevented | Part URLs are only valid for the multipart upload ID; after completion they cannot change the object. Covered |

## Deviations from TERRAFORM.md (deliberate)
| TERRAFORM.md | Implemented | Why |
|---|---|---|
| IAM: `AmazonEC2ContainerRegistryReadOnly` | pull-only policy on one repository | least privilege |
| IAM: no `s3:ListBucket` | `ListBucket` on files bucket | API uses HeadBucket (readiness); without it HeadObject returns 403 instead of 404 |
| S3 CORS `PUT, POST, GET, HEAD`, headers `*` | `PUT`, `Content-Type`, expose `ETag` | downloads use CloudFront navigation; uploads only PUT |
| `docker run -p 127.0.0.1:8080:8080` | `--network host`, API bound to 127.0.0.1 | keeps the trusted proxy = loopback; port still never exposed |
| `AWS__Region`, `Storage__BucketName` env vars | config from SSM Parameter Store (`/files-io/dev/api/*`), keys as in the code (`Storage__Region`, …) | names in TERRAFORM.md do not match the code; config changes need no instance rebuild |
| apex + wildcard ACM certificate | explicit frontend + download names | avoids duplicate validation records |
| `for_each` over `domain_validation_options` | keys from static domain list | plan never depends on provider-computed keys (found by `terraform test`) |
| user-data starts nginx only | + dnf-automatic, data dir for UID 1654 | security updates, non-root container |
| no alarm actions | SNS email + EC2 auto-recover on system check | |
| default T4g credits (unlimited) | `standard` | no surplus credit charges |
| Route 53 hosted zone and alias records | Cloudflare DNS via `cloudflare/cloudflare` provider (~> 5.29), DNS-only records, apex CNAME flattening | domain `filesio.dev` bought at Cloudflare Registrar, which requires Cloudflare DNS (user decision, 2026-11-29) |
| no CSP | CSP/HSTS response headers; Angular critical-CSS inlining disabled | inline `onload` would violate CSP |

## Open items before the first apply
- Domain: **resolved** — `filesio.dev` (Cloudflare). Still needed: `cloudflare_zone_id` in tfvars and a zone-scoped `CLOUDFLARE_API_TOKEN`
- GitHub repository: `bliny-so-smetanoi/files-io` (monorepo, default branch `master`)
- SQLite on the root EBS volume: lost if the instance is replaced (AMI change is ignored; `termination_protection` available); no backup configured
- Presigned URLs signed with instance-role credentials can expire earlier than 15 min when the role session rotates; the frontend refreshes on 403
- The CI infra role can manage IAM roles named `files-io-dev-*` (including itself): protect `master` and the `dev-infrastructure` environment

## Architectural conflicts
- `CLAUDE.md` layout (`backend/src/FilesIO.Api`) vs existing `FilesIoBackend/FilesIo` → adapted to existing (above).
- Placeholder `ApplicationDbContext` vs "no database" → removed.
- `UseHttpsRedirection` in template vs TLS at Nginx → removed from API.
- Default Kestrel/ASP.NET request logging logs full paths, which contain share tokens → Microsoft.AspNetCore logs kept at Warning, custom request log omits path parameters.

## Technical risks
1. Presigned `UploadPart` URLs cannot bind the body size; a client can upload up to 5 GiB per issued URL during its TTL. Detected at completion (sizes verified, upload aborted) but storage/transfer cost is incurred until abort/lifecycle. Mitigated by short TTL, batch limits, rate limits; residual risk documented.
2. S3 lifecycle is asynchronous (objects may survive up to ~48 h); logical 24 h expiry is enforced in the API, CloudFront URL TTL never exceeds remaining lifetime.
3. In-memory sessions: restart loses active uploads; single instance only (no horizontal scaling).
4. Emulators (versitygw in the tests; MinIO no longer publishes public images) do not prove IAM, CORS, CloudFront signing; LocalStack now requires an account token. Real-AWS smoke tests need approval.
5. ARM64 image build: QEMU emulation in CI is slow; GitHub ARM runners preferred if available for the repo.
6. Let's Encrypt bootstrap on first deploy (chicken-and-egg with Nginx TLS config); renewal must reload Nginx.
7. CloudFront private key handling: must be created outside Terraform and stored in SSM SecureString; the public key is safe in Terraform.
8. Local .NET SDK 10.0.100 / runtime 10.0.0 lacks later servicing patches — recommend updating the SDK; Docker images will use the current patched 10.0 runtime.
9. Cost: public IPv4 (~USD 3.6/month), t4g.small, EBS, Route 53 zone, CloudFront/S3 egress if abused, possible T4g unlimited surplus credits.

## Checklist
- [x] Inspect repository and toolchain
- [x] Implementation plan
- [x] Phase 1 Backend — built with analyzers as errors; 125 unit + 28 API integration tests pass; vulnerable-package scan clean
  - [ ] S3 emulator tests (3) written but **not yet run**: start Docker Desktop, then `FILESIO_S3_EMULATOR_TESTS=1 dotnet test`
  - Decisions taken in Phase 1: expiry anchored at initiation (Q4); session lifetime 6 h (Q5); empty files rejected; objects stored as `application/octet-stream` + attachment (Q7); missing bearer token → 401; session capacity → 503 + Retry-After
  - Deferred: loading the CloudFront key from SSM at startup (Phase 3/4 wiring; currently `Downloads__CloudFrontPrivateKeyPem` env/config)
- [x] SQLite metadata store (requested in `FILES_UPLOAD.md`; replaces the `IMemoryCache` session store — **deviation from CLAUDE.md "no database", approved by the user**)
  - EF Core 10 + SQLite behind `IUploadRepository`; migrations in `FilesIo.Infrastructure/Persistence/Migrations`, applied at startup; WAL mode
  - Tables: `upload_sessions` (upload token stored only as SHA-256; share token kept until the completed session is cleaned up, ~10 min) and `files` (keyed by the one-way object key, no usable token)
  - Active uploads now survive an API restart; per-session locking is still in-process → **single API instance only**
  - `CleanupWorker` every 10 min: aborts expired multipart uploads, deletes finished sessions, purges file rows 2 days after expiry (410 → 404)
  - Deployment needs a persistent volume (`/data/filesio.db` on the encrypted EBS); back up or accept loss of active shares on volume loss
- [x] Phase 2 Frontend — upload + download vertical slice in `files-io-web` (25 Vitest tests, strict TS + strictTemplates, Prettier clean)
  - Kept the existing multipart API contract (`/api/uploads…`) rather than the `init-upload`/single-PUT contract from `FILES_UPLOAD.md`: one code path for all sizes; small files are a single part
  - Share route changed `/s/{token}` → `/f/{token}` to match `FILES_UPLOAD.md`
  - Runtime `public/config.json` (`apiBaseUrl`, `maxFileSizeBytes`), XHR backend for upload progress, separate interceptor-free HttpClient for S3
  - Not done: page-reload resume via IndexedDB (optional in `FILES_UPLOAD.md`), upload queue, ESLint (no linter configured in the project yet)
  - **Not verified end to end**: a real upload needs an S3 endpoint with CORS (`PUT` allowed, `ETag` exposed) — run an S3 emulator (versitygw) or real S3 first
- [~] Phase 3 Docker/Nginx — `FilesIoBackend/Dockerfile` (portable publish, arm64 runtime, non-root), host Nginx template + TLS bootstrap per TERRAFORM.md. **Image never built** (Docker daemon not running); no local compose yet
- [x] Phase 4 Terraform (per `TERRAFORM.md`) — bootstrap + `environments/dev` + 11 modules; `fmt -check`, `init -lockfile=readonly`, `validate` pass; `terraform test` with mocked providers: 4/4. **No real plan, no apply**
- [x] Phase 5 CI/CD — GitHub Actions: `ci.yml`, `infrastructure.yml`, `backend.yml`, `frontend.yml`; OIDC with 4 roles (plan read-only, infra, backend, frontend); actions pinned to SHAs; actionlint + ShellCheck clean. **Not run on GitHub yet**; monorepo question (Q1) still open
- See `docs/deployment.md` for the procedure, costs and destroy
- [ ] Phase 6 Testing/security
- [ ] Phase 7 Documentation
