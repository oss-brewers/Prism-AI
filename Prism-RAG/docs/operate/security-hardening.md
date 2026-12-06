# Security hardening

**Level:** Beginner → Advanced · **Status:** Partly available — HTTPS enforcement on credential routes, secure cookies, anti-forgery, local accounts with lockout, hashed API keys, the encrypted secret store, log redaction, rate limits, a content security policy for the web client and the plugin allow-list exist; trusted-proxy handling, a shared web key ring, the SSRF guard, the code sandbox, external sign-in and the full hardening pass arrive with later work packages (listed in the checklist)

## In short

Prism-RAG is built to refuse unsafe set-ups rather than warn about them: outside development it will not accept credentials over plain HTTP, and in `Production` it will not store secrets under an unencrypted key ring. A production deployment still needs an operator to supply TLS, a key-encryption key, sensible registration settings and a tight network. This page is that checklist, with each item marked as something you can do today or something the product does not have yet. Production deployment as a whole is not possible yet (see [Deployment profiles](deployment-profiles.md)), so treat this page as preparation.

## Fundamentals

The threat model is in design document 07, section 5: fifteen threats from cross-workspace access (T1) to supply-chain compromise (T15), each with its mitigations. The ones an operator influences most are:

| Threat | What you control |
|---|---|
| T2 — a stolen database yields working credentials | Keep the key-encryption key out of the database and out of its backups |
| T4 — server-side request forgery | Network egress rules; the guard itself is product code (designed) |
| T8 — cross-site request forgery and session theft | TLS everywhere, one origin for the web client |
| T9 — credential stuffing | Rate limits and lockout settings; registration closed |
| T11 — a malicious plugin | Leave dynamic loading off, or allow-list by hash |
| T13 — tampering with audit history | Database role separation; export the audit log |

## Production checklist

### 1. TLS

| | |
|---|---|
| **Available** | Outside `Development`, every route group that accepts credentials refuses plain HTTP with `auth.https_required` ("Use HTTPS: credentials are not accepted over plain HTTP."). Session and anti-forgery cookies are always `Secure`. |
| **You do** | Serve the API host over HTTPS. Kestrel can terminate TLS itself with the framework's `Kestrel:Certificates:…` or `Kestrel:Endpoints:…` settings. |
| **Not yet** | Trusted-proxy handling. The API host does not register the forwarded-headers middleware, so behind a reverse proxy that terminates TLS the host sees plain HTTP and refuses credentials. The design puts forwarded headers first in the pipeline, "only from configured trusted proxies" (design document 07, section 1.2); the Compose proxy overlay and `PrismRag:ForwardedHeaders:KnownProxies` arrive with WP-8.11 (R4). The framework's own switch `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` trusts *any* sender of `X-Forwarded-*` headers and has not been tested with Prism-RAG; use it only if the host can be reached through the proxy alone. |
| **Not yet** | HSTS, an HTTP-to-HTTPS redirect and the full set of security headers: WP-9.10 (R3). |

### 2. Secrets and the key ring

Secrets *inside* the product — model-provider keys, connector credentials — are kept by the secret store port. The provider that exists is `secrets.dataprotection`: each secret is encrypted with ASP.NET Core Data Protection under a purpose that includes its workspace, and the key ring is stored in the database table `data_protection_keys`. The key ring itself must be encrypted, or a database dump would hold both the ciphertexts and the keys to them.

