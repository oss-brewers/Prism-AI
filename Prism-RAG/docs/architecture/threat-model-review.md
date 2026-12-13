# Threat-model review

**Level:** Advanced · **Status:** Review of 2026-12-07 (WP-9.10) — every module and host reviewed against the baseline of design document 07, section 5; findings fixed in code or recorded as open in `implementation/STATUS.md`

## In short

Design document 07, section 5, names fifteen threats (T1 to T15) and the mitigations the design gives each. This review went through the code module by module, from the routes and jobs each one exposes to the stores and services it reaches, and asked of every threat that applies: is the mitigation there, does a test prove it, and what is left. Thirteen findings were fixed in this work package; five stayed open, each with its reason, and one needed no action. Before release 1.0 four of the five were fixed (F12, F13, F15 and F18); the penetration test (F16) stays open. The security test suites that guard the result are listed at the end.

## How the review was done

For each module the review listed:

- **Entry points:** its routes (from the endpoint metadata the authorization matrix is generated from), its jobs and event handlers, and the ports it calls.
- **Assets:** the data and credentials it holds.
- **Threats:** the baseline threats that apply, in STRIDE terms where it helps (spoofing, tampering, repudiation, information disclosure, denial of service, elevation of privilege).
- **Mitigations:** where each is in the code, and which test proves it.
- **Findings:** a gap between the design and the code, or between the code and the threat. A finding is fixed here, or open with a reason.

