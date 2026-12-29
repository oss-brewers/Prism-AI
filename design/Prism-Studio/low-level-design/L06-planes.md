# L06 — Planes

How Studio calls each component: the two bindings of every plane, how identity travels on a call, how a component's types and errors are translated, and the two long-running coordinations that use the planes, the projection of settings and the life of a workspace.

## 1. Bindings

| Package | Registers | References |
|---|---|---|
| `Prism.Studio.Planes.InProcess` | `InProcessModelPlane`, `InProcessAgentPlane`, `InProcessRunPlane` | `PrismAI.Gateway.Abstractions`, `PrismAI.Agents.Abstractions`, `PrismAI.Workflow` |
| `Prism.Studio.Planes.Http` | `HttpModelPlane`, `HttpAgentPlane`, `HttpRunPlane`; for the runtime pack, `HttpPublishedArtifactReader`, and `HttpRunIdentities` and `HttpRunPassages` | Nothing of a component: each plane maps its component's routes and JSON by hand |
| `Prism.Studio.Planes.Context` | `ContextPlane`, one implementation for both bindings over one `ContextTransport`, which sends a request to the binding's address or, in process, through Prism-RAG's own request pipeline | Nothing of Prism-RAG: its routes are called with `HttpClient` and checked by hand against its published description |

A plane is chosen by `Prism:Studio:Planes:<Plane>:Binding`. When the context plane is not enabled, `NullContextPlane` is registered: `IsAvailable` is false, `Bindings` is empty, and every other member returns the error `studio.context.not_installed`. The host references `Prism.Studio.Planes.Context` (and the context nodes, section 7.3) only when it is built with `-p:PrismStudioContext=true`, and loads them only when the plane is enabled, so that a host without a context layer holds no context assembly at all.

The wire mapping is written by hand rather than generated: the components' OpenAPI descriptions give few response schemas, so a generated client would type little and still need a mapping. Each HTTP plane maps the routes it calls, and turns its component's error form into Studio's (section 4); one transport for each plane carries the service token, `traceparent`, the time limits, the retries, the breaker and a limit of 64 calls in flight.

Over HTTP, the components' APIs are served by a Studio host with the role `runtime`, not by the components' reference hosts: Prism AI Workflow's service has no authentication of its own, and Prism Gateway's reference authoriser reads a tenant claim it fixes itself. The runtime role maps each component's API with the component's own package, unchanged: Prism Gateway's at `/v1` and `/manage`, Prism-Agents' at `/agents-api`, Prism AI Workflow's at its root paths, so that one address serves the three planes. A call needs a service token of Studio's for that component's audience (section 2.2), verified by the design part's published keys; the token's principal becomes the same caller the in-process bindings give the component (`ComponentCallers`, section 2.1), so that Studio's authorisers decide over HTTP exactly as they do in process. The role replaces Prism Gateway's tenant resolver with one that reads `tenant_id` (STU-DEP-11), and raises Prism-Agents' limit of open streams for one caller (`Prism:Studio:Runtime:ComponentApis:MaxStreamsPerCaller`, 1,024 by default), since every caller there is a Studio instance acting for many people. A runtime host keeps Studio's schema for what the runtime pack writes itself, the effect ledger and the timers; it reads published artefacts and blobs from the design part's runtime routes (L09, section 7) with a token of the audience `prism-studio`.

