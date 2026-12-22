# Security model

**Level:** Intermediate → Advanced · **Status:** Available — local accounts, bootstrap, server-side cookie sessions, workspaces and invitations, hashed API keys and embed tokens, external sign-in, the authorization service with its matrix tests, two-layer tenancy enforcement, the Data Protection secret store, secret redaction in logs, problem details, rate-limit classes, the SSRF guard and the sandbox exist; the hardening review (WP-9.10) added security headers and the content security policy on every response, the cross-origin policy, upload limits and content scanning, the plugin allow-list for every file and the redaction hook ([threat-model review](threat-model-review.md)). Two-step verification (authenticator apps, passkeys, recovery codes, workspaces that require it) and provisioning over SCIM arrive with WP-10.1 (R5, in review)

## In short

Prism-RAG assumes that the most damaging mistake is one workspace seeing another's data, and so it checks the workspace three times: in the application, in the database, and in the search and blob ports. People sign in through the API host, which keeps the session on the server and gives the browser only an HTTP-only cookie; programs use API keys that are stored only as hashes. Every route must declare what it requires, and a test calls every route as every role to prove it. Third-party credentials live in a secret store encrypted with keys kept outside the database, and never appear in logs.

## Authentication

| Caller | Mechanism | Status |
|---|---|---|
| Web client | **Backend-for-frontend cookie session**: the API host performs sign-in and issues an HTTP-only, secure, same-site cookie (`__Host-prismrag_session`, so bound to the host and to HTTPS; `prismrag_session` only where plain HTTP is allowed) carrying only a random key; the authentication ticket lives in `user_sessions` under the key's hash, so revocation takes effect at once. Anti-forgery tokens protect state-changing requests, sign-in included | Available now (WP-1.7) |
| Programs | **API key** as `Authorization: Bearer prismrag_<prefix>_<secret>` (an 8-character prefix and a 43-character secret). The prefix locates the row; the secret is checked against a stored hash in constant time. A key belongs to one workspace, carries scopes and an optional resource scope, can expire, acts with its owner's role, stops working when the owner leaves, and is created or revoked only from a signed-in session | Available now (WP-1.9) |
| Public embeds | **Embed token** sealed by the host's Data Protection, naming one resource, its workspace and expiry, with allowed origins on its row; accepted only by `/api/v1/public/*` and only from an allowed `Origin` | Available now (WP-1.9) |
| External sign-in | OIDC code flow with PKCE; OAuth 2.0 JWT bearer tokens for delegated programs | Designed — WP-9.1 (R3) |
| Agent webhooks | Per webhook: none, static header token, basic, HMAC signature with timestamp, or JWT; optional IP allow-list | Designed — WP-6.11 (R3) |
| Channel webhooks | The platform's signature, verified by the channel plugin | Designed — WP-8.6 (R4) |
| MCP server | API key, as programs | Designed — WP-8.8 (R4) |
| Identity providers | **Provisioning token** `Bearer prismrag_scim_<prefix>_<secret>`, made by a platform administrator, hashed like an API key; accepted only under `/api/v1/scim/v2`, which accepts nothing else | WP-10.1 (R5, in review) |

**Local accounts.** Passwords are hashed with Argon2id (19 MiB of memory, two passes, one lane, a random 16-byte salt per password), which is memory-hard as FR-ID-002 asks; each hash names its own cost, and a hash of a lower cost, or a PBKDF2 hash made before release 1.0, is replaced at the next sign-in. Repeated failures lock an account, and every failed sign-in gets the same answer. Registration is closed by default (or open, or invitation-only). Reset and confirmation tokens are single-use, and only their SHA-256 is stored.

