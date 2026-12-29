# L08 — Identity and Policy

How a caller is authenticated, how a permission is decided, how policy is modelled and evaluated, how a secret travels, how requests are limited, and which actions are audited. The Identity module is Prism-RAG's, moved; the policy model and the mapping to the components are new.

## 1. Authentication

One request, one scheme. The host tries them in this order and stops at the first that applies.

| Scheme | Presented as | Yields |
|---|---|---|
| Session | The cookie `__Host-prism-studio`, with the header `X-CSRF-Token` on every method that is not safe | A user |
| API key | `Authorization: Bearer psk_<prefix>_<secret>` | A workspace, a scope, and optionally a user the key acts for |
| Embed token | In the path of the public routes, `/api/v1/public/apps/{token}/…`, where `{token}` is `pet_<prefix>_<secret>`; never on a workspace's routes, where it is refused as a credential that is not valid there | One app, a visitor (section 1.2) |
| Service token | `Authorization: Bearer <JWT>` signed by this deployment, audience `prism-studio` | A service principal. Used by a runtime host that reads artefacts over HTTP |
| Webhook, channel | By the route itself (L07, sections 7.2 and 10) | An app |
| Development key | `Authorization: Bearer <value>`, a value of at least 24 characters from `Prism:Studio:Development:Keys`, tried after an API key | A member of one workspace (subject, role, groups) or a key (subject, apps). Compared by SHA-256 in constant time; refused in the environment `Production`. For development and tests without sign-in or API keys set up |
| None | — | Anonymous. Only the sign-in routes, the public keys and health accept it |

### 1.1 Sessions