Such a runtime host composes none of Studio's modules, so it has neither the Apps module's `RunIdentities` nor the `run_passages` the apps part reads: on its own schema its knowledge would retrieve nothing for an app's run and the apps part would cite nothing. Where the artefacts are read over HTTP and the host composes no module, `AddPrismStudioHttpRunReaders` binds `IRunIdentities` to `HttpRunIdentities` and `IRunPassages` to `HttpRunPassages`, which call the apps part's runtime routes (L09, section 7) at `Prism:Studio:Artefacts:AppsPart` (the design part's address when unset, for parts served at one address) as the same subject, with a token of the audience `prism-studio` for the run's workspace. Both mirror the artefact reader: one `HttpClient` over the process's handler, a time limit on each try, and an apps part that cannot answer is `studio.plane.unavailable`, never no identity, so that a retrieval never runs as no one. Every call may be repeated (a read, or passages whose numbers keep what was recorded first), so a failure that a retry can mend is tried twice more; a refusal is not, and a `404` says the address is not an apps part's, since the routes answer a run they do not know with `204` and no passages. A run's identity once answered is kept a minute in the process, as a turn asks for it at each retrieval and memory read; none is never kept. The knowledge runtime turns an identity that could not be had into knowledge unavailable, so that the design's `onFailure` decides, and passages that could not be recorded into a warning: the answer keeps them, uncited. A host that composes the Apps module keeps its own, over Studio's schema.

The run identifier stays Studio's on both bindings. The HTTP agent plane sends it as the start's idempotency key and in the metadata `prism.studio.run`; the runtime role wraps Prism-Agents' runner (`StudioRunIdRunner`) so that a start that names no run takes that identifier, as the in-process plane passes it in `RunRequest.Run`. Against a reference host of Prism-Agents, which makes its own identifier, the plane answers the component's identifier.

One contract suite, `PlaneContractTests<TPlane>`, runs against both bindings of each plane with the real component in the test host. A member that one binding cannot offer is listed in section 9, and the suite expects `studio.plane.unsupported` from it.

## 2. Identity on a call

Every member takes a `Principal`. A binding never takes the tenant from anywhere else.

### 2.1 In process

The components' management interfaces take the caller as a `ClaimsPrincipal` and authorise it themselves, through an authoriser that the host supplies and whose default denies. Studio's host supplies them.

```csharp
public static class ComponentCallers
{
    public static ClaimsPrincipal For(Principal principal, string component)
    {
        var own = principal.Permissions.Where(ComponentPermissions.Of(component).Contains);   // only this component's permissions
        return new(new ClaimsIdentity(
        [
            new Claim("tenant_id", principal.Workspace.Value),
            new Claim("sub", principal.Subject),
            new Claim("prism_principal_kind", principal.Kind.ToString().ToLowerInvariant()),
            .. principal.Groups.Select(g => new Claim("groups", g)),          // also the identity's role claim, which Prism AI Workflow's IsInRole reads
            .. principal.Groups.Select(g => new Claim("role", g)),            // Prism-Agents reads a decider's groups from claims of the literal type "role"
            .. own.Select(p => new Claim("prism_permission", p)),
            .. (component == "prism-workflow" ? own.Select(p => new Claim("permission", p)) : []),   // Prism AI Workflow reads "permission" claims
        ], authenticationType: "prism-studio", nameType: "sub", roleType: "groups"));
    }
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
| Where permissions come from | `PermissionMap` (L08, section 3.3), a public table of the Workspaces contracts. A principal carries its role's permissions in every component at once, `PermissionMap.For(role)`, since they never collide (Prism Gateway's start with `gateway.`, Prism AI Workflow's with `prism.workflow.`, Prism-RAG's with `rag.`), so that the in-process planes need no module to compute them; `ComponentCallers` gives each component only its own, by `ComponentPermissions`. An app's are `PermissionMap.ForApp(component)` |
| The tenant check | The authoriser compares the claim with the tenant the component was asked about. A plane bug that passed the wrong workspace is refused by the component |
| A role as an assignee | A member's principal carries their workspace role as the group `role:<role>` (L08, section 2), as `groups` and as `role` like every group. An approval assigned to a role, `role:<role>`, is assigned in each component to that group, `group:role:<role>` (by the role's wire name: `role:editor` is `group:role:builder`): a flow's approval node to Prism AI Workflow, which checks it by `IsInRole`; a policy's approval rule (L06, section 5) and a guardrail's escalation to Prism-Agents, which checks it by the `role` claims. Studio's inbox decides `canDecide` by the same group |
| The deciders | For Prism-Agents, a principal that holds `approvals.decide` also carries the group `studio-deciders` (as `groups` and as `role`). A plan names no approvers, and Prism-Agents refuses an approval rule without them, so the runtime assigns a tool marked `always`, and a tool-call guardrail's escalation that names nobody, to `group:studio-deciders` (L05, section 3.1) |
| Prism AI Workflow | Its API takes one authorisation policy for the mapped groups. In process, Studio calls its services and passes `user` and `tenantId` to each; the tenant is enforced by its stores' row-level security under `TenantScope.Begin(tenant)`, which the binding opens around every call. It checks an approver by assignee (the subject, or `group:<name>` as a role) and by a role, a `permission` claim or a `scope` claim, which is why a workflow caller carries its groups as roles and its permissions as `permission` claims too. Its permission strings are defaults of its options (`ApprovalOptions.ApproverPermission`, `WorkflowApiOptions.ErasePermission` and `.TenantErasePermission`), not constants |
| Prism-Agents' deciders | Prism-Agents reads a decider's groups from claims of the literal type `role`, not from the identity's role claim type, so a caller carries its groups both as `groups` and as `role` claims |
| A system call | `Principal.Kind = System`, used only by the scheduler, retention, provisioning, offboarding and the model picker's names, each with a named reason that goes into the audit record |
| The model picker's names | Prism Gateway lets only an administrator read a workspace's settings whole, yet a builder picks a model by the names of its connections, routes and defaults. `GET /models/catalogue` and the playground's picker therefore read the settings under the system reason `catalogue`, which `PermissionMap.ForSystem` grants Prism Gateway's `gateway.settings.read` and nothing else, after the route has checked the caller's own role. The routes answer the names alone, never a connection's endpoint, settings or secret |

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
| `aud` | `prism-gateway`, `prism-agents`, `prism-workflow` or `prism-rag`; `prism-studio` for the runtime routes of the design part and of the apps part, with no permission |
| `sub`, `tenant_id`, `groups` | The principal's |
| `prism_permission` | The principal's permissions that belong to that audience (`PermissionMap`) |
| `prism_principal_kind` | `user`, `app`, `service` or `system` |
| `prism_app` | The app's identifier, when the principal is an app |
| `prism_tenant` | For `prism-gateway` only: the workspace again, which Prism Gateway's reference authoriser reads |
| `role` | For `prism-agents` only, when the principal has groups: the groups again, which Prism-Agents reads a decider's groups from |
| `iat`, `exp` | Now, and now plus at most 300 seconds |
| `jti` | A new identifier |

Signed with ES256 by a key of the host's key ring. The keys are published at `/.well-known/jwks.json`, with a discovery document at `/.well-known/openid-configuration`, and rotated every 30 days, with the previous key accepted for one day. A token is cached for a principal, audience, permission set, groups and signing key for at most half its lifetime.

A context binding over HTTP may name a credential instead (section 7): a key that Studio and that Prism-RAG share, for a Prism-RAG that does not read Studio's published keys. The token then carries the same claims and is signed HS256 by that key, read from the workspace's secret by its name at every call (a rotated key is used at the next call), in base64 and of at least 256 bits; anything else is `studio.context.unavailable`, not retried.

A Studio runtime host validates the issuer, the audience, the signature by the published keys and the expiry (`ServiceTokenValidator`), and reads the tenant from `tenant_id`. The two claims that repeat others exist so that a component's reference host can validate Studio's tokens by its configuration alone.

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
| `ReadEventsAsync` | With the tree: `(await IAgentRunner.AttachAsync(tenant, run, ct)).ReadEventsAsync(afterSequence, includeTree: true, ct)`, the run's handle, which follows the tree to its end whatever `follow` says. Without it: the run reader's `ReadEventsAsync(caller, run, afterSequence, follow, ct)`, which honours `follow` |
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
    UserTokens = start.UserTokens,                               // left empty: knowledge retrieves through the context plane (section 7.3)
    Metadata = start.Metadata,                                   // prism.studio.app, .design, .version, .mode
}
```

`AgentTenantSettings` mirrors `TenantSettings`: `LimitCeiling`, `Tools` (`Allowed`, `MaxRisk`, `HostedTools`, `McpServers`, `HttpFetchHosts`), `CaptureContent`, `Sandbox`, `Retention`, `Approvals`, `PrismRag` (`Endpoint`, `Workspace`, `Credential`, `AllowServiceIdentity`, `Datasets`, `Timeout`), `AllowUriInput`.

### 3.3 Run plane

| Member | Component call |
|---|---|
| `StartAsync` | `IInstanceLauncher.StartAsync(name, version, new StartInstanceRequest { Context, CorrelationId, InitiatorId, MaxLifetime, ClaimImmediately }, tenantId, idempotencyKey, ct)` → `StartResult`. The idempotency key is the run id, as in the moved host plugin: the flow's definition reads it back from the instance (L05, section 4.1) |
| `GetAsync` | `IInstanceStore.GetAsync(instanceId, ct)` under `TenantScope.Begin(tenant)` |
| `ReadEventsAsync` | `IEventStore` from a sequence; with `follow`, the log is read again every 250 ms until the instance ends, since Prism AI Workflow has no public in-process reader of its live stream |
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
| `Prism.Agents.RunEvent` | The event's own sequence; null for an event that Prism-Agents marks as dropped-on-reconnect | The event's wire name: `run.started`, `content.delta`, `tool.started`, `approval.requested`, … | The event, serialised by its runtime type with the JSON options of Prism-Agents' server, which has no public event serialiser |
| An event envelope of Prism AI Workflow | The envelope's sequence; null for a transient event (`llm.delta`, and by default `agent.update`) | `EventType`: `workflow.started`, `executor.invoked`, `request.pending`, `custom.<type>`, … | `PayloadJson`, parsed |

Nothing is interpreted here. L07, section 4, projects these onto Studio's own events.

## 4. Errors and resilience

| A component answers | The plane returns |
|---|---|
| A refusal by its authoriser | `Error(studio.auth.component_refused, Forbidden)`, with the component and the permission. It means the role map and the component disagree, and is logged as a defect |
| Not found | A null, or `Error(…, NotFound)` where the member has no nullable result |
| A version conflict on settings (the code `settings.version_conflict` of both Prism Gateway and Prism-Agents, neither of which has an exception of its own for it) | `Error(studio.plane.version_conflict, Conflict)` with the current version, `Retryable` |
| Settings beyond the deployment's (both components' `settings.exceeds_deployment`) | `Error(studio.policy.exceeds_deployment, Validation)` |
| A request the plane cannot pass on as it stands (an approval with modification and no arguments, an unknown isolation, a malformed destination) | `Error(studio.plane.invalid_request, Validation)` |
| A refusal of Prism AI Workflow by an instance's state | The component's terms as `workflow.<kind>`: `workflow.already_terminal`, `workflow.invalid_state`, `workflow.running`; over HTTP its problem's title, which carries no code, made the code (`workflow.instance_already_terminal`) |
| A validation failure | `Error` with the component's code and field errors, unchanged |
| A code of the component (`model.*`, `quota.*`, `gateway.*`, an agent's, a workflow's) | The same code, with the component's own `retryable` flag |
| Unreachable, a timeout, a 5xx | `Error(studio.plane.unavailable, Unavailable)`, `Retryable`, naming the plane |

