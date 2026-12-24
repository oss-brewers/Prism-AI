# L06 — Planes

How Studio calls each component: the two bindings of every plane, how identity travels on a call, how a component's types and errors are translated, and the two long-running coordinations that use the planes, the projection of settings and the life of a workspace.

## 1. Bindings

| Package | Registers | References |
|---|---|---|
| `Prism.Studio.Planes.InProcess` | `InProcessModelPlane`, `InProcessAgentPlane`, `InProcessRunPlane` | `PrismAI.Gateway.Abstractions`, `PrismAI.Agents.Abstractions`, `PrismAI.Workflow` |
| `Prism.Studio.Planes.Http` | `HttpModelPlane`, `HttpAgentPlane`, `HttpRunPlane` | Nothing of a component: generated clients of their OpenAPI descriptions |
| `Prism.Studio.Planes.Context` | `ContextPlane`, over `PrismAI.RAG.Client`, which itself runs in process or over HTTP | `PrismAI.RAG.Client` |

A plane is chosen by `Prism:Studio:Planes:<Plane>:Binding`. When the context plane is not enabled, `NullContextPlane` is registered: `IsAvailable` is false, `Bindings` is empty, and every other member returns the error `studio.context.not_installed`.

One contract suite, `PlaneContractTests<TPlane>`, runs against both bindings of each plane with the real component in the test host. A member that one binding cannot offer is listed in section 9, and the suite expects `studio.plane.unsupported` from it.

## 2. Identity on a call

Every member takes a `Principal`. A binding never takes the tenant from anywhere else.

### 2.1 In process

The components' management interfaces take the caller as a `ClaimsPrincipal` and authorise it themselves, through an authoriser that the host supplies and whose default denies. Studio's host supplies them.

```csharp
internal static class ComponentCallers
{
    public static ClaimsPrincipal For(Principal principal, string component) => new(new ClaimsIdentity(
    [
        new Claim("tenant_id", principal.Workspace.Value),
        new Claim("sub", principal.Subject),
        new Claim("prism_principal_kind", principal.Kind.ToString().ToLowerInvariant()),
        .. principal.Groups.Select(g => new Claim("groups", g)),
        .. principal.Permissions.Select(p => new Claim("prism_permission", p)),
    ], authenticationType: "prism-studio"));
}

internal sealed class StudioAgentsAuthorizer : Prism.Agents.Security.IPermissionAuthorizer
{
    public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
        new(caller.FindFirst("tenant_id")?.Value == tenant.ToString() && caller.HasClaim("prism_permission", permission));
}
// StudioGatewayAuthorizer : Prism.Gateway.IGatewayAuthorizer — the same check, with a null tenant allowed only for prism_principal_kind = system
```

| Rule | Detail |
|---|---|
| Where permissions come from | `PermissionMap.For(role, component)` (L08, section 3), intersected with what the app's scope allows when the principal is an app |
| The tenant check | The authoriser compares the claim with the tenant the component was asked about. A plane bug that passed the wrong workspace is refused by the component |
| Prism AI Workflow | Its API takes one authorisation policy for the mapped groups. In process, Studio calls its services and passes `user` and `tenantId` to each; the tenant is enforced by its stores' row-level security under `TenantScope.Begin(tenant)`, which the binding opens around every call |
| A system call | `Principal.Kind = System`, used only by the scheduler, retention, provisioning and offboarding, each with a named reason that goes into the audit record |

### 2.2 Over HTTP

```csharp
public interface IServiceTokenSource
{
    ValueTask<string> MintAsync(Principal principal, string audience, CancellationToken ct);
}
```

| Claim | Value |
|---|---|
| `iss` | The design part's public address |
| `aud` | `prism-gateway`, `prism-agents`, `prism-workflow` or `prism-rag` |
| `sub`, `tenant_id`, `groups` | The principal's |
| `prism_permission` | The permissions for that audience |
| `prism_principal_kind` | `user`, `app`, `service` or `system` |
| `prism_app` | The app's identifier, when the principal is an app |
| `iat`, `exp` | Now, and now plus at most 300 seconds |
| `jti` | A new identifier |

