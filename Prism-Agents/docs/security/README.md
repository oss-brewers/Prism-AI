# The security model

This page explains how Prism-Agents keeps tenants apart, decides who may do what, protects content and secrets, records what happened, and
contains code that a model wrote. It is for the developer who builds a host and the operator who runs it. Each section links to the page
with the details.

The rule behind all of it: a check that cannot be evaluated denies. A resolver, an authorizer, a guardrail, a hook or a store that throws or
does not answer in time refuses the operation rather than lets it through. [The fail-closed inventory](fail-closed-inventory.md) lists
every such check with the tests that prove it.

## What a host must provide

Prism-Agents ships safe defaults, and some of them refuse everything until the host replaces them.

| Interface | Default | What a production host does |
|---|---|---|
| `ITenantResolver` | None: the host chooses single-tenant or gives a resolver | `UseTenantResolver(TenantResolvers.FromClaim("tenant_id"))`, or a resolver of its own ([tenancy](tenancy.md)) |
| `IPermissionAuthorizer` | Grants nothing | Registers an authorizer over its identity provider's roles or scopes (below) |
| `ISecretProvider` (Prism Gateway's) | Reads .NET configuration | A provider over the deployment's vault ([secrets](secrets-and-content-protection.md)) |
| `IKeyProvider` | None: content is stored unencrypted | `UseKeyProvider` over the deployment's key service ([content protection](secrets-and-content-protection.md)) |
| `IRedactor` | None: nothing is redacted, and the start-up log says so | `UseRedactor` with the deployment's patterns |

A host refuses to start outside the development environment with a development shortcut in place: `AuthorizeAllForDevelopment()`, the
`DevelopmentKeyProvider`, a tenant resolver that reads a request header which nothing checks against the caller, or the in-memory stores
(unless `Prism:Agents:Stores:InMemory:AllowInProduction` says so on purpose). The error names the setting and says what to do instead.

## Tenant isolation

Every run, session, file, audit record and setting belongs to one tenant, and every store call takes the tenant explicitly. In PostgreSQL
the isolation is also enforced by the database: every tenant-owned table has forced row-level security, so a query that forgets its tenant
returns nothing rather than another tenant's rows, and the runtime's login cannot bypass the policies. Reads across tenants (an operator's
list of tenants or runs, retention, tenant deletion) connect as a separate database role, `prism_agents_management`; the runtime's login
cannot read across tenants even if it tries ([the database](../operations/database.md)).

A tenant's settings can only narrow what the deployment allows: a tenant administrator cannot permit a tool, a hosted tool, a sandbox
destination or a quota above the deployment's ([tenancy](tenancy.md)).

## Permissions

Every operation a caller outside the host's code can reach — reading a run, deciding an approval, answering a question, cancelling a run,
changing a tenant's settings, exporting data, reading the audit trail — asks the host's `IPermissionAuthorizer` for one permission, in the
caller's tenant. A refusal is the error `auth.forbidden`, says nothing about the resource, and is recorded in the audit trail as
`authorization.refused`. Reads across tenants are asked in the reserved tenant `$system`, so no grant within a tenant reaches them.

The default authorizer grants nothing. A host maps its own roles to permissions:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Security/Protection.cs#authorizer -->
```csharp
// Maps the identity provider's roles to Prism-Agents' permissions. The default authorizer grants nothing.
public sealed class RoleAuthorizer : IPermissionAuthorizer
{
    private static readonly Dictionary<string, string[]> Grants = new(StringComparer.Ordinal)
    {
        ["agent-user"] = [Permissions.RunsStart, Permissions.RunsRead, Permissions.RunsAnswer],
        ["approver"] = [Permissions.RunsRead, Permissions.RunsReadContent, Permissions.ApprovalsDecide],
        ["tenant-admin"] = [Permissions.SettingsRead, Permissions.SettingsWrite, Permissions.PolicyWrite, Permissions.DataDelete],
    };

    public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
        ValueTask.FromResult(caller.FindAll(ClaimTypes.Role).Any(role => Grants.TryGetValue(role.Value, out var granted) && granted.Contains(permission)));
}
```

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Security/Protection.cs#register-authorizer -->
```csharp
services.AddSingleton<IPermissionAuthorizer, RoleAuthorizer>();
services.AddPrismAgents(configuration);
```

The permissions, and which operation and HTTP route needs which, are listed in [the permissions reference](../reference/permissions.md).
An authorizer that throws or does not answer within ten seconds refuses.

## Outbound connections and TLS

Every HTTP call to a destination that a model, a tool's argument or a tenant chose goes through the outbound guard
(`IGuardedHttpClientFactory`): `http_fetch`, MCP servers over HTTP, a tenant's model endpoint, lifecycle deliveries, Prism-RAG, the remote
sandbox executor. The guard:

- resolves the name itself and refuses private, loopback, link-local and metadata addresses, unless `Prism:Agents:Http:Outbound` allows a
  host by name (`AllowedHosts` for every client, `AllowedHostsByPurpose` for one family of clients, such as `sandbox` or `mcp`, which is the
  right place for the operator's own services);
- checks each redirect as a new destination (`MaxRedirects`);
- limits the time (`Timeout`, `ConnectTimeout`) and the size of an answer (`MaxResponseBytes`);
- requires `https` (`RequireTls`, true by default). Certificate validation cannot be turned off.

A refused destination is the error `outbound.blocked` and an `outbound.blocked` audit record.

Plain-text connections are an explicit choice on the connection that needs one, and the start-up log names each:

| Connection | Its own opt-in |
|---|---|
| The remote sandbox executor | `Prism:Agents:Sandbox:Remote:AllowPlainHttp`, plain `http` to the executor's host only |
| An MCP server over Streamable HTTP | `AllowPlainHttp` on its registration, to that server's host only |
| PostgreSQL | `Prism:Agents:Stores:PostgreSql:AllowInsecureTransport`; the command-line tool's `--allow-insecure-transport` |
| Every client of the guard at once | `Prism:Agents:Http:Outbound:RequireTls` set to false, which the start-up log warns of |

A per-connection opt-in never applies to a redirect from `https`, or to another host. See [the database](../operations/database.md) for the
PostgreSQL connections and [sandbox setup](../operations/sandbox-setup.md) for the executor.

## Secrets

Configuration and tenant settings hold references to secrets, never their values. A reference is resolved through the host's
`ISecretProvider` when it is needed, in the tenant's own scope for a tenant's reference, and kept for at most `Prism:Agents:Secrets:MaxAge`
(5 minutes) so that a rotated secret takes effect without a restart. A secret's value never reaches a log, a span, an event, the journal or
an export, and is masked in a tool's result if a tool reveals it. See [secrets and content protection](secrets-and-content-protection.md).

## Content: redaction and encryption

Content is what a user, a model or a tool said: messages, arguments, results, files. With a redactor registered, every store redacts
content before writing it, and logs and telemetry redact before emitting it. With a key provider registered, the durable stores encrypt
content with AES-256-GCM under per-tenant keys, and `prism-agents content rekey` re-encrypts old content under the current key. Telemetry
carries no content unless `Prism:Agents:Telemetry:CaptureContent` and the tenant's settings both turn it on. See
[secrets and content protection](secrets-and-content-protection.md).

## The audit trail

Every security-relevant action — a tool call, a denied call, an approval and its decision, a guardrail verdict, a sandbox execution, a
change of settings, policy or quota, a tenant's lifecycle, a deletion, an export, a refused authorization — is appended to its tenant's
audit chain. Records hold identifiers and hashes, never content. Each record carries the hash of the one before it, so a change, a removal
or an insertion is found by verification. See [the audit trail](audit-trail.md) and [the audit actions](../reference/audit-actions.md).

## Retention and deletion

Finished runs are kept for a period (90 days by default), and a tenant may choose a shorter or longer one within the deployment's bounds.
Runs, sessions, a user's data and a whole tenant can be deleted on request, and a tenant's data can be exported as one archive. See
[retention, deletion and export](retention-and-deletion.md).

## Code a model wrote

Code runs only in a sandbox, never in the host's process. Each sandbox has no network unless the deployment and the tenant both list a
destination, runs as an unprivileged user with no capabilities and a read-only root, and is held by limits on processor, memory, processes,
disk, output and wall-clock time. The deployment sets a minimum isolation level — by default the user-space kernel (gVisor) in a
multi-tenant deployment — and a provider that cannot establish it runs no code. See [code execution](../guides/code-execution.md),
[sandbox setup](../operations/sandbox-setup.md) and [what each isolation level stops](sandbox-isolation-levels.md).

## Reporting a vulnerability

See [the security policy](../../SECURITY.md).