| Topic | Rule |
|---|---|
| Timeouts | 10 seconds for a read, 30 for a write, none for a stream. Configurable for each plane |
| Retries | Reads, twice, with jittered backoff from 200 ms. A write is retried by an HTTP plane only when it carries an idempotency key, which the component honours (a run's start carries Studio's run identifier); any other write is not retried by the plane: its caller decides |
| Calls in flight | At most 64 for each HTTP plane, a stream not counted once it has answered |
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
| `agents` | `Tools.Allowed`, `Tools.MaxRisk`, `Tools.HttpFetchHosts` from the policy; `Tools.McpServers` from `mcp_servers` (name, URL, header secret names, default risk, allowed tools, the accepted tools hash); `Sandbox` as the widest limits and least isolation among the profiles; `LimitCeiling`, `CaptureContent`, `Retention` from the policy. `PrismRag` is not projected: an agent's knowledge reaches Prism-RAG through Studio's own providers and the context plane (section 7.3), not through Prism-Agents' own Prism-RAG settings | Replaces those fields and leaves every other field of the document as the component has it |
| `agents-approvals` | The tenant's approval policy: which risk classes need approval, the assignees, the quorum, the expiry | Replaces the policy |
| `workflow` | Gate overrides for the workspace: the assignees and expiry of approvals raised by tools and by `approval` nodes, where the workspace sets them | Through the node-configuration interface, for each live workflow version |
| `context:<binding>` | The tenant's limits in Prism-RAG | Replaces the limits |