Signed with ES256 by a key of the host's key ring. The keys are published at `/.well-known/jwks.json` and rotated every 30 days, with the previous key accepted for one day. A token is cached for a principal and audience for at most half its lifetime.

Each component's host validates the issuer, the audience, the signature and the expiry, and reads the tenant from `tenant_id`. Prism Gateway's reference host reads `prism_tenant` today (STU-DEP-11); a deployment that uses it over HTTP configures its tenant claim, which that host allows.

## 3. In-process bindings

### 3.1 Model plane

| Member | Component call |
|---|---|
| `GetSettingsAsync` | `IGatewayAdministration.GetSettingsAsync(caller, tenant, ct)` → `TenantSettingsVersion?` |
| `UpdateSettingsAsync` | `IGatewayAdministration.UpdateSettingsAsync(caller, tenant, settings, expectedVersion, ct)` |
| `CheckConnectionAsync` | `IGatewayAdministration.CheckConnectionAsync(caller, tenant, connection, ct)` |
| `GetQuotasAsync`, `UpdateQuotasAsync` | `GetQuotasAsync` → `QuotaSnapshot`; `UpdateQuotasAsync(caller, tenant, TenantQuotas, ct)` |
| `ListModelsAsync`, `DescribeAsync` | `IModelCatalogue.ListModelsAsync(tenant, connection, ct)`, `DescribeAsync(tenant, ModelRef, ct)` |
| `ResolveAsync` | `IModelCatalogue.ResolveAsync(tenant, target, [], ct)` → `ResolvedRoute` |
| `EstimateCostAsync` | `DescribeAsync`, then `IModelCatalogue.EstimateCost(descriptor, input, output)` |
| `SumUsageAsync`, `QueryUsageAsync` | `IUsageReader.SumAsync(caller, tenant, UsageSumQuery, ct)`, `QueryAsync`; for an operator `SumAllTenantsAsync` |
| `GetChatClientAsync` | `IModelGateway.GetChatClientAsync(new ModelRequest { Tenant, Target, Use = new ModelUse(feature) { Lane, Tags } }, ct)` |
| `DeleteTenantAsync`, `ExportTenantAsync` | The same names on `IGatewayAdministration` |

