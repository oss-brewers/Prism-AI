# Security hardening

**Level:** Beginner → Advanced · **Status:** Available now — the hardening review of WP-9.10 is done: security headers and content security policy on every response, HTTPS and HSTS, secure cookies, a deny-by-default cross-origin policy, rate limits and concurrency limits, upload limits against archive and image bombs, content scanning, the SSRF guard, the plugin allow-list, the redaction hook, the encrypted secret store and log redaction. Open: the API host's own Data Protection keys are per machine (item 3), and the independent penetration test has not been run

## In short

Prism-RAG is built to refuse unsafe set-ups rather than warn about them: outside development it will not accept
credentials over plain HTTP, and in `Production` it will not store secrets under an unencrypted key ring. A production
deployment still needs an operator to supply TLS, a key-encryption key, sensible registration settings and a tight
network. This page is that checklist. The threats it answers, and the review that checked each module against them, are
in the [threat-model review](../architecture/threat-model-review.md); where data goes is in the
[data-flow inventory](data-flow-inventory.md); how to report a vulnerability is in the [security policy](../../../SECURITY.md).

## Fundamentals

| Threat (design document 07, section 5) | What you control |
|---|---|
| T2 — a stolen database yields working credentials | Keep the key-encryption key out of the database and out of its backups |
| T4 — server-side request forgery | Keep the allow-lists short; add network egress rules |
| T6 — malicious uploads | The upload limits; a content scanner |
| T8 — cross-site request forgery and session theft | TLS everywhere, one origin for the web client, the CORS list empty unless needed |
| T9, T10 — credential stuffing, floods | Rate limits and lockout; registration closed; trusted proxies set |
| T11 — a malicious plugin | Leave dynamic loading off, or allow-list every file by hash |
| T13 — tampering with audit history | Database role separation; export the audit log |
| T14 — content in telemetry | Content capture off; the redaction hook on where personal data is processed |

## Production checklist

### 1. TLS and HSTS

- **The product:** outside `Development`, every route group that accepts credentials refuses plain HTTP with
  `auth.https_required`. Every response over HTTPS outside development carries `Strict-Transport-Security:
  max-age=31536000; includeSubDomains` (NFR-SEC-006).
- **You do:** terminate TLS at a reverse proxy (see [TLS and reverse proxy](../deploy/tls-and-reverse-proxy.md)) and
  name it in `PrismRag:ForwardedHeaders:KnownProxies` or `KnownNetworks`, so that the host sees the request's scheme and
  client address. Without it every user shares the proxy's address in the rate limits.
- **Settings:** `PrismRag:Security:Headers:HstsMaxAgeDays` (365; 0 sends no header, for a proxy that sends its own),
  `HstsIncludeSubDomains` (true), `HstsPreload` (false; only for a domain on the preload list).
- `PrismRag:Security:AllowPlainHttp` lets credentials travel over plain HTTP outside development: only for a deployment
  reached on `localhost`, such as the Minimal quick start. Its cookies then lose the `__Host-` prefix, which a browser
  refuses over plain HTTP.

### 2. Secrets and the key ring

Secrets inside the product (model provider keys, connector credentials, tool credentials) are kept by the secret store.
With `secrets.dataprotection` each secret is encrypted with Data Protection under a purpose that names its workspace,
and the key ring is stored in the database encrypted with a key-encryption key that is not.

| `KeyEncryption` | Protects the key ring with | Settings |
|---|---|---|
| `None` | Nothing | Development only; refused in `Production` |
| `Key` | A 256-bit key from outside the database | `Key` (32 bytes, base64), or the file `PrismRag:Security:KeyEncryptionKeyFile` |
| `Certificate` | An X.509 certificate with its private key | `CertificatePath`, `CertificatePassword` |

- **You do:** generate the key from a cryptographic random source, keep it in your orchestrator's secret mechanism, and
  back it up apart from the database ([Backup and restore](backup-and-restore.md)).
- **Rotation:** `prismrag admin secrets rotate` makes a new key active and re-encrypts every secret.
- **Checked by:** `StolenDatabaseTests`: a dump of every table holds no API key, embed token, session key, password,
  provider key or key-encryption key, and every key of the key ring is encrypted.