`wanted_version` is read before `Desired` is computed, and compared again when the result is stored. A change that arrived in between leaves the row pending for the next pass. The screen of a setting whose row is not `applied` says so, with the error.

## 6. The life of a workspace

A saga with one row of state for each target in `workspace_provisioning`, driven by the same applier.

![The states of a workspace's provisioning in each component](images/workspace-provisioning.svg)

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

Both bindings are one `ContextPlane` over one `ContextTransport`. The transport resolves the workspace's binding by its slug (`studio.not_found` when there is none) and sends each request as the principal Studio acts for, with a token for the audience `prism-rag` (section 2.2): signed HS256 by the binding's shared credential where a binding over HTTP names one, otherwise ES256 by the key ring. An address off the operator's list (`Prism:Studio:Planes:Context:AllowedEndpoints`) is refused at every call, so that a list narrowed after a binding was made is obeyed at once, and no redirect is followed. A read has 10 seconds and is tried twice more, a write 30 seconds and is never repeated, a forwarded request 100 seconds, a stream no limit. Each binding has a circuit of its own: open after 5 consecutive failures, tried again after 15 seconds, and the binding's error while it is open is `studio.context.unavailable`. Prism-RAG's refusals become Studio's errors: `401` and `403` are `studio.auth.component_refused`, `404` is `studio.not_found`, anything else keeps Prism-RAG's code, with `componentCode` in the details.

An in-process binding sends the same requests through Prism-RAG's request pipeline (`PipelineMessageHandler` over `IEmbeddedContextHost`), in a scope of its services, with no socket; a response's body is read as the pipeline writes it, so that a stream arrives event by event. A host that does not embed Prism-RAG answers an in-process binding with `studio.plane.unsupported`. As built, no host embeds it: Prism-RAG is not yet packed into the suite's feeds, so the in-process transport is tested against a stand-in, Studio supplies none of Prism-RAG's host interfaces (`IPrincipalAccessor`, `IKnowledgeAuthorizer`, `IKnowledgeAuditSink`), and a deployment binds Prism-RAG over HTTP, to Prism-RAG's own images (L11, section 2).

A binding's check (`CheckBindingAsync`) reads Prism-RAG's `GET /health/ready`, then the version in `GET /openapi/v1.json`, and goes round the binding's circuit so that an operator sees whether Prism-RAG is back. A version is supported when its major version is the one this Studio was tested against. The check is stored in L02's states `ready`, `unreachable`, `unsupported` and `unchecked`, which the API shows as `reachable`, `unreachable`, `unsupported` and `unknown`.

### 7.1 Members that Studio itself uses

Prism-RAG serves its API under `/rag/v1`.

| Member | Call on Prism-RAG's API |
|---|---|
| `GetCatalogueAsync` | `GET /rag/v1/catalog/parsers`, `/chunkers`, `/enrichers`, `/compilers`, `/functions`, `/strategies`, each with `If-None-Match` on the entity tag it last gave, joined under one entity tag; kept for 60 seconds. A function is named `id@version` where the catalogue gives a version; a component that cannot be used in the deployment says why |
| `ValidateTemplatesAsync` | `POST /rag/v1/templates:validate` for each template, at the stage `publish`. A finding is placed at `/templates/{index}` and its pointer. Two errors are lowered to information, since the publication stores what they name first: `TPL-401`, a template that names another template of the same layer, and `TPL-402`, a template that names a skill of Studio's catalogue (a bare name, or one at a version by hash). Prism-RAG judges both names again when it publishes the template |
| `TestTemplateAsync` | `POST /rag/v1/templates:test`, with the sample as a file's content in base64 with its name and media type, as a text (a retrieval template's question), or as a blob Prism-RAG holds; a retrieval template answers its chunks and trace, the others their blocks, chunks and items, stage by stage |
| `PublishAsync` | Returns `ContextPublication`: the templates' identities in the order they were stored, the datasets' and memories' identifiers by name, the skills' versions, and the pins by those identities. The calls are in the table below |
| `PreviewActivationAsync` | `GET /rag/v1/datasets/{id}/stats` for each pinned dataset. Prism-RAG has no dry run of a change of pins, so the preview counts the documents a re-ingestion of every document would ingest again |
| `ActivateAsync` | For each dataset, `PUT /rag/v1/datasets/{id}/templates` with the ordered pins and, when every document is to be re-ingested, `POST /rag/v1/datasets/{id}/documents:reapply`. Answers, for each dataset, the documents whose configuration the pins changed and the ingestion runs started. Re-ingestion is Prism-RAG's own operation, followed through the forwarded routes of the dataset |
| `AttributeCitationsAsync` | `POST /rag/v1/citations:attribute` with the answer, its markers written `[ID:n]`, and the sources as the run's passage handles `{ id, ref }`. Answers the citations, the sources and the text without markers; Prism-RAG gives no warnings, so Studio decides what is unattributed (L07, section 5) |
| `RetrieveAsync` | `POST /rag/v1/retrieval` with the question, the datasets, the pinned retrieval template and `settings.topN`. Answers the passages best first, each with its document, pages, positions, score and Prism-RAG's signed handle (`ref`) |
| `SearchMemoryAsync` | `POST /rag/v1/memories/{id}/items/search` with the query, at most 50 items, the end user and the agent. A memory is named by its identifier or by its name, looked up in `GET /rag/v1/memories` |
| `WriteMemoryAsync` | `POST /rag/v1/memories/{id}/messages` with the exchange's messages, each with its agent, session and end user; Prism-RAG extracts what it keeps |
| `EnsureTenantAsync` | `PUT /rag/v1/admin/tenants/{workspace}` and `PUT …/limits` |
| `EraseTenantAsync` | `POST /rag/v1/admin/tenants/{workspace}:erase`, followed as Prism-RAG's operation. `409`, an erasure already under way, is asked again at the saga's next pass |
| `ForgetUserAsync` | `DELETE /rag/v1/memories/users/{subject}` |

