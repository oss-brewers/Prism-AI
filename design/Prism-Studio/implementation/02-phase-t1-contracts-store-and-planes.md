# Phase T1 — Contracts, Store and Planes

**Goal:** the types everything is written against; the store that hands a published plan from design time to run time; and the three planes, so that Studio calls each component as a principal of a workspace. All of it is new, written against [L01](../low-level-design/L01-contracts.md), [L02](../low-level-design/L02-database.md) and [L06](../low-level-design/L06-planes.md).

**Work packages:** 7 · **Engineer-weeks:** 6.5 · **Needs:** nothing from outside

| WP | Title | Size | Depends on |
|---|---|---|---|
| T1.1 | The abstractions | M | T0.6 |
| T1.2 | Canonical JSON and hashing | S | T1.1 |
| T1.3 | The artefact store and its readers | M | T1.2 |
| T1.4 | The workspace scope and the bootstrap workspace | S | T0.6 |
| T1.5 | Identity on a call | M | T1.1, T1.4 |
| T1.6 | The model, agent and run planes in process | L | T1.5 |
| T1.7 | The contract suite, health, and absence of the context plane | S | T1.6 |

**Exit:** a test can, as a principal of a workspace, read the gateway's settings, start an agent that was registered in code, read its events, and decide its approval, through planes only; and a second workspace can see none of it.

---

### T1.1 — The abstractions

**Requirements:** STU-PLT-7, STU-API-3 · **Design:** L01, sections 1, 5, 6, 7, 8 · **Depends on:** T0.6 · **Size:** M

| | |
|---|---|
| Starts from | New |
| Code | `Prism.Studio.Abstractions`: identifiers (`WorkspaceId` with its validation and reserved values, `SolutionId`, `DesignId`, `DesignVersionId`, `AppId`, `SessionId`, `RunId`); `Principal`, `PrincipalKind`; the plans as records with their JSON names (`AgentPlan` and its parts, `FlowPlan`, `FlowPlanNode`, `ResolvedRef`, `ContextPlan`, `TemplateDocument`); `ArtefactKind`, `ArtefactRef`, `PublishedArtefact`, `IPublishedArtifactReader`, `IPublishedArtifactWriter`; `IPlane`, `IModelPlane`, `IAgentPlane`, `IRunPlane`, `IContextPlane` with their data contracts (`Versioned<T>`, `ComponentEvent`, `PendingItem`, `ModelSettings`, `AgentTenantSettings`, and the rest); the extension points `IToolSource`, `IGuardrailFactory`, `ISolutionTemplateSource`, `IStudioPlugin`; `StudioErrors`, the catalogue of codes of L09, section 6. The canvas document and node contracts are left for T5.1 and T7.1, when their moved sources arrive |
| Tests | `PlanSerializationTests`: each plan record round-trips; property names are the documented ones; an unknown property is kept · `WorkspaceIdTests`: accepted and refused forms, `default` and `0` refused · `ErrorCatalogueTests`: every code is unique and follows `studio.<area>.<reason>` · a public-API baseline for the package |
| Verify | `test-unit`; `arch` (rule 2: the package references nothing of the suite) |
| Done when | The contracts of L01 compile, are documented, and have a recorded public surface |

### T1.2 — Canonical JSON and hashing

**Requirements:** STU-SOL-3 · **Design:** L03, section 1 · **Depends on:** T1.1 · **Size:** S

| | |
|---|---|
| Starts from | New. Prism-RAG's `EffectiveConfiguration.Canonical` shows the intent; the rules here are RFC 8785's |
| Code | In `Prism.Studio.Canvas`, turned on for this one class: `Canonical.Bytes`, `Canonical.Hash`, `Canonical.Hash(workspace, value)`: members sorted by UTF-16 code unit, nulls dropped, numbers in shortest round-trip form, minimal escaping; the option that sorts `nodes`, `edges` and variables and drops `layout` for a canvas document |
| Tests | `CanonicalTests`: the test vectors of RFC 8785; null equals absent; two documents that differ only in member order, in the order of the sorted arrays or in layout have one hash; any other difference changes it, by a property-based test over generated documents · a mutation run on the class |
| Verify | `test-unit`; `mutation -Project Prism.Studio.Canvas` |
| Done when | One function gives the bytes and the hash that drafts, plans and registrations are identified by |