**Second factors.** An account may have an authenticator app (TOTP, RFC 6238; the secret in the secret store, a code accepted once within one step of clock skew), passkeys (ASP.NET Core Identity's passkey handler, which checks origin, relying party, challenge, signature and counter) and ten single-use recovery codes kept as hashes. Signing in to such an account is the password (or provider), then the second factor at `/api/v1/auth/second-factor`; a wrong second factor counts towards the lockout. The session records the methods in `amr` claims. See [Two-step verification](../guide/workspaces-and-accounts.md#two-step-verification).

**Bootstrap.** No account exists on an empty database. The host exposes `POST /api/v1/auth/bootstrap` once, guarded by a code printed to the host log (or set by configuration for automated installs), or the operator runs `prismrag admin bootstrap` (FR-ID-006).

**Sessions.** 8 hours sliding, 7 days absolute by default; sign-out and a password reset revoke the records.

## Workspace resolution

After authentication and before authorization, the request's workspace is resolved into `IWorkspaceContext`: the credential's own workspace (an API key belongs to one, and a header naming another is refused); otherwise the `X-Workspace-Id` header, with the caller's membership checked (a non-member gets 404); otherwise the signed-in user's personal workspace. A background job takes its workspace from the job envelope. A workspace that requires a second factor then refuses, with `403 workspace.mfa_required`, a member without one, a session opened without it and a key whose owner has none (`IWorkspaceAccessPolicy`); routes on the caller's own account are not refused.

## Authorization

A request is allowed when all four hold ([design 07 §3](../../../design/07-api-security-operations.md#3-authorization), WP-1.10):

1. An **authenticated principal** with an active status.
2. **Membership** of the resolved workspace, with a role: `owner`, `admin`, `editor` or `viewer`.
3. For keys and tokens, a **scope** covering the operation (`datasets:read`, `datasets:write`, `chat:use`, `agents:run`, `admin`, …) and, if the key has a resource scope, the target within it.
4. **Permission** for the action on the resource, from the role matrix and the resource's owner and sharing scope.

| Action on a shareable resource | Allowed for |
|---|---|
| Read, use | The owner; any member when its scope is Workspace |
| Edit content and configuration | Editor, Admin and Owner roles: the resource's owner when Private, any of them when Workspace |
| Delete; change the sharing scope | The resource owner with Editor or above; workspace Owner and Admin |
| Manage workspace-level configuration | Workspace Owner and Admin |

A demoted owner keeps read access but loses edit rights. Assistants and conversations are private to their creator.

**Explicit grants (FR-ID-024, WP-10.2).** A dataset, agent, pipeline, memory or search app can be granted to a member of its workspace or to a provisioned group with a role — `viewer` (read and use), `editor` (also change it) or `admin` (also delete it, change its sharing scope and manage its grants). Grants are read *after* the matrix above: where the matrix refuses, the highest role the caller holds on the resource, directly or through a group of theirs, decides; a private resource a grant names is found. A grant only adds, never lets in a non-member, never gives a workspace-level permission, and applies to a key as to its owner after the key's scope; a document follows its dataset's grants. Lists and the dataset catalogue that retrieval reads include granted resources. Who may change a resource's sharing scope manages its grants: `GET`, `POST …/{id}/grants`, `DELETE …/grants/{grantId}`.

**Document access lists (FR-CON-011, WP-10.2).** A connector that reports permissions (Google Drive, and the test connector) gives each item's readers at the source; the platform maps users by address and groups by provider id or name, keeps the list on the document, and writes the mapped principals into the index field `acl_principals`. Retrieval's step 150 (`AclFilterStep`) and the chunk reader of the agentic tools and the MCP server filter every read to open documents and to those whose list names the caller or a group of theirs; the workspace's owners and admins, and a dataset's owner, read every document. Every route that names a `{documentId}` answers 404 for a document its list keeps from the caller, and the list of documents leaves it out. A source principal no one answers to gives no one access; `anyone` or a domain opens the document. A permission change at the source reaches the index at the next sync, or at a permission sync, without ingesting the document again ([design 07 §3.3](../../../design/07-api-security-operations.md#33-document-access-lists)). When a caller may not read a resource, the API answers **404, not 403**, so identifiers do not reveal what exists.

`IPermissionService` is the one decision point: `DecideAsync(permission, resource, scope, …)` (allow, deny-forbidden or deny-not-found), `CanAsync`, `EnsureAsync`, and `FilterReadable<T>` and `FilterReadableAsync<T>` (with grants) for list queries.

**Enforcement points.** Every route declares what it requires: `RequirePermission(permission, scope, resource kind)` (its filter resolves the resource through the kind's `IResourceRefResolver` and asks `DecideAsync` before the handler), `RequireSignedIn(reason)`, `RequirePlatformAdmin(…)` for administration routes, or `AllowAnonymousBecause(reason)` (for example `GET /api/v1/system/info`). A route under `/api`, `/openai` or `/mcp` that declares none fails the tests. An **authorization matrix test**, generated from endpoint metadata and the role matrix, calls every route as every role, as a non-member and with another workspace's ids, and asserts the outcome; a workspace-owned entity without an isolation seeder also fails it. A third suite, `AclIsolationSuite`, asks every entry point of retrieval as a member a document's access list leaves out, and fails on a route of the inference class it neither probes nor names. List queries apply `FilterReadable`; application services re-check permissions for operations reachable from several entry points; background jobs carry the initiating principal and workspace.

## Tenancy enforcement

Three independent layers (ADR-022), detailed in [Domain and data](domain-and-data.md#tenancy-and-row-level-security):

| Layer | What enforces it | Status |
|---|---|---|
| Application | Ambient `IWorkspaceContext`; a named EF Core query filter on every `IWorkspaceOwned` entity; `workspace_id` stamped on insert; saving another workspace's entity throws; `IgnoreQueryFilters` banned; `AcrossWorkspaces()` only inside an audited `SystemScope` | Available now (WP-1.2) |
| Database | Row-level security on every workspace-owned table, keyed on the session variable `prismrag.workspace_id`; the host's connection takes the non-owner role `prismrag_app`, which cannot bypass the policy | Available now (WP-1.2) |
| Search and blobs | `IndexScope` required by every search request; blob keys built only through factories that start with the workspace | Contracts and kits now; the real search store with WP-3.3 |

Reading another workspace's row fails at the application layer alone and at the database layer alone; the tests of WP-1.2 prove both separately. `SystemScope.Begin(reason)` is the only way across workspaces, is audited, and is forbidden in endpoints and request handlers by an architecture test.

## Secrets

| Aspect | Design | Status |
|---|---|---|
| Storage | Through `ISecretStore`; tables hold only a `SecretRef` | Port available now |
| Default provider | `secrets.dataprotection`: each secret encrypted with a purpose that names its workspace and kind; the key ring in the database (`data_protection_keys`), itself protected by a key-encryption key from the environment (`KeyEncryption: Key`) or a certificate (`KeyEncryption: Certificate`). Production refuses `KeyEncryption: None` | Available now (WP-1.6) |
| Rotation | Data Protection creates the next key before the current one expires (`KeyLifetime`, 90 days). `RotateKeysAsync` adds a key, retires the older ones so the new one takes over at once, and re-encrypts every secret; retired keys still read what they wrote | Available now |
| The hosts' own key ring | The session cookie, anti-forgery and embed tokens, the external sign-in state and the second-factor challenge are sealed by the hosts' own Data Protection, apart from the secret store's. Its key ring is the table `host_data_protection_keys`, shared by every API replica and worker under the application name `PrismRag`, each key encrypted with the key-encryption key (`PrismRag:Identity:DataProtection`, or `PrismRag:Security:KeyEncryptionKeyFile` with the secret store's); `Production` refuses `KeyEncryption: None`. The secret store's plugin and the hosts share `DatabaseKeyRing` | Available now (release 1.0, D-R1-01) |
| Vault providers | `secrets.vault` (Vault's transit engine wraps, KV version 2 keeps), `secrets.azure-key-vault` (an RSA key wraps, Key Vault secrets keep), `secrets.aws` (a KMS key wraps, Secrets Manager keeps): each secret encrypted in the host with a data key of its own (AES-256-GCM, bound to its scope and id), the data key wrapped by the vault's key, which never leaves the vault | Available now (WP-10.3) |
| Display and export | Only a masked suffix through the API; exports contain names, never values | With the features that hold secrets |
| Logging | A redacting logger factory (`RedactingLoggerFactory`, fed by `SecretRedactor`) in front of every log provider masks properties with secret-like names and every value the secret store has stored or revealed in the process, for an hour after its last use; a log-capture test asserts that no fixture secret value reaches a provider | Available now (WP-1.6) |

The `secrets` table is the one workspace-owned table without row-level security: isolation there is cryptographic, since a row moved to another workspace does not decrypt.

## Request pipeline and API safety

Order on the API host ([design 07 §1.2](../../../design/07-api-security-operations.md#12-request-pipeline)): forwarded headers (from trusted proxies only) → request id and trace → exception handler to problem details → authentication → rate limiter (by credential and endpoint class, after authentication) → request size limits → workspace resolution → authorization → idempotency filter (`Idempotency-Key` on POST) → validation → handler → audit.

- **Errors** are RFC 9457 problem details with a stable `code` and the `traceId`; an unhandled exception is answered with `internal.error` and nothing about the cause, in every environment (WP-1.11).
- **Rate limits** today cover the classes authentication, management and public embed, in fixed one-minute windows per class and partition; inference, uploads and webhooks join with their routes. Quotas arrive with WP-9.3.
- **Audit**: security events and audited actions are written to `audit_events`, append-only and hash-chained; `GET /api/v1/admin/audit/verify` checks the chain (WP-1.11).
- **User content** is served with `Content-Disposition: attachment` and `X-Content-Type-Options: nosniff`; the web client renders Markdown through a sanitising pipeline.

## Threat model highlights

The baseline from [design 07 §5](../../../design/07-api-security-operations.md#5-threat-model-summary); the review of every module against it (WP-9.10), with its findings, is the [threat-model review](threat-model-review.md).

| # | Threat | Mitigations | Status of the main mitigation |
|---|---|---|---|
| T1 | Cross-workspace access through a crafted id | Ambient scope, query filters, row-level security, mandatory `IndexScope`, 404 for foreign ids, isolation suite | Available now |
| T2 | A stolen database dump yields working credentials | Hashed keys and tokens; envelope-encrypted secrets with keys outside the database | Available now |
| T3 | Prompt injection in documents or tool results | Retrieved and tool content delimited as data with standing instructions; side-effect tools need explicit configuration and may require approval; least-privilege credentials | Designed (Phases 4 and 6) |
| T4 | Server-side request forgery (URL ingestion, HTTP nodes, tools, connectors, MCP, webhooks) | One guarded HTTP handler: resolve, reject private, loopback, link-local and metadata ranges, pin the address, re-validate redirects, cap size and time | Designed (WP-2.8, WP-6.8) |
| T5 | Code execution through Code nodes | Sandbox port only, no host mounts, network or secrets, resource limits, non-root | Designed (WP-6.10) |
| T6 | Malicious upload | Content sniffing, size, page and bomb limits, optional scanning hook (`IContentScanner`), native parsing in a child process | Designed (Phases 3, 5, WP-9.10) |
| T7 | Cross-site scripting from model output or documents | Sanitising Markdown pipeline, no raw HTML, strict content security policy, `nosniff` | Partly (web shell); with the chat UI |
| T8 | Cross-site request forgery and session theft | Same-site HTTP-only cookies, anti-forgery tokens, CORS deny-by-default, origin-checked embed tokens | Cookies, anti-forgery and embed-token origin checks available now |
| T9 | Credential stuffing and enumeration | Rate limits, lockout, uniform answers, optional second factors, workspaces that require one | Available now; second factors with WP-10.1 (in review) |
| T10 | Denial of service by expensive requests | Rate limits and quotas, bounded queues, request, token and step limits | Partly |
| T11 | Malicious or vulnerable plugin | Compiled-in by default; dynamic loading off unless enabled and allow-listed by SHA-256; dependency scanning; declared licences and native dependencies | Available now ([Configuration and loading](../extending/configuration-and-loading.md#dynamic-loading)) |
| T12 | Webhook spoofing and replay | Timestamped signatures, constant-time comparison, IP allow-list via trusted proxies | Designed (WP-6.11) |
| T13 | Tampering with audit history | Append-only table, hash chain, restricted role, export | Available now (export later) |
| T14 | Sensitive content in telemetry | Content capture off by default, redaction hook, log-scrubbing test | Partly (log redaction now) |
| T15 | Supply-chain compromise | Locked package versions, vulnerability and licence scanning (`./build.ps1 scan`), SBOM, signed images, pinned base images | Partly (locked versions and scanning now) |

## Related

- [Domain and data](domain-and-data.md) (tenancy layers, tables), [System overview](system-overview.md), [AI runtime](ai-runtime.md) (tools, sandbox)
- [Extending: configuration and loading](../extending/configuration-and-loading.md) (plugin trust, allow-list)
- [Guide: workspaces and accounts](../guide/workspaces-and-accounts.md), [administration](../guide/administration.md); [Operate: security hardening](../operate/security-hardening.md)
- Specification: [design 07 — API, security and operations](../../../design/07-api-security-operations.md); ADR-013, ADR-014, ADR-022 in [design 09](../../../design/09-architecture-decision-records.md); [implementation phase 1](../../../implementation/02-phase-1-platform-core.md)