The publication of a context layer (L04, section 7, step 7) is `PublishAsync`:

| Order | Call | Idempotent because |
|---|---|---|
| 1 | Each skill as a zip of its files, `SKILL.md` at its root: `PUT /rag/v1/skills/{name}/versions`. Prism-RAG versions the files by its own hash, and every template that names the skill at Studio's version is rewritten to the version Prism-RAG stored | The content hash |
| 2 | Each template in the plan's order, so that an extraction template is published before the ingestion template that names it: `GET /rag/v1/templates/{kind}/{name}` for its draft's hash, `PUT …/draft` with that `baseHash` (a `409` reads the draft again, once), then `POST …:publish` with the draft's hash, which answers the version's identity. Publishing a draft that is already the latest version answers that version | The content hash |
| 3 | Each dataset by name: one that exists is used; otherwise `POST /rag/v1/datasets` with the sharing scope `workspace`, so that every builder of the layer sees it, and the layer's embedding model as Prism-RAG's own model target | The name |
| 4 | Each memory by name, with only what it keeps (its extraction types), its extraction template at the version just published, and the sharing scope `workspace` | The name |
| 5 | Each source as a data source named after its dataset and connector, with its settings and no credentials, linked to its dataset with its schedule | The name, and the link |

A refusal of Prism-RAG (`400`, `422`) of a skill or a template is `studio.context.rejected`, with Prism-RAG's findings as field errors at `/templates/{index}` and their pointers, or at `/skills/{name}`; the publication then lands them on the nodes (CNV-701). A publication repeated after a failure stores nothing twice and adopts what the failed one stored.

