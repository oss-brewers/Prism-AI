# Security hardening

**Level:** Beginner → Advanced · **Status:** Available — security headers on every response, HTTPS and HSTS, issuers and API keys, a deny-by-default cross-origin policy, rate limits and concurrency limits, upload limits against archive and image bombs, content scanning, the outbound guard, the plugin allow-list, the redaction hook, the encrypted secret store and log redaction. Open: the independent penetration test has not been run, and `Cache-Control: no-store` is not yet set on the `/rag/v1` root (item 5)

## In short

Prism-RAG is built to refuse unsafe set-ups rather than warn about them: outside development it will not accept
credentials over plain HTTP, and in `Production` it will not store secrets under an unencrypted key ring. It has no
passwords, sessions or cookies to protect: a caller presents a token of the deployment's identity provider or an API
key. A production deployment still needs an operator to supply TLS, an issuer, a key-encryption key and a tight
network. This page is that checklist. The threats it answers are in the
[threat-model review](../architecture/threat-model-review.md); where data goes is in the
[data-flow inventory](data-flow-inventory.md); how to report a vulnerability is in the
[security policy](../../../SECURITY.md).

## Fundamentals

| Threat | What you control |
|---|---|
| A stolen database yields working credentials | Keep the key-encryption key out of the database and out of its backups |
| Server-side request forgery | Keep the allow-lists short; add network egress rules |
| Malicious uploads | The upload limits; a content scanner |
| A forged or replayed credential | Trust only your identity provider's issuer; give keys short lives and the fewest permissions |
| Floods | Rate limits and concurrency limits; trusted proxies set |
| A malicious plugin | Leave dynamic loading off, or allow-list every file by hash |
| Instructions hidden in content | Nothing to set: content reaches a model in delimited blocks as reference material, and a function a model may call has no effect |
| Content in telemetry | Content capture off; the redaction hook on where personal data is processed |

## Production checklist

### 1. TLS and HSTS

- **The product:** outside `Development`, every route group that accepts credentials refuses plain HTTP with
  `auth.https_required`. Every response over HTTPS outside development carries
  `Strict-Transport-Security: max-age=31536000; includeSubDomains`.
- **You do:** terminate TLS at a reverse proxy (see [TLS and reverse proxy](../deploy/tls-and-reverse-proxy.md)) and name
  it in `Prism:Rag:ForwardedHeaders:KnownProxies` or `KnownNetworks`, so that the host sees the request's scheme and
  client address.
- **Settings:** `Prism:Rag:Security:Headers:HstsMaxAgeDays` (365; 0 sends no header, for a proxy that sends its own),
  `HstsIncludeSubDomains` (true), `HstsPreload` (false; only for a domain on the preload list).
- `Prism:Rag:Security:AllowPlainHttp` lets credentials travel over plain HTTP outside development: only for a
  deployment reached on `localhost`, such as the Minimal quick start. The host logs a warning when it is set.

### 2. Authentication: issuers and API keys