### T1.3 — The artefact store and its readers

**Requirements:** STU-PUB-13, STU-PERF-6, STU-REL-3 · **Design:** L02, section 4; L05, section 2 · **Depends on:** T1.2 · **Size:** M

| | |
|---|---|
| Starts from | New |
| Code | Migration `0002_artefacts.sql`: `published_artefacts` with `content bytea`, the immutability trigger, the two indexes, and row-level security. `Prism.Studio.Stores.PostgreSql`: `PostgreSqlArtifactWriter` (`INSERT … ON CONFLICT DO NOTHING`, then the hash comparison for rows that existed) and `PostgreSqlArtifactReader` (`FindAsync`, `FindOnlyVersionAsync` for a pinned name, `OpenBlobAsync`). `Prism.Studio.Runtime`: `CachingArtifactReader` with its byte and count bounds, one flight for each key, the 5-second not-found entry, expiry of test artefacts, and `ArtefactStoreUnavailableException` for a store that cannot be reached. `ArtefactNames`: `For`, `Inline`, `Pinned`, `IsPinned` |
| Tests | `ArtifactWriterTests`: a second write of the same content adds nothing; the same key with other content is refused; an update of a row is refused by the database · `ArtifactReaderTests`: a workspace reads only its own; null for an unknown version; an exception, not null, when the database is down · `CachingReaderTests`: one database read for a version in a process's life; concurrent misses read once; a not-found is retried after 5 seconds; a test artefact leaves at its expiry · `ArtefactNamesTests`: lengths, the pattern, and that no name made by `For` or `Inline` is taken for a pinned one |
| Verify | `test-unit`, `test-component` |
| Done when | A plan put into the store is readable by a runtime on any instance after a restart, and by no other workspace |

### T1.4 — The workspace scope and the bootstrap workspace

**Requirements:** STU-WSP-4, STU-WSP-9 · **Design:** L08, section 2; design 07, section 1 · **Depends on:** T0.6 · **Size:** S

| | |
|---|---|
| Starts from | The forked `WorkspaceScope`; nothing of Identity yet |
| Code | `Prism.Studio.Workspaces.Contracts`: `IWorkspaceContext` (`Current`, `Principal`, `Role`), `WorkspaceRole`. `Prism.Studio.Workspaces`: `WorkspaceContext.Begin(workspace, principal)`, which sets the ambient workspace for stores and the attribute `prism.tenant.id` for telemetry; a middleware that takes the workspace from the path. Migration `0003_workspaces.sql`: `workspaces` with the slug as its key and its check constraints, `workspace_members` with the four roles. `StudioTenancyOptions`: `Mode = Single` with one configured workspace and an implicit owner, refused outside loopback without the confirmation setting. Until T4, this mode is how every test and the first milestone get a principal |
| Tests | `WorkspaceContextTests`: nested scopes; no scope throws · `SingleWorkspaceTests`: every request is the owner of the one workspace; start-up refuses the mode on a public binding without the confirmation · `WorkspaceSlugTests`: the database refuses a reserved or malformed slug |
| Verify | `test-unit`, `test-component` |
| Done when | A request has a workspace and a principal, and the product can run before sign-in exists |

### T1.5 — Identity on a call

**Requirements:** STU-SEC-2, STU-WSP-4 · **Design:** L06, section 2; L08, section 3.3 · **Depends on:** T1.1, T1.4 · **Size:** M