### 7.2 Forwarding

`/api/v1/workspaces/{workspace}/context/{binding}/{**path}` forwards a request to Prism-RAG, for the screens of the Context area. The path after the binding is Prism-RAG's own, whole: `/context/main/rag/v1/datasets`.

| Step | Rule |
|---|---|
| 1 | Authenticates the person, and checks that the binding is the workspace's. A key or an embedded app is refused: the Context area is a person's |
| 2 | Matches the method and path against an allow-list of route templates. The build embeds Prism-RAG's published description; the list is made from it when it is first needed, leaving out the routes tagged `Administration`, `API keys`, `Webhooks`, `Access` (sharing, which Studio's grants decide) and `System`, and every path under `/rag/v1/admin/` and `/rag/v1/oauth/`. A literal segment wins over a parameter. A path that is not on the list is `404` |
| 3 | Maps the Studio permission the route needs: read for `GET` and `HEAD`, which every member holds on the binding, edit otherwise; refuses without it before any call |
| 4 | Builds the outgoing request: the same method, path, query and body; headers limited to `Accept`, `Content-Type`, `If-Match`, `If-None-Match`, `Idempotency-Key`, `Last-Event-ID`, `Range`; `Authorization` replaced by a token for the audience `prism-rag` with the person's workspace, subject, groups and the permissions of their role in Prism-RAG; `traceparent` added. A forwarded request is sent once |
| 5 | Streams the response back, body and status unchanged, with headers limited to content, caching, range, entity-tag and `Location` headers. A server-sent stream is passed through without buffering |
| Limits | The request body up to `Prism:Studio:Planes:Context:MaxRequestBytes`, 100 MiB by default; no request timeout for a stream; 100 seconds otherwise |