| Topic | Design |
|---|---|
| The cookie | `Secure`, `HttpOnly`, `SameSite=Lax`, path `/`, the `__Host-` prefix. Its value is an opaque identifier of 256 bits. The row in `user_sessions` holds its SHA-256, the user, the second-factor state, the address and agent it was made from, and its two expiry times |
| Lifetimes | Idle 8 hours, absolute 7 days, both settings. Each request moves the idle expiry at most once a minute |
| The forgery token | A value bound to the session, sent as a readable cookie and required back in a header (double submit, with the session's key as the HMAC key) |
| Password | Argon2id, parameters from settings, with rehash on sign-in when they change. A sign-in compares in constant time, and takes the same time for an unknown account |
| Passkeys | WebAuthn. A passkey can be the only credential of an account, and is then also its second factor |
| Second factor | Time-based codes (30 seconds, one step of tolerance, a used code refused), passkeys, and ten recovery codes stored as hashes. A session made with a password alone is `mfa_pending` until the second factor is given, and can reach only the second-factor routes |
| External sign-in | OpenID Connect, authorisation code with PKCE, `state` and `nonce` bound to a pre-sign-in cookie. The identity token's `sub` and issuer find `user_logins`; a first sign-in links to an account by verified email where the provider is trusted for that, and otherwise needs an invitation |
| Guessing | 5 failures for an account in 15 minutes delay the next attempt, doubling up to 15 minutes; 20 failures from one address in 15 minutes do the same for that address |
| Sign-out | Deletes the row. "Sign out everywhere" deletes all rows of the user |

### 1.2 Keys and tokens

| | API key | Embed token |
|---|---|---|
| Form | `psk_` + 12 characters of prefix + `_` + 43 characters of secret (256 bits, base64url) | `pet_` + the same |
| Stored | The prefix, and the SHA-256 of the whole. The value is shown once | The same |
| Lookup | By prefix, then a constant-time comparison of the hash | The same |
| Scope | A list of permissions and, optionally, of apps | Exactly one app |
| Bound to | A workspace; optionally a user, whose permissions cap the key's | An app and a list of allowed origins |
| Expiry | Optional; a key unused for 90 days is flagged | Optional |

An embed token is made at `POST /embed-tokens` with `{ "app", "name"?, "origins", "expiresAt"? }` (the app in the body), by a caller who holds `Publish` on the app; its value is in that answer alone. It is a caller of its own kind (`CallerKind.Embed`, the principal `embed:<prefix>`): it opens exactly its one app, whatever the app's access, and nothing else. Each visitor of a token has an identity of their own: a random identifier in the cookie `prism-visitor` (`HttpOnly`, `Secure`, `SameSite=None`, `Partitioned`), protected by Data Protection, scoped to the token's public routes and bound to the token that made it, so that a visitor reads only their own sessions and runs.

A secret scanner pattern for both prefixes is published with the product, so that a key committed to a repository can be found.

## 2. The workspace of a request

```
1. The path names it: /api/v1/workspaces/{workspace}/…
2. A user:      require a row in workspace_members, or is_operator for the operator routes
   A key:       require key.workspace_id == workspace
   An embed token, a webhook, a channel: the workspace is the app's; the path does not name one
3. Require workspaces.state == 'active' (or 'suspended' for reads by an administrator, 'provisioning' for its own status)
4. Open the scope: WorkspaceContext.Begin(workspace, principal)
   which sets the ambient workspace for stores, and for logs and spans the attribute prism.tenant.id
```

A header never names the workspace. In `single` tenancy mode, step 2 is replaced by the one configured workspace and an implicit owner.

Every workspace comes into being the same way, so that step 3 holds for each: `WorkspaceLifecycle.CreateAsync` writes its row in `provisioning`, its owner's membership, the default policy, a provisioning row for each component and the operation `create` in one transaction, and queues the saga's job (L06, section 6). The saga makes it `active` once Prism Gateway and Prism-Agents have it, and records `studio.workspace.created`. `POST /workspaces` creates through it with the person signed in as the owner; the single-mode bootstrap with the implicit owner; and the development command `prism-studio dev publish-plan` (L11, section 6), for a workspace it names that does not exist, with the implicit owner and `system:dev-publish-plan` as the operation's requester. None of them writes a workspace `active` directly: the workspace serves requests once a host that runs the saga has carried it there.

A person's principal takes, in step 4, their role's permissions in every component (section 3.3) and their role as one more group, `role:<role>` (`WorkspaceRoles.ToGroup`: `role:viewer`, `role:builder`, `role:admin`, `role:owner`). A group of the directory whose name begins with `role:` is dropped, with a role or without one, so that only the membership gives a role's group. The group is what an approval assigned to a role names: Studio's inbox matches an assignee `role:<role>` or `group:role:<role>` by it, and the components see it among the caller's groups (L06, section 2.1). A key, an app and a service carry no role and no role's group.

## 3. Permissions

### 3.1 The check

```csharp
public interface IPermissionService
{
    ValueTask<bool> CheckAsync(Principal principal, Permission permission, ResourceRef? resource, CancellationToken ct);
}

public sealed record ResourceRef(string Kind, string Id) { public UserId? Owner { get; init; }  public SharingScope Sharing { get; init; }  public ResourceRef? Parent { get; init; } }
```

```
Check(principal, permission, resource):
  role = principal's workspace role                       // none for an app principal: apps are checked in L07, section 8
  if role grants permission workspace-wide                -> allow
  if resource is null                                     -> deny
  if resource.Owner == principal.User and permission is within what an owner of a resource may do -> allow
  if resource.Sharing == Workspace and permission is Read, and role >= viewer -> allow
  g = the strongest grant on resource, or on resource.Parent, for the user or any of their groups
  if g grants permission                                  -> allow
  deny
```

A design's parent is its solution, and an app's parent is its solution, so a grant on a solution reaches what is in it. Grants are read once for a request and cached in its scope.

### 3.2 Roles

| `Permission` | Viewer | Builder | Admin | Owner |
|---|---|---|---|---|
| `Read` (shared resources) | ● | ● | ● | ● |
| `UseApps` | ● | ● | ● | ● |
| `Create`, `Edit`, `Delete` (own designs, catalogue items, context layers) | | ● | ● | ● |
| `EditAny` | | | ● | ● |
| `RunTests` | | ● | ● | ● |
| `Publish`, `SetLive` | | ● | ● | ● |
| `ReadRuns` (own apps), `ReadRunContent` (own apps) | | ● | ● | ● |
| `ReadAllRuns`, `ControlRuns` | | | ● | ● |
| `DecideAssigned` | ● | ● | ● | ● |
| `DecideAny` | | | ● | ● |
| `ManageCatalogue` (models, secrets, MCP, sandboxes, required guardrails) | | | ● | ● |
| `ManagePolicy`, `ManageMembers`, `ManageKeys`, `ViewUsage`, `ReadAudit` | | | ● | ● |
| `Grant` (on any resource; on one, its owner or a grant's owner) | | | ● | ● |
| `DeleteWorkspace`, `TransferOwnership` | | | | ● |

A resource grant gives, on that resource: `reader` → `Read`, `UseApps`; `editor` → those and `Edit`, `RunTests`, `Publish`; `owner` → those and `Delete`, `SetLive`, and granting to others.

### 3.3 The map to the components

One static table, `PermissionMap`, public in the Workspaces contracts, read by the workspace context, `ComponentCallers` and `IServiceTokenSource`. A principal carries its role's permissions in every component at once (`For(role)`), since they never collide; a plane gives each component only its own (L06, section 2.1).

```csharp
public static class PermissionMap
{
    public static IReadOnlySet<string> For(WorkspaceRole role, string component);
    public static IReadOnlySet<string> For(WorkspaceRole role);                         // every component's, as one set
    public static IReadOnlySet<string> ForApp(string component);                       // the least that running needs (L07, section 8)
    public static IReadOnlySet<string> ForSystem(string reason, string component);     // "provisioning", "offboarding", "scheduler", "retention",
                                                                                        // "catalogue", "operator", "evaluation"
}
```

| Role | `prism-agents` | `prism-gateway` | `prism-workflow` | `prism-rag` |
|---|---|---|---|---|
| Viewer | `runs.start`, `runs.read`, `runs.answer`, `approvals.decide` | — | — | `rag.knowledge.read` |
| Builder | + `runs.read_content`, `runs.cancel` | `gateway.usage.read` | — | + `rag.knowledge.create`, `rag.knowledge.write`, `rag.templates.publish`, `rag.sources.manage` |
| Admin | + `runs.suspend`, `sessions.continue_any`, `settings.read`, `settings.write`, `policy.write`, `data.delete`, `audit.read`, `audit.export`, `audit.verify` | + `gateway.settings.read`, `gateway.settings.write`, `gateway.connections.check` | `prism.workflow.approve`, `prism.workflow.erase` | + `rag.admin.manage` |
| Owner | + `tenants.export` | + `gateway.tenants.export` | The same | The same |
| An app | `runs.start`, `runs.read`, `runs.read_content`, `runs.answer` | — | — | `rag.knowledge.read` |
| System, `offboarding` | `tenants.manage`, `data.delete` | `gateway.tenants.delete` | `prism.workflow.erase-tenant` | `rag.admin.manage` |
| System, `provisioning` | `tenants.manage`, `settings.read`, `settings.write`, `policy.write` | `gateway.settings.read`, `gateway.settings.write` | — | `rag.admin.manage` |

Prism-RAG's column holds its own tenant-wide permissions (its `RagPermissions`, in the suite's form `rag.<resource>.<action>`), which Prism-RAG reads from the claim `prism_permission` by default. A deployment with a context layer therefore configures no map of claims or roles on Prism-RAG: it trusts Studio as an issuer and reads the permissions the token carries (L06, section 2.2; L11, section 7.2). Prism-RAG's grants and the datasets' sharing narrow them further, as Studio's own checks narrow the other components'. A person retrieving at run time carries `rag.knowledge.read` alone (L06, section 7.3).

Of Prism AI Workflow's permissions only `prism.workflow.approve`, `.erase` and `.erase-tenant` exist. Starting an instance, reading it, controlling it and deciding an approval assigned to the caller are authorised in process by the tenant the caller passes and by the approval's assignees (L06, section 2.1), so they have no permission strings.

`PermissionMapTests` holds two things: every permission named here exists in the component's own list (read from its constants; Prism AI Workflow's from its options' defaults, since it has no constants), and every permission of a component is either mapped or on a short list of ones Studio deliberately never uses.

The components' permissions cover a tenant, not "the runs of my apps". Studio narrows before it calls: a viewer or a builder reaches a run only through its `run_links` row, after `Check(principal, ReadRuns, app)`. Whoever started a run reads it and may cancel it; the cancellation is asked of the component as the app, which may. A key reads the runs of the apps it may use.

## 4. Policy

### 4.1 The model

```csharp
public sealed record DeploymentPolicy                    // Prism:Studio:Policy, validated at start-up
{
    public ModelPolicy Models { get; init; } = new();
    public ToolPolicyRules Tools { get; init; } = new();
    public SandboxPolicyRules Sandbox { get; init; } = new();
    public LimitSettings LimitCeiling { get; init; } = Defaults.LimitCeiling;
    public ApprovalFloors Approvals { get; init; } = new();
    public ContextPolicy Context { get; init; } = new();
    public bool AllowContentCapture { get; init; }
    public bool AllowAnonymousApps { get; init; } = true;
    public bool AllowUnsignedWebhooks { get; init; }
}

public sealed record WorkspacePolicy                     // workspace_policies.policy
{
    public ModelPolicy Models { get; init; } = new();
    public ToolPolicyRules Tools { get; init; } = new();
    public SandboxPolicyRules Sandbox { get; init; } = new();
    public LimitSettings LimitCeiling { get; init; } = new();
    public ApprovalRules Approvals { get; init; } = new();
    public ContextPolicy Context { get; init; } = new();
    public PublishingRules Publishing { get; init; } = new();
    public bool CaptureContent { get; init; }
    public bool TestsObeyPolicy { get; init; } = true;
    public bool BuildersMayDecideOwnTests { get; init; } = true;
}

public sealed record ModelPolicy        { public IReadOnlyList<string>? PermittedConnections { get; init; }  public IReadOnlyList<string>? PermittedModels { get; init; } }
public sealed record ToolPolicyRules    { public string? MaxRisk { get; init; }  public IReadOnlyList<string>? AllowedTools { get; init; }
                                          public IReadOnlyList<string>? AllowedHosts { get; init; }  public IReadOnlyList<string>? McpHosts { get; init; } }
public sealed record SandboxPolicyRules { public string? MinimumIsolation { get; init; }  public JsonElement? WidestLimits { get; init; }  public bool? Allowed { get; init; } }
public sealed record ApprovalRules      { public IReadOnlyDictionary<string, ApprovalRule> ByRisk { get; init; } = …; }       // ReadOnly, StateChanging, Destructive
public sealed record ApprovalRule(bool Required) { public IReadOnlyList<string> AssignTo { get; init; } = [];  public int RequireApprovers { get; init; } = 1;
                                                   public TimeSpan ExpiresAfter { get; init; } = TimeSpan.FromHours(24);  public string OnExpiry { get; init; } = "reject"; }
public sealed record ContextPolicy      { public bool? Allowed { get; init; }  public IReadOnlyList<string>? AllowedBindings { get; init; } }
public sealed record PublishingRules    { public bool SecondApprover { get; init; }  public IReadOnlyList<string> Approvers { get; init; } = []; }
```

A null list means "no narrowing at this level". An empty list means "nothing".

### 4.2 The effective policy

```csharp
public sealed record EffectivePolicy(int Version, …);    // the same shape, with nothing null

EffectivePolicy Combine(DeploymentPolicy d, WorkspacePolicy w, int version):
    list rules      : null ∩ x = x;  a ∩ b = the members of both
    MaxRisk         : the lower of the two (ReadOnly < StateChanging < Destructive)
    MinimumIsolation: the higher of the two
    limits          : for each limit, the lower of the two; a null is "no limit at this level"
    WidestLimits    : for each sandbox limit, the lower
    approvals       : Required = d.floor.Required or w.Required; RequireApprovers = the higher; ExpiresAfter = the shorter
    booleans that allow (Sandbox.Allowed, Context.Allowed, CaptureContent): d and w
```

`Combine` is total and monotone: no value of a workspace's policy can make the result wider than the deployment's. `PolicyMonotonicityTests` generates pairs of policies and asserts it.

A workspace's policy is stored only if it is itself within the deployment's (`studio.policy.exceeds_deployment`, naming the rule). The deployment's can change under it at a restart; `Combine` then narrows the result, and the next save of the workspace's policy is asked to fit.

### 4.3 Checking a design

Validation pass 6 (L03, section 3.1) is `PolicyCheck.Check(document or plan, EffectivePolicy)`: one small function for each rule, each returning findings with the rule's own name in the arguments, so that the message can say "the workspace allows tools up to StateChanging; this tool is Destructive".

`POST /policy:preview` runs it over the plans of every live version of the workspace against the policy that is about to be saved, and returns the apps that would be affected (STU-GOV-2, design 04, section 9). It reads plans from `published_artefacts`, not documents, so it checks what would actually run.

### 4.4 Where each rule is enforced at run time

| Rule | Enforced by | From |
|---|---|---|
| Permitted models, connections; quotas | Prism Gateway | Its tenant settings, which Studio edits in place |
| Tool risk ceiling, allowed tools, hosts, MCP servers | Prism-Agents | `TenantSettings.Tools`, projected |
| Approval by risk | Prism-Agents, raising into Prism AI Workflow's queue | The tenant's approval policy, projected |
| Sandbox isolation and limits | Prism-Agents | `TenantSettings.Sandbox`, projected |
| Limit ceiling | Prism-Agents | `TenantSettings.LimitCeiling`, projected |
| Limits of a flow | The executor base | The flow plan |
| Hosts of `http-request` | The outbound guard, in the node | The effective policy, read by the runtime pack from `workspace_policies` through the artefact reader's connection |

The last row is the one rule the runtime pack reads from Studio's data beyond artefacts and its effect ledger: a small, cached read of the workspace's allowed hosts, refreshed every 60 seconds.

## 5. Secrets

![How a secret is written once and read at the moment of use](images/secret-flow.svg)

| Rule | Detail |
|---|---|
| The store | The host's `Prism.Gateway.ISecretProvider`, which the components read as well. Studio adds a writer interface, `ISecretWriter`, implemented for each provider that can write (Data Protection over PostgreSQL, Azure Key Vault, HashiCorp Vault, AWS Secrets Manager). A provider that cannot write is filled by the operator, and Studio's secret screen then only lists names |
| Names | `studio/<workspace>/<name>`. A workspace cannot name another's |
| In a plan and a setting | The short name. The runtime resolves it with the run's workspace, never with a workspace from the plan |
| Reading | At the moment of use, by the process that makes the call: a tool source, an MCP header, a channel plugin, the context plane's credential |
| Redaction | The host's redactor is given every secret a run resolved, for the life of the run, so that an echo of it in a tool's result is masked before it reaches a log, an event or the model |
| Rotation | A new value under the same name. Nothing is republished |

## 6. Rate limits

Fixed windows in PostgreSQL, so that a limit holds across instances.

```sql
INSERT INTO prism_studio.rate_counters (key, window_start, count)
VALUES ($key, date_bin($window, now(), TIMESTAMPTZ 'epoch'), 1)
ON CONFLICT (key, window_start) DO UPDATE SET count = rate_counters.count + 1
RETURNING count;                                             -- over the limit: 429 with Retry-After = the window's end
```

| Limit | Key | Default |
|---|---|---|
| Sign-in attempts | `signin:acct:<hash>`, `signin:addr:<address>` | Section 1.1 |
| App requests | `app:<id>` | 600 a minute |
| App requests of one caller | `app:<id>:<visitor or user or key>` | 30 a minute |
| Publications | `publish:<workspace>` | 60 a minute |
| Test runs | `test:<workspace>:<user>` | 30 a minute |
| API, per key | `key:<prefix>` | 1,200 a minute |

A local token bucket in each instance sits in front of the table and admits without a query while it has tokens for the key; it is refilled from the table's remaining count. The table is therefore asked about once a second for a busy key, not once a request.

Limits on tokens and cost are not here. They are Prism Gateway's quotas.

## 7. Audit records

Written through `IAgentPlane.WriteAuditAsync`, or to `audit_outbox` when the design part runs apart (L06, section 9). Each is an `AuditEntry(ActorKind, ActorId, Action, TargetKind, TargetId, Outcome, Details, Run?, TraceId?, At)`.

| Action | Target | Details |
|---|---|---|
| `studio.signin`, `studio.signin.failed`, `studio.signout` | `user` | method, address |
| `studio.mfa.added`, `studio.mfa.removed` | `user` | kind |
| `studio.member.added`, `.removed`, `.role_changed` | `user` | from, to |
| `studio.invitation.sent`, `.revoked` | `invitation` | role |
| `studio.grant.added`, `.removed` | The resource | principal, role |
| `studio.group.added`, `.changed`, `.removed` | `group` | name, role; from, to |
| `studio.solution.created`, `.renamed`, `.deleted` | `solution` | slug; name |
| `studio.design.created`, `.deleted` | `design` | slug |
| `studio.design.exported` | `design` | the format (`prism.workflow/1.0`), the version exported, the document's SHA-256; recorded only when a document was written |
| `studio.key.created`, `.revoked` | `api_key` | prefix, scope |
| `studio.workspace.created`, `.suspended`, `.resumed`, `.deleted`, `.exported` | `workspace` | each component's report |
| `studio.policy.changed` | `workspace` | version, a JSON Patch of the policy |
| `studio.model_settings.changed` | `workspace` | the component's version, a patch with secret names only |
| `studio.catalogue.changed` | `tool`, `mcp_server`, `skill`, `guardrail`, `sandbox_profile`, `context_binding` | the registration hash before and after |
| `studio.mcp.tools_accepted` | `mcp_server` | hash before and after, tools added and removed |
| `studio.secret.set`, `.rotated`, `.deleted` | `secret` | name |
| `studio.design.published` | `design` | number, document hash, each artefact's reference and hash, policy version |
| `studio.context.activated` | `design` | number, reapply mode |
| `studio.app.live_changed`, `.live_requested`, `.live_refused` | `app` | from, to, by, the approver |
| `studio.app.access_changed` | `app` | from, to |
| `studio.test.self_decided` | `run` | the request, when a builder decided an approval of their own test |
| `studio.operator.read` | `workspace` | what, and the reason of the system scope |
| `studio.user.exported`, `.erased` | `user` | each component's report |
| `studio.privacy.requested` | `subject` | kind (`export`, `delete`), the request; `reason` when Studio asked itself. An administrator's request is theirs; the erasure that a deleted account starts (a SCIM deletion, which publishes `identity.user_deleted`) is asked in each of the person's workspaces by the system actor `system:privacy` with the reason `identity.user_deleted` (L11, section 3) |

Content is never a detail: a document hash, a patch of settings, a count. A value that could be a secret is replaced by its name. `AuditCoverageTests` drives every route that changes state and asserts that a record of the action in this table was written.