| | |
|---|---|
| Starts from | New. The permission constants of each component: `Prism.Gateway`'s `GatewayPermissions`, Prism-Agents' permission names, Prism AI Workflow's `prism.workflow.approve`, `.erase`, `.erase-tenant` |
| Code | `Prism.Studio.Planes.InProcess`: `ComponentCallers.For(principal, component)`, which builds the `ClaimsPrincipal` with `tenant_id`, `sub`, `groups`, `prism_principal_kind` and `prism_permission`; `StudioAgentsAuthorizer : Prism.Agents.Security.IPermissionAuthorizer`; `StudioGatewayAuthorizer : Prism.Gateway.IGatewayAuthorizer`; the gateway's `ITenantFromPrincipal` over `tenant_id` (the interim measure of STU-DEP-11); Prism-Agents' `ITenantResolver` from the same claim. `Prism.Studio.Workspaces`: `PermissionMap.For(role, component)`, `ForApp`, `ForSystem(reason, component)`, as one static table. The host registers the three in place of the components' denying defaults. The target `test-security` |
| Tests | `PermissionMapTests`: every permission the map names exists in the component's own list, read from its constants; every permission of a component is mapped or on the list of ones Studio never uses · `AuthorizerTests`: a caller whose `tenant_id` is not the tenant asked about is refused whatever its permissions; a permission not in the claims is refused · `PlaneIdentityTests` (first cases): a call made for a viewer carries a viewer's permissions and no more |
| Verify | `test-unit`, `test-security` |
| Done when | A component accepts a call from Studio only for the workspace of the principal, and only for what that principal's role allows |

### T1.6 — The model, agent and run planes in process

**Requirements:** STU-PLT-9, STU-SEC-2, STU-DEP-11 · **Design:** L06, sections 3 and 4 · **Depends on:** T1.5 · **Size:** L

| | |
|---|---|
| Starts from | New. The components' interfaces as read for L06: `IGatewayAdministration`, `IModelCatalogue`, `IUsageReader`, `IModelGateway`; `ITenantAdministration`, `IAgentRunner`, `IRunHost`, `IAuditWriter`, the audit reader, `ISandboxProvider`; `IInstanceLauncher`, `IInstanceControl`, `IApprovalService`, the instance, event and approval stores, `IInstanceEraser`, `IDomainEventPublisher`, `TenantScope` |
| Code | `InProcessModelPlane`: every member of L06, section 3.1, with `ModelSettings` mapped to and from `TenantModelSettings`, and the one parser of a model target. `InProcessAgentPlane`: section 3.2, with the `RunRequest` built as specified (the run identifier given by Studio, the version always set, `Caller`, `Tenant`, `UserTokens`, `Metadata`), events read through the `RunHandle`, answers and decisions through `IRunHost.AnswerAsync`. `InProcessRunPlane`: section 3.3, every call under `TenantScope.Begin(tenant)`, the run identifier as the instance's idempotency key, `ClaimImmediately` for an interactive start. Both event sources mapped to `ComponentEvent` without interpretation. `SettingsEdit.EditAsync`, the read-edit-write helper with three attempts. Error translation by the table of L06, section 4 |
| Tests | For each plane, unit tests of each member against the component's testing doubles · `SettingsEditTests`: a concurrent edit is re-applied to the newer document; three conflicts in a row is a conflict error · `ErrorTranslationTests`: each row of the table · `PlaneIdentityTests`: every member of every plane is called by reflection with a recording authoriser, and each call carries the principal's workspace as the tenant |
| Verify | `test-unit`, `test-component`, `test-security` |
| Done when | The exit condition of the phase holds, in a component test that uses planes only |

### T1.7 — The contract suite, health, and absence of the context plane

**Requirements:** STU-CTX-1, STU-PLT-4, STU-OPS-4 · **Design:** L06, sections 1, 8 and 9; design 05, section 3.4 · **Depends on:** T1.6 · **Size:** S

| | |
|---|---|
| Starts from | New |
| Code | `tests/Prism.Studio.Contract.Tests`: `PlaneContractTests<TPlane>` for the model, agent and run planes, run now against the in-process bindings with the real components in a test host, and written so that T12.3 runs the same suite against the HTTP bindings. `IPlane.CheckAsync` for each plane, with the supported version range embedded at build time; a health check for each plane a role needs. `NullContextPlane`: `IsAvailable` false, `Bindings` empty, every other member the error `studio.context.not_installed`. `Prism.Studio.Testing`: fakes of the four planes. The target `test-without-context`, and its job in the pipeline |
| Tests | The contract suite · `NullContextPlaneTests` · `WithoutContextTests`: with the context plane not registered, the three context packages are not loaded into the process (asserted on the loaded assemblies), and the suites named by the target pass · `PlaneHealthTests`: a stopped component makes the roles that need it unready and leaves the others ready |
| Verify | `test-contract`, `test-without-context`, `test-unit` |
| Done when | Each plane has a suite that any binding of it must pass, and the pipeline proves on every change that Studio works without Prism-RAG |