### 3. The hosts' own Data Protection key ring

Separate from the secret store, the hosts use Data Protection for the session cookie, the anti-forgery tokens, the seal
of embed tokens, the external sign-in state and the second-factor challenge. Its key ring is the table
`host_data_protection_keys`, shared by every API replica and worker under one application name, so a restart signs
nobody out and any replica reads what another sealed (finding F12 of the review, fixed for release 1.0). Each key is
encrypted as the secret store's are, with the settings under `PrismRag:Identity:DataProtection`:

| `KeyEncryption` | Protects the key ring with | Settings |
|---|---|---|
| `None` | Nothing | Development and tests only; refused in `Production` |
| `Key` | A 256-bit key from outside the database | `Key` (32 bytes, base64); the file `PrismRag:Security:KeyEncryptionKeyFile` sets it with the secret store's key |
| `Certificate` | An X.509 certificate with its private key | `CertificatePath`, `CertificatePassword` |

- **You do:** nothing more when the deployment gives `PrismRag:Security:KeyEncryptionKeyFile`, as the Compose and
  Kubernetes assets do: the same key protects both key rings. To give the hosts' ring a key of its own, set
  `PrismRag:Identity:DataProtection:Key` (or a certificate) on every API and worker host, all the same.
- **Rotation:** Data Protection makes a new key before the current one expires (`KeyLifetime`, 90 days by default); a
  retired key stays in the ring and still reads what it sealed. To replace the key-encryption key itself, see
  [Backup and restore](backup-and-restore.md#the-key-rings-and-the-key-encryption-key).
- **Checked by:** `HostKeyRingTests` (two hosts on one database read each other's cookies, a restarted host reads the
  cookies it issued) and `StolenDatabaseTests` (every key of the hosts' ring is encrypted).

### 4. Authentication and accounts

| Item | State |
|---|---|
| Registration | `PrismRag:Identity:Registration` defaults to `Closed`. Keep it closed or `InvitationOnly` |
| First administrator | No account exists until bootstrap with the one-time code from the host log or `PrismRag:Identity:BootstrapCode`; remove the setting afterwards |
| Passwords | Argon2id (19 MiB, two passes, one lane; a PBKDF2 hash of an earlier version is replaced at the next sign-in), at least 12 characters; lockout after 5 failures for 15 minutes; one answer for every failed sign-in |
| Sessions | Server-side, 8 hours sliding, 7 days absolute; sign-out and a password reset end them at once |
| Cookies | Every cookie takes the `__Host-` prefix, and so is `Secure`, on path `/` and without a `Domain`: a browser takes it only from this host over HTTPS. `__Host-prismrag_session`: `HttpOnly`, `SameSite=Lax`; `__Host-prismrag_antiforgery`: `HttpOnly`, `SameSite=Strict`; the external sign-in state (`__Host-prismrag_external`): `HttpOnly`, `SameSite=Lax`; the second-factor cookies (`__Host-prismrag_mfa_pending`, `__Host-prismrag_passkey`): `HttpOnly`, `SameSite=Strict`. Where plain HTTP is allowed (development, or `PrismRag:Security:AllowPlainHttp`) a browser would refuse the prefix over HTTP, so the names lose it, `Secure` follows the request, and the external and second-factor cookies keep their narrower paths (finding F13) |
| API keys | `prismrag_<prefix>_<secret>`; only the SHA-256 of the secret is stored; scoped, bound to one workspace, optionally expiring |
| External sign-in | OIDC with PKCE; see [Workspaces and accounts](../guide/workspaces-and-accounts.md) |

### 5. Response headers and the content security policy

Every response, whatever answered it (an endpoint, the static files, an error), carries:

| Header | Value |
|---|---|
| `X-Content-Type-Options` | `nosniff` |
| `Referrer-Policy` | `no-referrer` |
| `Cross-Origin-Opener-Policy` | `same-origin` |
| `Cross-Origin-Resource-Policy` | `same-origin`, but `cross-origin` on the embed scripts under `/embed/`, which other sites' pages load for the chat widget |
| `Permissions-Policy` | Every powerful feature off but the microphone, for dictation in chat |
| `X-Frame-Options` | `DENY`, except on a public page, whose policy names who may frame it |
| `Content-Security-Policy` | `default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'` on everything that is not a page of the web client or a script |
| `Cache-Control` | `no-store` on `/api`, `/openai` and `/mcp` (a stream sends its own `no-cache`) |

A page of the web client has a policy of its own: scripts from the host only, never inline or evaluated; styles from the
host or with the response's nonce; `img-src`, `media-src` and `frame-src` also take `blob:`, which the client uses for
what it fetched with the session (avatars, audio, previews, a document opened in a tab); the PDF viewer's worker from the
host (`worker-src 'self'`); `object-src 'none'`; `frame-ancestors 'none'`, or the origins an embed token allows on a
public page. If a browser extension or a reverse proxy injects inline script, the policy blocks it: that is intended.
`SecurityHeadersTests` checks every response class.

### 6. Cross-origin requests

Denied by default (NFR-SEC-015): no response says another origin may read it. To let a portal of your own call the API
from the browser with an API key, list its origin in `PrismRag:Security:Cors:AllowedOrigins` (`https://portal.example.com`:
a scheme and a host, no path, no wildcard; a wrong value stops the host at start-up). A listed origin may send
`Authorization` and the platform's headers but never the session cookie: credentials are not allowed across origins.

### 7. Rate limits and concurrency

| Class | Partition | Default | Setting |
|---|---|---|---|
| Authentication | Client address | 10 a minute | `ratelimit.authentication_per_minute` |
| Management API | Credential | 600 a minute | `ratelimit.management_per_minute` |
| Inference: completions, agent runs (the A2A and AG-UI adapters' runs too, WP-10.6), retrieval, search apps, the external retrieval API, `/openai` (the Responses-style endpoint too), `/mcp` | Credential and workspace | 60 a minute | `ratelimit.inference_per_minute` |
| Inference in flight | Workspace | 20 at once (a stream counts until it ends) | `ratelimit.inference_concurrency_per_workspace` |
| Uploads in flight | Workspace | 8 at once | `ratelimit.upload_concurrency_per_workspace` |
| Public embed routes | The accepted embed token and the address (an invalid token counts against the address) | 30 a minute | `ratelimit.public_embed_per_minute` |
| Agent webhooks | Webhook and address | 120 a minute | `ratelimit.webhook_per_minute` |

All are runtime settings ([Configuration](configuration.md)), answered with 429 `rate_limit.exceeded` and `Retry-After`. Body
limits: 1 MiB for the management API (`requests.management_body_bytes`), 64 KiB for authentication; uploads stream
under their own limit. Quotas per workspace come on top ([Administration](../guide/administration.md)).

### 8. Uploads

| Limit | Default | Setting under `PrismRag:Knowledge:Uploads` |
|---|---|---|
| File size | 1 GiB | `MaxFileBytes` |
| Files a request | 32 | `MaxFilesPerRequest` |
| Types | Every type the sniffer knows; executables and scripts never | `AllowedExtensions` |
| Entries of a container (Word, Excel, PowerPoint, e-book) and the containers in it | 10,000 | `MaxArchiveEntries` |
| What a container expands to | 2 GiB | `MaxArchiveExpandedBytes` |
| Compression ratio of an entry or of the whole, past 1 MiB | 200 | `MaxCompressionRatio` |
| Depth of containers in containers | 3 | `MaxArchiveDepth` |
| Pixels an image declares | 100 million | `MaxImagePixels` |

Every entry of a container is expanded once at upload, counting what comes out, and an entry whose data is longer than
the size it declares is refused, so a container that lies about its sizes is caught too (`upload.archive_rejected`). An
image is measured from its header before anything decodes it (`upload.image_too_large`), and the image parser checks the
decoder's bounds again. The type comes from the content, not the name. The parser host decodes with memory and time
limits on top. `UploadAbuseTests` sends the fixture set through the upload route.

### 9. Content scanning

An upload can be scanned for malware before it becomes available (FR-FILE-008): after it is stored under a temporary key
and before it becomes a document, a file or a parser's input. Documents, the file manager, URL imports, resumable
uploads and connector syncs all pass the same point. The reference adapter `scanning.clamd` speaks the clamd protocol
to a scanning daemon you run beside the platform (for example ClamAV's `clamd`, under its own licence: none of its code
is shipped or linked).

```text
PrismRag__Plugins__Load__Enabled__1=scanning.clamd
PrismRag__Plugins__Catalogue__scanning.clamd__Host=clamd
PrismRag__Plugins__Catalogue__scanning.clamd__Port=3310
PrismRag__Plugins__Catalogue__scanning.clamd__MaxStreamBytes=26214400
PrismRag__Security__ContentScanning__FailureMode=Closed
```

- **Flagged:** the upload is refused with 422 `upload.quarantined`; its content is moved to `ws/{workspace}/quarantine/`,
  never parsed or served; a record (name, type, SHA-256, size, threat, scanner, uploader) is listed for the workspace's
  owners and admins at `GET /api/v1/uploads/quarantine`; the event is audited as `upload.quarantined` and logged. Both
  go after `PrismRag:Security:ContentScanning:QuarantineRetention` (30 days).
- **Scanner down or too slow** (`Timeout`, 2 minutes): `Closed`, the default, refuses the upload with 503
  `upload.scan_unavailable`; `Open` keeps it unscanned, logs a warning and audits `upload.scan_skipped`.
- A file larger than `MaxStreamBytes` is not sent and counts as a failure of the scanner: set it to the daemon's own
  `StreamMaxLength`.
- **Checked by:** `ContentScannerTests` (security tier) and `ClamdScannerTests` (against a fake daemon of the tests).

### 10. Outbound requests (SSRF)

Every outbound request a user can aim (URL import, model endpoints, HTTP nodes, tools, MCP servers, webhooks,
connectors) goes through the guard: it resolves the name itself, refuses loopback, private, carrier-grade, link-local
(the metadata address among them), unique-local and multicast addresses in every IPv4 and IPv6 form (IPv4-mapped,
IPv4-compatible, NAT64), connects to the address it checked, and checks every redirect again. Allow an internal target
by name only: `PrismRag:Http:Outbound:AllowedHosts`, `PrismRag:Knowledge:UrlImport:AllowedHosts`, and the providers'
`AllowedHosts`; avoid `AllowPrivateNetworks`. Add network egress rules as well: the
[data-flow inventory](data-flow-inventory.md) lists the destinations to admit. `SsrfFixtureTests` holds the fixture set.

### 11. Plugins

| Item | State |
|---|---|
| Compiled-in plugins only | The default: dynamic loading is off unless `PrismRag:Plugins:Load:DynamicDirectory` is set |
| Allow-list | Every file a dynamic plugin loads from its folder (its entry assembly, each dependency's assembly, each native library) must have its SHA-256 in `PrismRag:Plugins:Load:AllowList`. An assembly the host has is taken from the host and needs no hash. A refusal names the file and its hash |
| Test plugin | Build production binaries with `-p:PrismRagIncludeTestPlugins=false`; never enable `testing.memory` outside development |

To allow-list a plugin, check where it came from, then compute the hash of every assembly and native library in its
folder:

```text
sha256sum plugins/acme.search/*.dll plugins/acme.search/runtimes/*/native/*
Get-FileHash -Algorithm SHA256 plugins\acme.search\*.dll
```

and list each hash, in lower or upper case:

```text
PrismRag__Plugins__Load__AllowList__0=<SHA-256 of the entry assembly>
PrismRag__Plugins__Load__AllowList__1=<SHA-256 of a dependency>
```

Keep the plugin folder read-only to the hosts' user, so that a file cannot change between its check and its load (a
native library is loaded from its file). A new version of a plugin has new hashes: replace them.

### 12. Code sandbox

Code nodes run only through the sandbox port, in a container with no host mounts, no network, no secrets, a read-only
root, no capabilities, user `nobody`, and limits on time, memory, processes and output (threat T5). `SandboxEscapeTests`
tries the escapes: host files, the network, the metadata address, the Docker API, mount, ptrace, chroot, user namespaces,
raw sockets, `setuid`, the kernel's interfaces, fork and memory bombs.

### 13. Database

The hosts take the role `prismrag_app` on every connection, which reads and writes rows but cannot change the schema or
turn off row-level security. Give the hosts a login that is a member of `prismrag_app` and not the owner; keep the owner
login for the migrator ([Database and migrations](database-and-migrations.md)).

### 14. Logs, telemetry and the redaction hook

- Every log entry passes a redacting logger: properties with secret-like names, and every value the secret store has
  stored or revealed, become `***`.
- No prompt, completion or document text is recorded in telemetry unless the deployment and the workspace both opt in
  ([Telemetry](telemetry.md)).
- **The redaction hook** (NFR-PRIV-005) masks patterns in what is sent to a model and, by default, in logs. It is off by
  default:

  ```text
  PrismRag__Redaction__Enabled=true
  PrismRag__Redaction__PatternSets__0=email
  PrismRag__Redaction__PatternSets__1=payment-card
  PrismRag__Redaction__Patterns__employee-id=\bEMP-\d{6}\b
  PrismRag__Redaction__RedactLogs=true
  ```

  The sets are `email`, `phone`, `payment-card`, `iban`, `ip-address`, `us-ssn`, `uk-nino` and `credentials`; with none
  named, `email`, `payment-card`, `iban` and `credentials` apply. A match becomes `[REDACTED:<set>]`. Card numbers are
  masked only when they pass the Luhn check, IBANs only when their check digits hold. Each expression has a 250 ms limit;
  a text that runs past it is masked whole. A wrong set or pattern stops the host at start-up. Masking what is sent to a
  model changes what the model sees: try answers with it on.

### 15. Supply chain

- `./build.ps1 scan`: vulnerable NuGet and npm packages (high and critical fail), the licences of shipped npm packages,
  and secrets in tracked files.
- `./build.ps1 scan-history`: the whole git history with Gitleaks (MIT) in its pinned image, from a bare mirror (never the
  working files), values redacted; reviewed fixtures are listed by fingerprint in `build/gitleaks-ignore.txt`.
- Images are built from a pinned base, scanned, given an SBOM and signed when released ([Images](../deploy/images.md)).

## Reference

| Setting | Secure value |
|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `PrismRag:Identity:Registration` | `Closed` or `InvitationOnly` |
| `PrismRag:Identity:BootstrapCode` | Unset after bootstrap |
| `PrismRag:Plugins:SecretStore:Options:KeyEncryption` | `Key` or `Certificate` |
| `PrismRag:Security:AllowPlainHttp` | Unset |
| `PrismRag:Security:Cors:AllowedOrigins` | Empty, unless a portal of yours needs it |
| `PrismRag:Security:ContentScanning:FailureMode` | `Closed` |
| `PrismRag:Plugins:Load:DynamicDirectory` | Unset, unless you need dynamic plugins |
| `PrismRag:Redaction:Enabled` | `true` where personal data is processed |
| Build property `PrismRagIncludeTestPlugins` | `false` |

| Error code | Meaning |
|---|---|
| `auth.https_required` | A credential was sent over plain HTTP outside development |
| `auth.antiforgery_failed` | A state-changing request lacked the anti-forgery token |
| `rate_limit.exceeded` | Too many requests, or too many in flight in the workspace; wait for `Retry-After` |
| `upload.archive_rejected` | A container expands beyond the limits, nests too deeply or lies about its sizes |
| `upload.image_too_large` | An image declares more pixels than the limit |
| `upload.quarantined` | A content scanner flagged the upload |
| `upload.scan_unavailable` | The scanner failed and the deployment keeps nothing unscanned |

## Related

- [Threat-model review](../architecture/threat-model-review.md) · [Data-flow inventory](data-flow-inventory.md) · [Penetration test](penetration-test.md) · [Security policy](../../../SECURITY.md)
- [Configuration](configuration.md) · [Troubleshooting](troubleshooting.md) · [Database and migrations](database-and-migrations.md)
- [Architecture: security model](../architecture/security-model.md)
- Design document 07, [sections 2 to 6](../../../design/07-api-security-operations.md)
- [Phase 9, WP-9.10](../../../implementation/10-phase-9-general-availability.md)