In process, the same route goes through the in-process transport above with the same substituted principal, so that no socket is opened.

### 7.3 Knowledge and memory at run time

An agent's knowledge and memory (the plan's `context[]`) reach Prism-RAG through the context plane, by Studio's own providers on Prism-Agents' abstractions, in the runtime package `Prism.Studio.Nodes.Context` (`AddContextNodes()`). Prism-Agents' own Prism-RAG package is not used: it calls an older API path, has no retrieval template, and needs a client package that is not in the suite's feeds.

| Part | Design |
|---|---|
| Knowledge as a provider | Retrieves once for a run, before the model is called, with the pinned retrieval template and the layer's datasets, and gives the passages to the model as one block of reference data, each under its number, with the instruction to cite them as `[n]` |
| Knowledge as a tool | `knowledge_search`, which the model calls with its own question; the plan may give both |
| When Prism-RAG fails | By the plan's `onFailure`: `fail` ends the run with `knowledge.unavailable`; `continue` goes on without passages; `say` goes on and tells the model to say that the documents could not be consulted |
| Memory | Read before the model is called (`SearchMemoryAsync`, five items) and written after the run (`WriteMemoryAsync`), as the plan's access allows; always at the user's level. An outage leaves the run without memory and never fails it |
| Who retrieves | The run's identity, from its link (`IRunIdentities`): a person who started the run as themselves with Prism-RAG's `rag.knowledge.read` permission only, so that Prism-RAG's grants and the datasets' sharing decide what they read; an app, for a visitor, a key, a schedule or a channel, as `app:<id>` with `rag.knowledge.read`, its datasets narrowed to `app_principal_scope` (L07, section 8). A child run acts for its parent's. Never Studio's own identity: a run with neither retrieves nothing |
| The token | Minted by the context transport for each call, as above; no token travels in the run's request (`UserTokens` stays empty) |
| Datasets the caller cannot read | Prism-RAG answers a retrieval naming one with `not found`; each dataset is then asked alone and those refused are left out. A passage of a dataset not asked for is never shown |
| What is recorded | Each passage given to the model is numbered in the run's source registry, and its number, binding, chunk and handle are written to `run_passages`, never its text, for the end of the turn (L07, section 5) |