Severity follows the usual scale: **high** (one workspace's data or a credential reachable by another, code execution), **medium** (a control missing that the design promises, a denial of service by one caller), **low** (defence in depth, hardening).

## Findings

| # | Area | Threat | Finding | Severity | Status |
|---|---|---|---|---|---|
| F1 | API host | T10 | The rate limits applied to `/api` only: the OpenAI-compatible API (`/openai`) and the MCP server (`/mcp`) had none | Medium | **Fixed**: `RateLimitingMiddleware.LimitedPrefixes`; both are the new inference class |
| F2 | API host | T10 | The inference limits of design 07 §6 (60 a minute per credential; 20 in flight per workspace) and the upload concurrency (8 per workspace) were not built | Medium | **Fixed**: `EndpointClass.Inference`, `WorkspaceConcurrencyMiddleware`, the settings `ratelimit.inference_per_minute`, `ratelimit.inference_concurrency_per_workspace`, `ratelimit.upload_concurrency_per_workspace`; completions, agent runs, retrieval, search apps and the external retrieval API declare the class |
| F3 | API host | T9, T10 | The public embed routes were partitioned by a hash of the `Authorization` header as sent, so a caller who varied an invalid header got a new window each time; and the table of windows was cleared whole at 100,000 partitions, so many callers could reset everyone's windows | Medium | **Fixed**: the partition is the credential the authentication accepted, else the address; one partitioned limiter lets idle partitions go one by one |
| F4 | API host | T7, T8 | No security headers on the API's responses: no content security policy, `X-Frame-Options`, `Referrer-Policy`, `Cross-Origin-*`, `Permissions-Policy` or HSTS; API answers could be cached by a shared proxy | Medium | **Fixed**: `SecurityHeadersMiddleware`, first in the pipeline, on every response class; `Cache-Control: no-store` on the API surfaces; HSTS outside development |
| F5 | Web client | T7 | The entry page's policy refused `blob:` addresses, which the client uses for avatars, audio, video, the file preview frame and documents opened in a tab | Low (a working feature blocked) | **Fixed**: `img-src`, `media-src`, `frame-src` take `blob:`; `worker-src 'self'` for the PDF viewer |
| F6 | API host | T8 | No cross-origin policy was configured: denial depended on the absence of the middleware | Low | **Fixed**: an explicit policy, empty by default (`PrismRag:Security:Cors:AllowedOrigins`), never with credentials |
| F7 | Knowledge | T6 | A container (Word, Excel, PowerPoint, e-book) was handed to the parsers without any limit on what it expands to: a decompression bomb, deep nesting or a forged directory reached the parser host | High | **Fixed**: `UploadInspector` expands every entry for real at upload, with limits on entries, expanded bytes, ratio and nesting (`PrismRag:Knowledge:Uploads`); refused with `upload.archive_rejected` |
| F8 | Knowledge, parsing | T6 | No pixel limit before decoding: a small image could declare a size whose decoding takes gigabytes | High | **Fixed**: the image's header is read at upload (`ImageHeader`, PNG, GIF, BMP, WebP, JPEG, TIFF) and refused past 100 million pixels with `upload.image_too_large`; the image parser and thumbnail renderer check the decoder's bounds before decoding |
| F9 | Knowledge | T6 | `IContentScanner` existed as a contract but nothing called it (FR-FILE-008) | Medium | **Fixed**: `ContentScanning` runs every enabled scanner after the content is stored under a temporary key and before it is kept; quarantine, record, audit; fail-closed by default; the `scanning.clamd` reference adapter |
| F10 | Plugins | T11 | The dynamic loader checked the hash of the entry assembly only: a dependency or native library in the plugin's folder was loaded unchecked | High | **Fixed**: every file the plugin loads from its folder must be on the allow-list (`DynamicPluginLoader.EnsureAllowed`) |
| F11 | Models, logs | T14 | `IRedactor` had no implementation (NFR-PRIV-005), and the redaction of logs covered secrets only | Medium | **Fixed**: `PatternRedactor` with eight pattern sets and the deployment's own patterns; applied to model calls and, by default, to logs |
| F12 | Identity, API host | T8 | The host's own Data Protection keys (session cookie, anti-forgery tokens, embed tokens, the external sign-in state) use the framework's default storage: not shared between API replicas and not persisted in a container, so a second replica rejects the first's embed tokens and a restart signs everyone out | Medium (availability; no confidentiality loss) | **Fixed** for release 1.0 (D-R1-01): the key ring is the table `host_data_protection_keys` (migration `HostKeyRing`), shared by every host under one application name and encrypted with the key-encryption key; production refuses to start without one (`HostKeyRingTests`, `StolenDatabaseTests`); the owner confirms the choice (`todo.md` D18) |
| F13 | Identity | T8 | The cookies do not carry the `__Host-` prefix, which would bind them to the host and HTTPS | Low | **Fixed** for release 1.0 (D-R1-07): where plain HTTP is not allowed every cookie the hosts issue takes the prefix and its rules (`HostCookies`); with `PrismRag:Security:AllowPlainHttp` (the owner kept the opt-in, `todo.md` D14) or in development the names stay unprefixed, and the .NET client reads the anti-forgery cookie under either name (`HostCookieTests`, `SecurityHeadersTests`) |
| F14 | Supply chain | T15 | The history scan with Gitleaks found 7 matches in 206 commits, all made-up keys in test files (the S3 documentation's example key pair, fake model keys, the scan target's own test data) | Low | **No action**: each is listed by fingerprint in `build/gitleaks-ignore.txt`; a new match fails `./build.ps1 scan -History` |
| F15 | Identity | T9 | PBKDF2 is not memory-hard as FR-ID-002 asks | Low | **Fixed** for release 1.0 (D-R1-08, owner decision D1): Argon2id at OWASP's minimum (19 MiB, two passes, one lane) through BouncyCastle; a PBKDF2 hash, or an Argon2id hash of a lower cost, is replaced at the next sign-in (`PasswordHasherTests`, `SignInHandlerTests`) |
| F16 | All | All | No independent penetration test has been run (NFR-SEC-017) | — | **Open**: the scope, the test tenant and the fix-and-retest cycle are in [Penetration test](../operate/penetration-test.md) |
| F17 | Outbound HTTP | T4 | The SSRF guard judged an IPv6 address by its own ranges only: the IPv4-compatible form (`::a.b.c.d`) and the NAT64 prefixes, which carry an IPv4 address a gateway reaches (the metadata address among them), passed; and an allowed IPv4-mapped address could not be connected to | Medium | **Fixed**: `SsrfGuard.IsPrivate` judges the embedded address; an allowed mapped address is reached over IPv4 |
| F18 | Retrieval | T10 | A retrieval over datasets whose embedding dimension has never been indexed answers 500: the search store's collection does not exist yet | Low (no data exposed; a server error for a valid request) | **Fixed** for release 1.0 (D-R1-02): every search store answers `CollectionNotFoundException` for a missing collection (`TCK-SEARCH`), and recall takes it for an empty result (`UnindexedDimensionTests`) |
| F19 | API host, web client | — | Found by the browser tier on the merge with WP-9.11: the new `Cross-Origin-Resource-Policy: same-origin` blocked the widget's script `/embed/v1.js`, which another site's page loads, so the widget never mounted | High (a feature broken) | **Fixed**: the embed scripts are `cross-origin`; `SecurityHeadersTests` covers the script and the widget page |

## Module by module

### API host and request pipeline (`PrismRag.Api`, `PrismRag.Infrastructure/Api`)

- **Entry points:** every route of the modules; `/openai/*`, `/mcp`, `/api/v1/external/*`; the web client's static files, entry page and public pages; `/health/*`; `/openapi/v1.json`.
- **Threats:** T7 (a response rendered as a page), T8 (cross-site requests, framing), T9 and T10 (floods), T1 (a route that forgets its check).
- **Mitigations:** every route declares what it requires or the architecture tests fail (`EndpointSecurityMetadata.Undeclared`); anti-forgery on every state-changing route a cookie could reach (`RequestProtection`); HTTPS for credentials outside development; problem details that never carry a stack trace; the security headers and policy (F4, F5, F6); rate limits per class and concurrency per workspace (F1 to F3); body limits per class (`RequestLimitsMiddleware`); forwarded headers from known proxies only.
- **Tests:** `SecurityHeadersTests`, `RateLimitHardeningTests`, `AuthorizationMatrixTests`, `ViewerEditorMatrixTests`, `IsolationSuiteTests` (with a session and with a key).

### Identity (`PrismRag.Identity`)

- **Entry points:** sign-in, registration, bootstrap, password reset, email confirmation, external sign-in, sessions, workspaces, members, invitations, API keys, embed tokens, account and workspace deletion jobs.
- **Assets:** password hashes, session records, API key and embed token hashes, external logins.
- **Threats:** T2 (stolen dump), T8 (session theft), T9 (stuffing and enumeration), elevation through a membership or role change.
- **Mitigations:** Argon2id hashes with rehash; lockout with one answer for every failure; server-side sessions under the cookie key's hash; API keys and tokens stored as SHA-256 and compared in constant time; reset and confirmation tokens single-use and hashed; external sign-in with PKCE, state and nonce in a sealed cookie; the last administrator kept.
- **Findings:** F12, F13, F15.
- **Tests:** `StolenDatabaseTests` (no usable credential in a dump: key secrets, embed tokens, session keys, passwords, stored secrets), the identity module's component tests.

### Platform (`PrismRag.Platform`)

- **Entry points:** settings, audit log, quotas, retention, exports, admin status, dead letters, outbound webhooks, secret rotation.
- **Threats:** T13 (audit tampering), T4 (outbound webhook addresses), elevation through a platform route.
- **Mitigations:** append-only audit with a hash chain and its verification route; platform routes for platform administrators only (`Platform_administration_routes__admit_platform_administrators_only`); outbound webhooks through the guarded client.
- **Findings:** none.

### Models (`PrismRag.Models`)

- **Entry points:** provider instances, model groups, the playground, the gateway used by every module.
- **Assets:** provider credentials (as secret references), usage.
- **Threats:** T4 (a user-supplied provider address), T14 (prompts in telemetry), T2.
- **Mitigations:** user-supplied endpoints through `SsrfGuard`; credentials in the secret store; content capture off by default with a workspace opt-in; redaction before telemetry.
- **Findings:** F11.

### Knowledge (`PrismRag.Knowledge`)

- **Entry points:** uploads (multipart and resumable), URL imports, the file manager, downloads and previews, chunks, metadata, quarantine listing.
- **Assets:** original documents and files, previews, the search index records.
- **Threats:** T6 (malicious upload), T4 (URL import), T7 (a document served as a page), T1.
- **Mitigations:** content sniffing that refuses executables; size and count limits; the container and image limits and the content scanning (F7 to F9); downloads with `Content-Disposition: attachment` and `nosniff`; previews in a sandboxed policy; URL import through a guarded client that pins the resolved address.
- **Findings:** F7, F8, F9.
- **Tests:** `UploadAbuseTests`, `ContentScannerTests`, `SsrfFixtureTests`.

### Ingestion and the parser host (`PrismRag.Ingestion`, `PrismRag.ParserHost`)

- **Threats:** T6 (a parser exploit), T10 (a document that never ends).
- **Mitigations:** native parsing in a supervised child process with memory and time limits; page and size limits per parser; the image parser's pixel check (F8).

### Retrieval and Conversations (`PrismRag.Retrieval`, `PrismRag.Conversations`)

- **Threats:** T1 (a dataset of another workspace named in a request), T3 (instructions in retrieved text), T7 (model output rendered as HTML), T10.
- **Mitigations:** mandatory `IndexScope` in every search; retrieved passages delimited as data under standing instructions; Markdown sanitised in the client; inference limits (F2).
- **Tests:** `PromptInjectionBaselineTests` (ten payloads), the web client's `MarkdownView` XSS fixture set (31 pieces).

### Agents and the sandbox (`PrismRag.Agents`, `PrismRag.SandboxExecutor`, sandbox plugins)

- **Threats:** T3 (an agent steered to act), T5 (code execution), T4 (HTTP nodes, tools, MCP servers), T12 (webhook spoofing).
- **Mitigations:** side-effect tools need configuration and may require approval; tools never see secrets of the platform or other workspaces; HTTP and MCP through the guarded client; Code nodes only through the sandbox port, with no network, mounts or secrets and resource limits; webhook signatures with timestamp tolerance and constant-time comparison.
- **Tests:** `SandboxEscapeTests` (with the escape fixture set), `PromptInjectionToolTests`, `SsrfFixtureTests`.

### Compilation and Memory (`PrismRag.Compilation`, `PrismRag.Memory`)

- **Threats:** T1, T3 (compiled artifacts and memories carry text written by a model from documents).
- **Mitigations:** workspace-owned tables with row-level security; memories scoped to their owner; compiled text delimited as data like any retrieved passage.
- **Findings:** none.

### Connectors and Channels (`PrismRag.Connectors`, `PrismRag.Channels`)

- **Threats:** T4 (a connector's address), T6 (a synced file), T12 (channel webhooks), T2 (OAuth tokens).
- **Mitigations:** connector credentials in the secret store; synced files through the content store, so the container and image limits and the scanners apply to them too; channel signatures verified by the plugin.

### MCP server, OpenAI-compatible and external retrieval APIs

- **Threats:** T1 (a tool or model naming another workspace's resource), T10.
- **Mitigations:** API keys only, with their workspace and scopes; every tool and route resolves its resources in the key's workspace; inference limits (F1, F2).
- **Tests:** `SurfaceIsolationTests`.

### Plugins (`PrismRag.Infrastructure/Plugins`)

- **Threats:** T11.
- **Mitigations:** compiled-in by default; dynamic loading off unless a folder is set; every file loaded from a plugin's folder on the allow-list (F10).
- **Tests:** `DynamicPluginLoaderTests`.

### Supply chain

- **Threats:** T15.
- **Mitigations:** locked packages, `./build.ps1 scan` (vulnerable packages, licences, committed secrets), images with SBOM and scan, signed releases; the history scan (F14).
- **Result on 2026-12-07:** `scan` found no vulnerable NuGet or npm package, no shipped npm package outside the permitted licences and no secret in a tracked file, so no dependency needed an update; `scan-history` found nothing beyond the seven reviewed fixtures.

## Suites that guard the result

| Suite | Tier | What it proves |
|---|---|---|
| `AuthorizationMatrixTests`, `ViewerEditorMatrixTests` | Security | Every route answers every principal as the role matrix predicts |
| `IsolationSuiteTests`, `SurfaceIsolationTests` | Security | Another workspace's ids yield nothing, with a session, a key (and a key naming another workspace), the MCP tools, the compatible APIs and embed tokens on every public path |
| `SecurityHeadersTests`, `RateLimitHardeningTests` | Security | Headers and policy on every response class; the new limits |
| `StolenDatabaseTests` | Security | No usable credential in a dump |
| `EgressInventoryTests` | Security | Only configured destinations are contacted |
| `ContentScannerTests`, `UploadAbuseTests` | Security | Quarantine, fail modes; archive and image bombs, sizes, counts, names |
| `SsrfFixtureTests`, `RedactionTests` | Security | The SSRF and redaction fixture sets |
| `PromptInjectionBaselineTests` (`PrismRag.Conversations.Tests`), `SandboxEscapeTests` (`PrismRag.Plugins.Sandbox.Tests`) | Security | The prompt-injection and sandbox escape fixture sets |
| `DynamicPluginLoaderTests` (`PrismRag.Infrastructure.Tests`) | Unit | The allow-list covers every file of a plugin's folder |
| `ClamdScannerTests` | Unit | The reference adapter against a fake daemon |
| `MarkdownView` XSS set | Web (Vitest) | Model output and document text render without script |

## Related

- Design document 07, [section 5](../../../design/07-api-security-operations.md)
- [Security model](security-model.md) · [Security hardening](../operate/security-hardening.md) · [Data-flow inventory](../operate/data-flow-inventory.md) · [Penetration test](../operate/penetration-test.md)
- [Security policy](../../../SECURITY.md)