| Item | State |
|---|---|
| Access tokens | Bearer tokens of the issuers under `Prism:Rag:Access:Issuers`, validated against each issuer's discovery document and signing keys, its `iss` and its `aud` (`prism-rag` by default). A token names the tenant (`tenant_id`), the subject (`sub`), the groups, and permissions (`rag.<resource>.<action>`) or roles the deployment maps to them. `RequireHttpsMetadata` stays true; `SigningKey` is for development and tests only |
| Unknown tenants | `Prism:Rag:Access:KnownTenantsOnly=true` refuses a token of a tenant the deployment has no row for |
| API keys | `prk_<prefix>_<secret>`; only the SHA-256 of the secret is stored; each key belongs to one tenant, acts as the subject that made it, carries the permissions it was given, and optionally a dataset scope and an expiry. The platform's form `prismrag_<prefix>_<secret>` is still accepted. A validated key is cached on a host for `KeyCacheLifetime` (60 s), so a revocation takes at most that long everywhere |
| The first key | Made by the migrator against the database (`--bootstrap <tenant>`), printed once ([Database and migrations](database-and-migrations.md#make-the-first-api-key)); revoke it once the keys you need exist |
| Without keys | `Prism:Rag:Access:AllowApiKeys=false` accepts tokens alone; a host with neither an issuer nor keys refuses to start |
| Deployment administrators | A token with `prism_platform_admin=true` administers the deployment (the `/admin` routes across tenants); issue it to operators only |

Who may do what inside a tenant — the grants on a dataset, a memory or a template, and each document's access list — is
described in [Access and API keys](../guide/access-and-api-keys.md).

### 3. Secrets and the key rings

Secrets inside the product (connector credentials, the credentials of model connections, webhook secrets) are kept by
the secret store. With `secrets.dataprotection` each secret is encrypted with Data Protection under a purpose that names
its tenant, and the key ring is stored in the database encrypted with a key-encryption key that is not. Prism Gateway
reads a connection's credential through the same store.

A second key ring, the hosts' own (`host_data_protection_keys`, settings under `Prism:Rag:Access:DataProtection`), seals
the passage handles (`ref`) that retrieval gives out and that citation attribution takes back, so that a caller cannot
attribute an answer to text it was never given. It is shared by every host, so any host reads a handle another issued.

| `KeyEncryption` | Protects a key ring with | Settings |
|---|---|---|
| `None` | Nothing | Development only; refused in `Production` |
| `Key` | A 256-bit key from outside the database | `Key` (32 bytes, base64), or the file `Prism:Rag:Security:KeyEncryptionKeyFile`, which sets both rings |
| `Certificate` | An X.509 certificate with its private key | `CertificatePath`, `CertificatePassword` |

- **You do:** generate the key from a cryptographic random source (`prism-rag admin compose init` does), keep it in your
  orchestrator's secret mechanism, give every host the same one, and back it up apart from the database
  ([Backup and restore](backup-and-restore.md)).
- **Rotation:** `prism-rag admin secrets rotate` (or `POST /rag/v1/admin/secrets/rotate`) makes a new key active and
  re-encrypts every secret; Data Protection makes a new key of each ring before the current one expires (90 days).
- **Checked by:** `StolenDatabaseTests`: a dump of every table holds no API key, no stored secret in the clear and no
  key-encryption key, and every key of both rings is encrypted.

### 4. Database

The hosts take the role `prism_rag_app` on every connection they open, which reads and writes rows but cannot change
the schema or turn off row-level security; row-level security by tenant is forced for it. Prism Gateway's stores, in the
same hosts, start their sessions in its own role `prism_gateway_app`, under the gateway's row-level security, and the
gateway refuses a role that can bypass it. Give the hosts a login (`Prism:Rag:Database:User`) that is a member of both
roles and not the owner; keep the owner login for the migrator, which creates both roles and grants `prism_gateway_app`
to the login it runs as. The Compose files connect the hosts as the owner, which suits one machine
([Database and migrations](database-and-migrations.md#database-roles)).

### 5. Response headers

Every response, whatever answered it (an endpoint, an error), carries:

| Header | Value |
|---|---|
| `X-Content-Type-Options` | `nosniff` |
| `Referrer-Policy` | `no-referrer` |
| `Cross-Origin-Opener-Policy` | `same-origin` |
| `Cross-Origin-Resource-Policy` | `same-origin` |
| `Content-Security-Policy` | `default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'`: nothing a response holds may run, load or be framed, so a document the browser is tricked into rendering as a page does nothing |
| `X-Frame-Options` | `DENY` |
| `Permissions-Policy` | Every powerful feature off but the microphone, a leftover of the platform's dictation in chat that a later change removes |
| `Cache-Control` | `no-store` on `/api` (the reference host's old root) and `/mcp` |

Prism-RAG serves no page, so there is no page policy to tune. **Open:** the list of paths that get `no-store` still names
the platform's roots and not `/rag/v1`; until it does, put `Cache-Control: no-store` on `/rag/v1` at the proxy.
`SecurityHeadersTests` checks every response class.

### 6. Cross-origin requests

Denied by default: no response says another origin may read it. To let a portal of your own call the API from the
browser with an API key, list its origin in `Prism:Rag:Security:Cors:AllowedOrigins` (`https://portal.example.com`: a
scheme and a host, no path, no wildcard; a wrong value stops the host at start-up). A listed origin may send
`Authorization` and Prism-RAG's headers, never credentials of the browser's own.

### 7. Rate limits and concurrency

| Class | Partition | Default | Setting |
|---|---|---|---|
| Management API | Credential | 600 a minute | `ratelimit.management_per_minute` |
| Inference: retrieval, answers, citations, the tools, the external retrieval API, `/mcp` | Credential and tenant | 60 a minute | `ratelimit.inference_per_minute` |
| Inference in flight | Tenant | 20 at once (a stream counts until it ends) | `ratelimit.inference_concurrency_per_workspace` |
| Uploads in flight | Tenant | 8 at once | `ratelimit.upload_concurrency_per_workspace` |

All are runtime settings ([Configuration](configuration.md#runtime-settings)), answered with 429 `rate_limit.exceeded`
and `Retry-After`. The body limit of the management API is 1 MiB (`requests.management_body_bytes`); uploads stream under
their own limit. A tenant's knowledge limits (documents, storage, chunks, concurrent ingestion, datasets, memories) come
on top ([Administration](../guide/administration.md)).

### 8. Uploads

| Limit | Default | Setting under `Prism:Rag:Knowledge:Uploads` |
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
the size it declares is refused (`upload.archive_rejected`). An image is measured from its header before anything decodes
it (`upload.image_too_large`). The type comes from the content, not the name. The parser host decodes with memory and time
limits on top. Skill files pass the same scanner and limits (200 files, 20 MB, 1 MB for `SKILL.md`). `UploadAbuseTests`
sends the fixture set through the upload route.

### 9. Content scanning

An upload can be scanned for malware before it becomes available: after it is stored under a temporary key and before
it becomes a document, a file, a skill file or a parser's input. Documents, URL imports, resumable uploads and connector
syncs all pass the same point. The adapter `scanning.clamd` speaks the clamd protocol to a scanning daemon you run beside
Prism-RAG (for example ClamAV's `clamd`, under its own licence: none of its code is shipped or linked).

```text
Prism__Rag__Plugins__Load__Enabled__1=scanning.clamd
Prism__Rag__Plugins__Catalogue__scanning.clamd__Host=clamd
Prism__Rag__Plugins__Catalogue__scanning.clamd__Port=3310
Prism__Rag__Plugins__Catalogue__scanning.clamd__MaxStreamBytes=26214400
Prism__Rag__Security__ContentScanning__FailureMode=Closed
```

- **Flagged:** the upload is refused with 422 `upload.quarantined`; its content is kept apart under the tenant's prefix,
  never parsed or served; a record (name, type, SHA-256, size, threat, scanner, uploader) is listed for the tenant's
  administrators at `GET /rag/v1/uploads/quarantine`; the event is audited and logged. Both go after
  `Prism:Rag:Security:ContentScanning:QuarantineRetention` (30 days).
- **Scanner down or too slow** (`Timeout`, 2 minutes): `Closed`, the default, refuses the upload with 503
  `upload.scan_unavailable`; `Open` keeps it unscanned, logs a warning and audits it.
- A file larger than `MaxStreamBytes` is not sent and counts as a failure of the scanner: set it to the daemon's own
  `StreamMaxLength`.

### 10. Outbound requests

Every outbound request whose address a caller or a tenant can choose (URL import, connectors, a tenant's own model
connection, the web search of the corrective strategy, outbound webhooks, remote parsers) goes through the outbound guard:
it resolves the name itself, refuses loopback, private, carrier-grade, link-local (the metadata address among them),
unique-local and multicast addresses in every IPv4 and IPv6 form, connects to the address it checked, and checks every
redirect again. Allow an internal target by name only: `Prism:Rag:Http:Outbound:AllowedHosts` (which Prism Gateway's
endpoints pass as well) and `Prism:Rag:Knowledge:UrlImport:AllowedHosts`; avoid `AllowPrivateNetworks`. Add network
egress rules as well: the [data-flow inventory](data-flow-inventory.md) lists the destinations to admit.
`SsrfFixtureTests` holds the fixture set.

### 11. Plugins

| Item | State |
|---|---|
| Compiled-in plugins only | The default: dynamic loading is off unless `Prism:Rag:Plugins:Load:DynamicDirectory` is set |
| Allow-list | Every file a dynamic plugin loads from its folder must have its SHA-256 in `Prism:Rag:Plugins:Load:AllowList`. An assembly the host has is taken from the host and needs no hash. A refusal names the file and its hash |
| Test plugin | Build production binaries with `-p:PrismRagIncludeTestPlugins=false`; never enable `testing.memory` outside development |

```text
sha256sum plugins/acme.search/*.dll plugins/acme.search/runtimes/*/native/*
Prism__Rag__Plugins__Load__AllowList__0=<SHA-256 of the entry assembly>
Prism__Rag__Plugins__Load__AllowList__1=<SHA-256 of a dependency>
```

Keep the plugin folder read-only to the hosts' user, so that a file cannot change between its check and its load. A new
version of a plugin has new hashes: replace them.

### 12. Skills and their scripts

A skill is configuration: written through the API by a principal with the editor role on it, or built in. Ingestion never
writes a skill, and a skill's instructions reach a model in the system role, before and apart from the content. Prism-RAG
runs no script of a skill itself: a template that uses one needs a host that supplies `ISkillScriptRunner` (in the
suite, Prism-Agents' sandbox), and is refused (`TPL-405`) where none is supplied.

### 13. Logs, telemetry and the redaction hook

- Every log entry passes a redacting logger: properties with secret-like names, and every value the secret store has
  stored or revealed, become `***`.
- No question, passage, answer or document text is recorded in telemetry ([Telemetry](telemetry.md)).
- **The redaction hook** masks patterns in what is sent to a model (Prism Gateway applies it) and, by default, in logs.
  It is off by default:

  ```text
  Prism__Rag__Redaction__Enabled=true
  Prism__Rag__Redaction__PatternSets__0=email
  Prism__Rag__Redaction__PatternSets__1=payment-card
  Prism__Rag__Redaction__Patterns__employee-id=\bEMP-\d{6}\b
  Prism__Rag__Redaction__RedactLogs=true
  ```

  The sets are `email`, `phone`, `payment-card`, `iban`, `ip-address`, `us-ssn`, `uk-nino` and `credentials`; with none
  named, `email`, `payment-card`, `iban` and `credentials` apply. A match becomes `[REDACTED:<set>]`. A wrong set or
  pattern stops the host at start-up. Masking what is sent to a model changes what the model sees: try answers with it on.

### 14. Supply chain

- `./build.ps1 scan`: vulnerable NuGet and npm packages (high and critical fail), the licences of shipped npm packages,
  and secrets in tracked files.
- `./build.ps1 scan-history`: the whole git history with Gitleaks in its pinned image, values redacted.
- Images are built from a pinned base, scanned, and given an SBOM ([Images](../deploy/images.md)).

## Reference

| Setting | Secure value |
|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `Prism:Rag:Access:Issuers:<n>:RequireHttpsMetadata` | `true` |
| `Prism:Rag:Access:Issuers:<n>:SigningKey` | Unset |
| `Prism:Rag:Plugins:SecretStore:Options:KeyEncryption`, `Prism:Rag:Access:DataProtection:KeyEncryption` | `Key` or `Certificate` (the key-encryption key file sets both) |
| `Prism:Rag:Security:AllowPlainHttp` | Unset |
| `Prism:Rag:Security:Cors:AllowedOrigins` | Empty, unless a portal of yours needs it |
| `Prism:Rag:Security:ContentScanning:FailureMode` | `Closed` |
| `Prism:Rag:Plugins:Load:DynamicDirectory` | Unset, unless you need dynamic plugins |
| `Prism:Rag:Redaction:Enabled` | `true` where personal data is processed |
| Build property `PrismRagIncludeTestPlugins` | `false` |

| Error code | Meaning |
|---|---|
| `auth.https_required` | A credential was sent over plain HTTP outside development |
| `access.unauthenticated`, `access.tenant_missing` | No credential; a token without a tenant |
| `access.forbidden` | An action the caller's permissions or grants do not allow |
| `rate_limit.exceeded` | Too many requests, or too many in flight in the tenant; wait for `Retry-After` |
| `upload.archive_rejected` | A container expands beyond the limits, nests too deeply or lies about its sizes |
| `upload.image_too_large` | An image declares more pixels than the limit |
| `upload.quarantined` | A content scanner flagged the upload |
| `upload.scan_unavailable` | The scanner failed and the deployment keeps nothing unscanned |

## Related

- [Threat-model review](../architecture/threat-model-review.md) · [Data-flow inventory](data-flow-inventory.md) · [Penetration test](penetration-test.md) · [Security policy](../../../SECURITY.md)
- [Configuration](configuration.md) · [Troubleshooting](troubleshooting.md) · [Database and migrations](database-and-migrations.md)
- [Architecture: security model](../architecture/security-model.md)
- Low-level design [L09, access and security](../../../design/low-level-design/L09-access-and-security.md); design document [08, access, tenancy and security](../../../design/design/08-access-tenancy-and-security.md)