## 8. Health

`IPlane.CheckAsync` answers `PlaneHealth(Reachable, Version, Supported, Detail)`.

| Plane | In process | Over HTTP |
|---|---|---|
| Model | The gateway's own health checks, run by name: those named `prism-gateway-*` | `GET /health/ready` |
| Agent, run | Every other registered check that is not Studio's own (`prism-studio-*`): Prism-Agents' and the workflow host's beneath it, so the two planes share one set; and a read of the store | `GET /health/ready` |
| Context | Never a readiness check: each binding is checked on its own (section 7), and the plane's health names the bindings whose circuit is open | The same |

`Supported` compares the component's version with the version this Studio was tested against, which the build embeds in the plane's assembly from `Directory.Build.props` (`PrismStudio.Tested.<component>`): a version of the same major, not older, is supported. An unsupported version is a warning on the health page and never a refusal to start.

## 9. What a binding cannot do

| Member | In process | Over HTTP | Why |
|---|---|---|---|
| Supplying agent and workflow definitions | Yes | — | The components call an interface in their own process. This is the runtime pack, not a plane |
| `IAgentPlane.WriteAuditAsync` | Yes | Through `audit_outbox`, delivered by the runtime pack in the runtime host | Prism-Agents has no route that takes audit records |
| `IAgentPlane.QueryAuditAsync`, `VerifyAuditAsync`, `ExportAuditAsync` | Yes | No: `studio.plane.unsupported` | No route reads, verifies or exports the audit chain; it is read where the agent plane is in process |
| `IAgentPlane.ProbeSandboxAsync`, `RunInSandboxAsync` | Yes | No: `studio.plane.unsupported` | No route. The sandbox screen's "try" is then offered only where the runtime is in process |
| `IAgentPlane.ListMcpToolsAsync` | Yes | No: `studio.plane.unsupported` | No route |
| `IAgentPlane.StartRunAsync` | The run takes Studio's identifier | The same on Studio's runtime role (section 1); a reference host of Prism-Agents makes its own, and Studio's goes as the idempotency key and in the metadata | The route takes no run identifier |
| `IAgentPlane.ReadEventsAsync` | With the run's tree when asked | `includeTree` is ignored: a child run's events are read by its own identifier | The route streams one run |
| `IRunPlane.StartAsync`, pending items, events | The instance knows the run's identifier | `FlowRunStarted.Duplicate` is always false, and a pending item or an event names the instance as its run; an instance's result and start context are null | The API does not give the idempotency key back, nor the result and context |
| `IModelPlane.GetChatClientAsync` | An `IChatClient` of the gateway | A client of the gateway's `/v1/chat/completions`; a default is resolved from the settings first, since the route takes a route or a model | Both are `IChatClient` to the caller |
| `IModelPlane.ListModelsAsync`, `DescribeAsync`, `EstimateCostAsync`, `ResolveAsync` | Yes | From `GET /v1/models` and the settings: every model listed is taken as a chat model with no price, so an estimate is null | No management route for the catalogue; the list names a model and its connection only |