`ModelSettings` mirrors `TenantModelSettings`: `Connections` (name, provider, endpoint, settings, the secret's name), `PermittedConnections`, `PermittedModels`, `Routes` (name and ordered model references), `Defaults` (by kind), `RateLimits`, `CaptureContent`, `RetentionDays`. Quotas are a separate document.

A target is parsed once, in one place: `route:<name>` → `ModelTarget.Route(name)`; `default:<kind>` → `ModelTarget.Default(kind)`; anything with a slash → `ModelTarget.Model(ModelRef.Parse(text))`; anything else is `studio.model.bad_target`.

### 3.2 Agent plane

| Member | Component call |
|---|---|
| `EnsureTenantAsync` | `ITenantAdministration.ReadSettingsAsync(caller, tenant, null, ct)`; when null, `CreateAsync(caller, tenant, new NewTenant { DisplayName, CreatedAt }, ct)` |
| `GetTenantSettingsAsync`, `UpdateTenantSettingsAsync` | `ReadSettingsAsync`, `UpdateSettingsAsync(caller, tenant, settings, expectedVersion, ct)` |
| `UpdateApprovalPolicyAsync` | `UpdateApprovalPolicyAsync(caller, tenant, TenantApprovalPolicy, ct)` |
| `StartRunAsync` | `IAgentRunner.StartAsync(request, ct)` → `RunHandle`, with the request below |
| `GetRunAsync` | `IRunHost.GetStateAsync(tenant, run, ct)` |
| `ReadEventsAsync` | `(await IAgentRunner.AttachAsync(tenant, run, ct)).ReadEventsAsync(afterSequence, includeTree, ct)`; with `follow` false, the host's `ReadEventsAsync(..., follow: false, ...)` |
| `AnswerAsync`, `DecideAsync` | `IRunHost.AnswerAsync(tenant, run, new RequestAnswer(requestId, approval, input, answeredBy, answeredAt), ct)`: an approval outcome for a decision, an input for a question |
| `CancelAsync`, `SuspendAsync`, `ResumeAsync` | The same names on `IRunHost` |
| `WriteAuditAsync` | `IAuditWriter.WriteAsync(tenant, new AuditRecordDraft { ActorKind, ActorId, Action, TargetKind, TargetId, Outcome, Run, TraceId, Details, At }, ct)`. A null workspace writes to the system chain |
| `QueryAuditAsync`, `VerifyAuditAsync`, `ExportAuditAsync` | `IAuditReader` |
| `DeleteSessionAsync`, `DeleteUserDataAsync`, `DeleteTenantAsync` | `ITenantAdministration.DeleteSessionAsync`, `DeleteUserDataAsync`, `RequestDeletionAsync`, each returning an operation |
| `ProbeSandboxAsync`, `RunInSandboxAsync` | `ISandboxProvider.ProbeIsolationAsync`; `AcquireAsync(SandboxSpec)`, one execution, `EndSessionAsync` |

```csharp
new RunRequest
{
    Agent = start.Agent, AgentVersion = start.Version,           // always set
    Input = start.Input,                                         // IReadOnlyList<ChatMessage>
    Session = start.Session, Run = start.Run,                    // the run id is made by Studio, so that run_links can be written first
    IdempotencyKey = start.IdempotencyKey,
    Caller = ComponentCallers.For(by, "prism-agents"), Tenant = tenant,
    User = start.User is { } u ? new RunPrincipal(u) : null,
    Limits = start.Limits, Mode = start.Detached ? RunStartMode.Detached : RunStartMode.Interactive,
    DryRun = start.DryRun, WhenSessionBusy = SessionBusyBehavior.Refuse,
    UserTokens = start.UserTokens,                               // audience -> token, for retrieval as the user
    Metadata = start.Metadata,                                   // prism.studio.app, .design, .version, .mode
}
```

`AgentTenantSettings` mirrors `TenantSettings`: `LimitCeiling`, `Tools` (`Allowed`, `MaxRisk`, `HostedTools`, `McpServers`, `HttpFetchHosts`), `CaptureContent`, `Sandbox`, `Retention`, `Approvals`, `PrismRag` (`Endpoint`, `Workspace`, `Credential`, `AllowServiceIdentity`, `Datasets`, `Timeout`), `AllowUriInput`.

### 3.3 Run plane

| Member | Component call |
|---|---|
| `StartAsync` | `IInstanceLauncher.StartAsync(name, version, new StartInstanceRequest { Context, CorrelationId, InitiatorId, MaxLifetime, ClaimImmediately }, tenantId, idempotencyKey, ct)` → `StartResult`. The idempotency key is the run id, as in the moved host plugin: the flow's definition reads it back from the instance (L05, section 4.1) |
| `GetAsync` | `IInstanceStore.GetAsync(instanceId, ct)` under `TenantScope.Begin(tenant)` |
| `ReadEventsAsync` | `IEventStore` from a sequence; with `follow`, the host's subscription |
| `GetRequestsAsync`, `RespondAsync` | The pending requests of the instance; `IInstanceControl.RespondAsync(instanceId, requestId, response, user, tenantId, ct)` |
| `ListApprovalsAsync`, `DecideAsync` | `IApprovalStore` by tenant and assignee; `IApprovalService.ApplyDecisionAsync(approvalId, input, user, tenantId, ct)` |
| `CancelAsync`, `SuspendAsync`, `ResumeAsync` | `IInstanceControl.CancelAsync`, `SuspendAsync`, `ResumeSuspendedAsync` |
| `RerunAsync` | `RestartAsync(instanceId, null, reason, user, tenantId, ct)`, or `ResumeAsync(instanceId, fromCheckpointId: null, …)` for the last checkpoint |
| `PublishEventAsync` | `IDomainEventPublisher` |
| `EraseInstanceAsync`, `EraseTenantAsync` | `IInstanceEraser.EraseInstanceAsync(instanceId, tenantId, actorId, ct)`, `EraseTenantAsync(tenantId, actorId, ct)` |

`ClaimImmediately` is set for a run started by an app, so that an interactive run begins on the instance that accepted it (SUITE-PERF-2).

### 3.4 Events

Both event sources are turned into `ComponentEvent(Sequence, Type, At, Payload)`.

| From | `Sequence` | `Type` | `Payload` |
|---|---|---|---|
| `Prism.Agents.RunEvent` | The event's own sequence; null for an event that Prism-Agents marks as dropped-on-reconnect | The event's wire name: `run.started`, `content.delta`, `tool.started`, `approval.requested`, … | The event, serialised with Prism-Agents' own serialiser |
| An event envelope of Prism AI Workflow | The envelope's sequence; null for a transient event (`llm.delta`, and by default `agent.update`) | `EventType`: `workflow.started`, `executor.invoked`, `request.pending`, `custom.<type>`, … | `PayloadJson`, parsed |

Nothing is interpreted here. L07, section 4, projects these onto Studio's own events.

## 4. Errors and resilience

| A component answers | The plane returns |
|---|---|
| A refusal by its authoriser | `Error(studio.auth.component_refused, Forbidden)`, with the component and the permission. It means the role map and the component disagree, and is logged as a defect |
| Not found | A null, or `Error(…, NotFound)` where the member has no nullable result |
| A version conflict on settings | `Error(studio.plane.version_conflict, Conflict)` with the current version, `Retryable` |
| A validation failure | `Error` with the component's code and field errors, unchanged |
| A code of the component (`model.*`, `quota.*`, `gateway.*`, an agent's, a workflow's) | The same code, with the component's own `retryable` flag |
| Unreachable, a timeout, a 5xx | `Error(studio.plane.unavailable, Unavailable)`, `Retryable`, naming the plane |

| Topic | Rule |
|---|---|
| Timeouts | 10 seconds for a read, 30 for a write, none for a stream. Configurable for each plane |
| Retries | Reads only, twice, with jittered backoff from 200 ms. A write is not retried by the plane: its caller decides, with an idempotency key |
| Model calls | Never retried by Studio. Prism Gateway retries at its one level |
| A breaker | For each HTTP plane: open after 5 consecutive failures, half-open after 15 seconds. While open, calls fail at once with `studio.plane.unavailable`, and the health page shows it |
| In process | No timeout, retry or breaker is added: the component's own apply |

### 4.1 Editing a versioned settings document

Prism Gateway and Prism-Agents each hold a tenant's settings as one document with a version, and neither has an operation for one field. Every change Studio makes goes through one helper.

```csharp
internal static async Task<Result<Versioned<T>>> EditAsync<T>(
    Func<CancellationToken, ValueTask<Versioned<T>?>> read,
    Func<T, int, CancellationToken, ValueTask<Versioned<T>>> write,
    Func<T, Result<T>> edit, T initial, CancellationToken ct)
{
    for (var attempt = 0; attempt < 3; attempt++)
    {
        var current = await read(ct) ?? new Versioned<T>(initial, 0);
        var edited = edit(current.Value);
        if (edited.IsFailure) return edited.Error;
        try { return await write(edited.Value, current.Version, ct); }
        catch (PlaneConflictException) { /* read again and re-apply the edit */ }
    }
    return Error.Conflict("studio.plane.version_conflict");
}
```

`edit` must be a function of the document it is given, so that it can be applied again to a newer one: "add this connection", not "replace the document with what the screen showed".

## 5. Projection of settings

What a workspace sets up in Studio and a component needs as a tenant setting.

```csharp
internal sealed class SettingsProjector(IAgentPlane agents, IRunPlane runs, IContextPlane context, IProjectionStore store)
{
    public Task ApplyAsync(WorkspaceId workspace, string target, CancellationToken ct);
}
```

```
on any change to policy, mcp_servers, sandbox_profiles, context_bindings, approval rules or retention of a workspace:
    in the same transaction: UPDATE workspace_provisioning SET wanted_version = wanted_version + 1, state = 'pending'
                              WHERE workspace_id = W AND target IN (the targets that change affects)
    after commit: ApplyAsync(W, target) for each, in the request; on failure the row stays pending

ApplyAsync(W, target):
    row = SELECT … FROM workspace_provisioning WHERE workspace_id = W AND target = T FOR UPDATE SKIP LOCKED    -- one applier at a time
    if row is null or row.applied_version == row.wanted_version: return
    wanted = row.wanted_version
    desired = Desired(W, T)                                          -- a pure function of Studio's tables, read in this transaction
    result = EditAsync(read, write, current => Merge(current, desired))
    if success: applied_version = wanted; component_version = result.Version; state = 'applied'
    else:       state = 'failed'; last_error; attempts += 1; next_attempt_at = now + min(2^attempts seconds, 10 minutes)

every 30 seconds, under the lease 'projection-retry':
    for each row WHERE state <> 'applied' AND next_attempt_at <= now(): ApplyAsync
```

| Target | `Desired` computes | `Merge` |
|---|---|---|
| `agents` | `Tools.Allowed`, `Tools.MaxRisk`, `Tools.HttpFetchHosts` from the policy; `Tools.McpServers` from `mcp_servers` (name, URL, header secret names, default risk, allowed tools, the accepted tools hash); `Sandbox` as the widest limits and least isolation among the profiles; `LimitCeiling`, `CaptureContent`, `Retention` from the policy; `PrismRag` from the workspace's default context binding | Replaces those fields and leaves every other field of the document as the component has it |
| `agents-approvals` | The tenant's approval policy: which risk classes need approval, the assignees, the quorum, the expiry | Replaces the policy |
| `workflow` | Gate overrides for the workspace: the assignees and expiry of approvals raised by tools and by `approval` nodes, where the workspace sets them | Through the node-configuration interface, for each live workflow version |
| `context:<binding>` | The tenant's limits in Prism-RAG | Replaces the limits |

`wanted_version` is read before `Desired` is computed, and compared again when the result is stored. A change that arrived in between leaves the row pending for the next pass. The screen of a setting whose row is not `applied` says so, with the error.

## 6. The life of a workspace

A saga with one row of state for each target in `workspace_provisioning`, driven by the same applier.

```mermaid
stateDiagram-v2
    [*] --> provisioning: created
    provisioning --> active: gateway and agents applied
    provisioning --> provisioning: a target failed, retried
    active --> suspended: operator suspends
    suspended --> active: operator resumes
    active --> deleting: owner or operator deletes
    suspended --> deleting
    deleting --> [*]: every target erased
```

| Step of creation | Call | Idempotent because |
|---|---|---|
| 1 | Insert `workspaces` (state `provisioning`), the owner's membership, the default policy, and a provisioning row for `gateway`, `agents`, `agents-approvals`, `workflow` | One transaction |
| 2 | `gateway`: `EditAsync` with an edit that adds nothing to an existing document, and writes the default one where there is none | The edit is a no-op the second time |
| 3 | `agents`: `EnsureTenantAsync`, then the projection | Ensure reads first |
| 4 | `workflow`: nothing to create; the row is marked applied | — |
| 5 | When `gateway` and `agents` are applied: state `active`; the event `studio.workspace.created` | A compare-and-set on the state |

| Step of deletion | Call |
|---|---|
| 1 | State `deleting`. Apps stop accepting requests. Schedules and channels are disabled |
| 2 | `IRunPlane`: cancel every instance that is not terminal, then `EraseTenantAsync`. Prism AI Workflow refuses to erase a running instance, so cancellation comes first and erasure is retried until it succeeds |
| 3 | `IAgentPlane.DeleteTenantAsync`, and its operation is followed to its end |
| 4 | For each context binding: `IContextPlane.EraseTenantAsync` |
| 5 | `IModelPlane.DeleteTenantAsync` |
| 6 | Studio's blobs, then its rows, in one transaction for each table group, ending with `workspaces` |
| 7 | A closing audit record in the system chain, with what each component reported |

Every step records its outcome in the operation resource that the caller follows. A step that fails leaves the workspace in `deleting` and is retried by the applier. Step 5 is late on purpose: the ledger is the record of what the workspace cost, and it goes only once everything that could still add to it is gone.

## 7. The context plane

### 7.1 Members that Studio itself uses

| Member | Call on Prism-RAG's API |
|---|---|
| `GetCatalogueAsync` | `GET /catalog/parsers`, `/chunkers`, `/enrichers`, `/compilers`, `/functions`, `/strategies`, joined; cached for 60 seconds by the catalogue's entity tag |
| `ValidateTemplatesAsync` | `POST /templates:validate` |
| `TestTemplateAsync` | `POST /templates:test`, with the sample as a blob |
| `PublishAsync` | In order: `PUT /skills/{name}/versions/{hash}` for each skill, with its files; `POST /templates` for each template as a published version; the dataset, source and memory requests. Each is idempotent by content hash or by name |
| `ActivateAsync` | `PUT /datasets/{id}/templates` with the ordered pins, and `reapply` |
| `AttributeCitationsAsync` | `POST /citations:attribute` |
| `EnsureTenantAsync`, `EraseTenantAsync`, `ForgetUserAsync` | The tenant administration routes; `DELETE /memories/users/{subject}` |

### 7.2 Forwarding

`/api/v1/workspaces/{workspace}/context/{binding}/{**path}` forwards a request to Prism-RAG, for the screens of the Context area.

| Step | Rule |
|---|---|
| 1 | Authenticates the person and checks that the binding is the workspace's |
| 2 | Matches the path against an allow-list of route templates generated from Prism-RAG's OpenAPI description at build time. A path that is not on it is `404`. Administration routes of Prism-RAG are never on it |
| 3 | Maps the Studio permission the route needs (read, edit) and refuses without it |
| 4 | Builds the outgoing request: the same method, path, query and body; headers limited to `Accept`, `Content-Type`, `If-Match`, `If-None-Match`, `Idempotency-Key`, `Last-Event-ID`, `Range`; `Authorization` replaced by a token for the audience `prism-rag` with the person's workspace, subject and groups; `traceparent` added |
| 5 | Streams the response back, body and status unchanged, with headers limited to content, caching, range and entity-tag headers. A server-sent stream is passed through without buffering |
| Limits | The request body up to the upload limit of the workspace; no request timeout for a stream; 100 seconds otherwise |

In process, the same route calls Prism-RAG's request pipeline directly with the same substituted principal, so that no socket is opened.

## 8. Health

`IPlane.CheckAsync` answers `PlaneHealth(Reachable, Version, Supported, Detail)`.

| Plane | In process | Over HTTP |
|---|---|---|
| Model | The gateway's own health check | `GET /health/ready` |
| Agent, run | Their health checks, and a read of the store | `GET /health/ready` |
| Context | — | `GET /health/ready`, and the API version from the description |

`Supported` compares the component's version with the range this Studio was tested against, which the build embeds from the suite's release table. An unsupported version is a warning on the health page and never a refusal to start.

## 9. What a binding cannot do

| Member | In process | Over HTTP | Why |
|---|---|---|---|
| Supplying agent and workflow definitions | Yes | — | The components call an interface in their own process. This is the runtime pack, not a plane |
| `IAgentPlane.WriteAuditAsync` | Yes | Through `audit_outbox`, delivered by the runtime pack in the runtime host | Prism-Agents has no route that takes audit records |
| `IAgentPlane.ProbeSandboxAsync`, `RunInSandboxAsync` | Yes | No: `studio.plane.unsupported` | No route. The sandbox screen's "try" is then offered only where the runtime is in process |
| `IModelPlane.GetChatClientAsync` | An `IChatClient` of the gateway | A client of the gateway's `/v1/chat/completions` | Both are `IChatClient` to the caller |
| `IModelPlane.EstimateCostAsync`, `ResolveAsync` | Yes | From `GET /v1/models` and the settings; an estimate is null where the price is not exposed | No management route for the catalogue |