| `KeyEncryption` | Protects the key ring with | Settings |
|---|---|---|
| `None` | Nothing | Development only |
| `Key` | A 256-bit key supplied from outside the database | `Key`: 32 bytes, base64-encoded |
| `Certificate` | An X.509 certificate with its private key | `CertificatePath` (PKCS #12 file), `CertificatePassword` |

The settings sit under `PrismRag:Plugins:SecretStore:Options` (or `PrismRag:Plugins:Catalogue:secrets.dataprotection`), with `ConnectionString` required. For example:

```text
PrismRag__Plugins__SecretStore__Provider=dataprotection
PrismRag__Plugins__SecretStore__Options__ConnectionString=Host=…
PrismRag__Plugins__SecretStore__Options__KeyEncryption=Key
PrismRag__Plugins__SecretStore__Options__Key=<32 random bytes, base64>
```

- **Available:** in the `Production` environment the plugin refuses `None` and the host does not start (see [Troubleshooting](troubleshooting.md)). Keys of the ring are used for 90 days (`KeyLifetime`) before a new one takes over; old keys stay to read old secrets.
- **Watch out:** the check is for the environment named `Production`. A host run as, say, `Staging` is not refused; set `KeyEncryption` there too.
- **You do:** generate the key from a cryptographic random source, store it in your orchestrator's secret mechanism, and back it up apart from the database. Without it, stored secrets are unreadable after a restore.
- **Designed:** the key from a mounted file (`PrismRag:Security:KeyEncryptionKeyFile`, WP-4.12), key-vault plugins (the projects `PrismRag.Plugins.Secrets.AzureKeyVault` and `PrismRag.Plugins.Secrets.Vault` of the solution plan, not yet started).
- **Rotation:** `prismrag admin secrets rotate` (WP-9.4, awaiting review; `POST /api/v1/admin/secrets/rotate`) makes a new key active at once, retires the older ones and encrypts every stored secret again with the new key. Back up the key ring afterwards.

### 3. The API host's own Data Protection keys

Separate from the secret store, the API host uses ASP.NET Core Data Protection for its session cookie, its anti-forgery tokens and the seal of embed tokens. **No shared or persistent key ring is configured for it in code today**, so the framework's default key storage applies, which is local to the machine or the container. Consequences: with more than one API host behind a load balancer, a cookie or token issued by one may be rejected by another; and a container without persistent key storage issues new keys on every restart, which signs everyone out and invalidates embed tokens. Run a single API host until this is addressed; no work package in the plan names it yet.

### 4. Authentication and accounts

| Item | State |
|---|---|
| Registration | **Available.** `PrismRag:Identity:Registration` defaults to `Closed`. Keep it closed or `InvitationOnly` unless you mean to let anyone in. |
| First administrator | **Available.** No account exists until bootstrap. Each API host prints a one-time code to its log at start-up while no user exists (`No user exists yet. Create the first administrator with the bootstrap code … at POST /api/v1/auth/bootstrap. The code works once.`). Use it with `prismrag admin bootstrap` or the web client's bootstrap page. The code is held in that process's memory: with several API hosts, each has its own code, so bootstrap against one host, or set `PrismRag:Identity:BootstrapCode` for an automated install and remove it afterwards. Treat the start-up log as sensitive until bootstrap is done. |
| Passwords | **Available.** Hashed with the framework's PBKDF2 hasher; at least 12 characters by default (`MinimumPasswordLength`), at most 128, never the email address. |
| Lockout | **Available.** After 5 failed sign-ins for 15 minutes (`MaximumFailedSignIns`, `LockoutDuration`); every failed sign-in gets the same answer. |
| Sessions | **Available.** Cookie sessions kept on the server, 8 hours sliding and 7 days absolute; sign-out and a password reset end them at once. |
| API keys | **Available.** `prismrag_<prefix>_<secret>`; only a SHA-256 hash of the secret is stored; created and revoked from a signed-in session only; scoped, bound to one workspace, optionally expiring. |
| Email | **Available.** Without `PrismRag:Identity:Smtp:Host` no email is sent, so password reset and email confirmation do not reach users. |
| External sign-in (OIDC), OAuth access tokens, MFA | **Designed.** External sign-in and the account lifecycle arrive with WP-9.1 (R3); TOTP and passkeys are optional features of design document 07, section 2. |

### 5. Rate limits and request sizes

**Available.** Fixed one-minute windows, answered with 429 and `Retry-After`: authentication routes 10 per minute per client address, management API 600 per minute per credential, public embed routes 30 per minute per token and address. The management API's body limit is 1 MiB; the authentication routes' is 64 KiB. All but the last are runtime settings ([Configuration](configuration.md)).

**Watch out:** without trusted-proxy handling, the "client address" behind a reverse proxy is the proxy's, so every user shares one authentication limit.

**Designed:** limits for inference, uploads and webhooks, and quotas (WP-9.3, R3).

### 6. Web client

**Available.** When the API host serves the built web client, the entry page carries a strict content security policy (`default-src 'self'`, scripts from the same origin only, a fresh style nonce per response, `object-src 'none'`, `frame-ancestors 'none'`) and `X-Content-Type-Options: nosniff`. Unknown API routes are answered as API errors, never with the entry page.

### 7. Outbound requests (SSRF)

**Designed.** One guarded HTTP handler that resolves addresses, rejects private, loopback, link-local and metadata ranges, pins the resolved address and re-validates redirects, with an operator allow-list. It arrives with WP-2.8 (R1) for user-supplied model endpoints and WP-6.8 (R3) for tools, nodes and connectors. Today no feature fetches user-supplied URLs. Until the guard exists, restrict the hosts' egress at the network.

### 8. Plugins

| Item | State |
|---|---|
| Compiled-in plugins only | **Available, the default.** Dynamic loading is off unless `PrismRag:Plugins:Load:DynamicDirectory` is set. |
| Allow-list | **Available.** A dynamically loaded plugin assembly must have its SHA-256 listed in `PrismRag:Plugins:Load:AllowList`; otherwise it is refused, and the message tells you its hash. Add a hash only for a plugin you trust. |
| Test plugin | The in-memory test plugin `testing.memory` is compiled into the hosts while real providers are missing. Build production binaries with `-p:PrismRagIncludeTestPlugins=false`, and never list `testing.memory` outside development. |
| Licence and dependency checks | Build-time: `./build.ps1 scan` (see [Quality gates](../contributing/quality-gates.md)). |

### 9. Code sandbox

**Designed.** Code nodes run only through the sandbox port, in a container or remote executor with no host mounts, network or secrets (threat T5). The sandbox arrives with WP-6.10 (R3). `Sandbox` is an optional port: without a provider, code tools are unavailable.

### 10. Database

**Available.** The hosts take the role `prismrag_app` on every connection, which can read and write rows but not change the schema, write `schema_info` or turn off row-level security. **You do:** give the hosts a login that is a member of `prismrag_app` and is not the owner; keep the owner login for the migrator alone. See [Database and migrations](database-and-migrations.md).

### 11. Logs and telemetry

**Available.** Every log entry passes a redacting logger before any provider sees it: properties whose names look secret (password, secret, token, API key, credential, private key, connection string, authorization, cookie) and every value the secret store has stored or revealed in the process are replaced with `***`. **Designed:** the content policy that keeps prompts and document text out of telemetry (WP-9.8, R3).

## Reference

| Setting | Secure value |
|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `PrismRag:Identity:Registration` | `Closed` or `InvitationOnly` |
| `PrismRag:Identity:BootstrapCode` | Unset after bootstrap |
| `PrismRag:Plugins:SecretStore:Options:KeyEncryption` | `Key` or `Certificate` |
| `PrismRag:Plugins:Load:DynamicDirectory` | Unset, unless you need dynamic plugins |
| Build property `PrismRagIncludeTestPlugins` | `false` |

| Error code | Meaning |
|---|---|
| `auth.https_required` | A credential was sent over plain HTTP outside development |
| `auth.antiforgery_failed` | A state-changing request lacked the anti-forgery token; fetch it from `GET /api/v1/auth/antiforgery` and send it in `X-CSRF-TOKEN` |
| `auth.bootstrap_unavailable` | Bootstrap was attempted when users already exist |
| `auth.bootstrap_code_invalid` | The bootstrap code is wrong |
| `auth.registration_closed` | Registration is not open |

## Related

- [Configuration](configuration.md) · [Troubleshooting](troubleshooting.md) · [Database and migrations](database-and-migrations.md)
- [Architecture: security model](../architecture/security-model.md)
- [Guide: workspaces and accounts](../guide/workspaces-and-accounts.md) · [Guide: tools, MCP and sandbox](../guide/tools-mcp-and-sandbox.md)
- Design document 07, [sections 2 to 6](../../../design/07-api-security-operations.md)
- [Phase 9, WP-9.10](../../../implementation/10-phase-9-general-availability.md)
