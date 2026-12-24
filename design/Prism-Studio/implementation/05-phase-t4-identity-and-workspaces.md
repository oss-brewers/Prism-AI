# Phase T4 — Identity and Workspaces

**Goal:** people sign in, belong to workspaces with roles, and a workspace is a tenant in every component: created, governed by policy, and removed in one operation. The Identity module is Prism-RAG's, moved. Everything about the components is new. Written against [L08](../low-level-design/L08-identity-and-policy.md) and [L06](../low-level-design/L06-planes.md), sections 5 and 6.

**Work packages:** 8 · **Engineer-weeks:** 10 · **Needs:** `RAG-C3.4` for T4.1; `RAG-C3.5` for T4.8

| WP | Title | Size | Depends on |
|---|---|---|---|
| T4.1 | The Identity module arrives | L | T1.4; `RAG-C3.4` |
| T4.2 | Workspaces, members and roles | M | T4.1 |
| T4.3 | Permissions and grants | M | T4.2 |
| T4.4 | Policy | M | T4.3 |
| T4.5 | The life of a workspace in the components | L | T4.2, T1.6 |
| T4.6 | The projection of settings | M | T4.4, T4.5 |
| T4.7 | Keys, tokens and secrets | M | T4.3 |
| T4.8 | Rate limits and the audit trail | M | T4.3; `RAG-C3.5` |

**Exit:** the bootstrap workspace of T1.4 is one mode among two. In the other, a person signs in, creates a workspace, invites a colleague, and the first milestone's test passes as that colleague with the role builder.

T4.4 to T4.8 do not depend on the moved module beyond `IWorkspaceContext`, and can be started against the bootstrap workspace while T4.1 is in progress.

---

### T4.1 — The Identity module arrives

**Requirements:** STU-WSP-1, STU-SEC-7, STU-ORG-1 · **Design:** L08, section 1; design 07, section 1 · **Depends on:** T1.4; `RAG-C3.4` · **Size:** L

| | |
|---|---|
| Starts from | Moved by Prism-RAG's C3.4 into `src/Modules/Identity`: `PrismRag.Identity` (35 files, 10,300 lines) and its contracts, with `PrismRag.Identity.Tests`: accounts, external login, second factors, passkeys, SCIM, API keys, grants, workspaces; and from Prism-RAG's infrastructure the workspace resolution middleware and registration setting that its C1.3 moved into the module |
| Code | Received by document 00, section 6. Namespaces renamed. The module's references pointed at `Prism.Studio.Kernel` and `Prism.Studio.Infrastructure`. Its tables come with it: migration `0006_identity.sql` creates `users`, `user_logins`, `user_passkeys`, `user_tokens`, `user_sessions`, `scim_tokens`, `scim_users`, `groups`, `group_members`, `host_data_protection_keys` as the module's entity configurations have them, without a workspace column on any. The workspace and membership code is taken out of the module, for T4.2. `IdentityOptions` under `Prism:Studio:Identity`. The cookie is `__Host-prism-studio`. The authentication schemes of L08, section 1, in their order; the session scheme and the forgery check on every method that is not safe. `Tenancy:Mode = Multi` now uses them, and `Single` keeps the bootstrap principal. The routes `/auth/*`, `/me`, `/me/mfa`, `/scim/v2/*` |
| Tests | The moved `Prism.Studio.Identity.Tests`, green with the fewest changes; each changed assertion logged · `SessionSchemeTests`: the cookie's attributes; idle and absolute expiry; the forgery token · `SignInThrottleTests`: the delays of L08, section 1.1 · `ExternalLoginTests`: PKCE, `state` and `nonce`; linking by verified email only for a trusted provider |
| Verify | `test-unit`, `test-component`, `test-security` |
| Done when | A person registers or signs in through an identity provider, with a second factor where required, and holds a session |

### T4.2 — Workspaces, members and roles

**Requirements:** STU-WSP-3, STU-WSP-4, STU-WSP-10 · **Design:** L08, sections 2 and 3.2; L02, section 3 · **Depends on:** T4.1 · **Size:** M

| | |
|---|---|
| Starts from | The workspace, membership and invitation code taken out of the moved Identity module (`WorkspaceApplication.cs`, `Domain/Workspace.cs`, `WorkspaceInfrastructure.cs`, `WorkspaceEndpoints.cs`); the `workspaces` and `workspace_members` tables of T1.4 |
| Code | `Prism.Studio.Workspaces`: the `Workspace` aggregate with the slug as its identity and the states `provisioning`, `active`, `suspended`, `deleting`; members with the roles `viewer`, `builder`, `admin`, `owner` (the moved code's `editor` becomes `builder`); invitations by email; `group_workspace_roles`, mapping an identity provider's groups to roles. The resolution of a request's workspace by L08, section 2: from the path, checked against membership, never from a header. Routes `workspaces`, `members`, `invitations`, `groups`. `is_operator` on a user, and the operator's routes under `/admin/workspaces` |
| Tests | The moved workspace tests, adapted · `WorkspaceResolutionTests`: a workspace the person is not a member of answers as not found; a header naming another workspace is ignored; a suspended workspace is read-only for its administrators and closed to others · `GroupRoleTests`: a group's role applies to its members, and the strongest of several roles wins |
| Verify | `test-unit`, `test-component`, `test-security` |
| Done when | A workspace has members with roles, and every request is bound to a workspace its caller belongs to |

### T4.3 — Permissions and grants

**Requirements:** STU-WSP-5, STU-SEC-2 · **Design:** L08, section 3 · **Depends on:** T4.2 · **Size:** M

| | |
|---|---|
| Starts from | The moved `Authorization.cs`, `Grants.cs` and `Permissions.cs` of Identity; `PermissionMap` of T1.5 |
| Code | `IPermissionService.CheckAsync(principal, permission, resource)` with the algorithm of L08, section 3.1: the role, then ownership, then sharing, then the strongest grant on the resource or its parent. The `Permission` enumeration and the role matrix of section 3.2, as one table in code. `resource_grants` with Studio's resource kinds (migration `0007_grants.sql`). `ResourceRef` with its parent, so that a grant on a solution reaches its designs and apps. The endpoint filter `RequirePermission`. `ComponentCallers` now takes a principal's permissions from the person's real role, and the app runner's `Authorise` from real membership and grants |
| Tests | `PermissionServiceTests`: the matrix, permission by role; ownership; sharing; a grant on a parent · `PermissionMapTests`, extended: for each role, the permissions given to each component are a subset of what the role's Studio permissions justify · `PlaneIdentityTests`, complete: for each plane member and each role, the call carries exactly the mapped permissions |
| Verify | `test-unit`, `test-security` |
| Done when | What a person may do in Studio, and what Studio does in a component on their behalf, come from one matrix and one map, both tested |

### T4.4 — Policy

**Requirements:** STU-CAT-10, STU-CAT-12, STU-GOV-1 · **Design:** L08, section 4 · **Depends on:** T4.3 · **Size:** M

| | |
|---|---|
| Starts from | New |
| Code | `DeploymentPolicy` (bound from `Prism:Studio:Policy`, validated at start-up) and `WorkspacePolicy`, with their parts (`ModelPolicy`, `ToolPolicyRules`, `SandboxPolicyRules`, `LimitSettings`, `ApprovalRules`, `ContextPolicy`, `PublishingRules`). `PolicyCombiner.Combine(deployment, workspace, version)` giving `EffectivePolicy`. Migration `0008_policy.sql`: `workspace_policies`, `workspace_policy_history`. `IPolicyReader`. `GET` and `PUT /policy`, which refuses a workspace policy outside the deployment's with `studio.policy.exceeds_deployment` and the rule named. `PolicyCheck`, one function for each rule over a plan, returning findings with the rule's values as arguments: used now on a hand-published plan by the development command, and from T5.5 as validation pass 6 |
| Tests | `PolicyCombinerTests`: each rule's combination · `PolicyMonotonicityTests`: property-based: for any pair of policies, nothing the combination allows is forbidden by the deployment's · `PolicyCheckTests`: one plan for each rule that breaks exactly that rule · `PolicyRoutesTests`: a version rises with each change; the history holds every version |
| Verify | `test-unit`, `test-component` |
| Done when | A workspace's policy can only narrow the deployment's, and a plan can be checked against the result rule by rule |

### T4.5 — The life of a workspace in the components

**Requirements:** STU-WSP-2, STU-WSP-7 · **Design:** L06, section 6; L02, section 3 · **Depends on:** T4.2, T1.6 · **Size:** L

| | |
|---|---|
| Starts from | New. The moved Platform code for workspace export and deletion completeness arrives in T4.8 and joins this |
| Code | Migration `0009_provisioning.sql`: `workspace_provisioning`. The job `workspace-saga`. Creation, by the table of L06, section 6: the workspace row, the owner, the default policy and the provisioning rows in one transaction; the gateway's settings by an edit that is a no-op the second time; `IAgentPlane.EnsureTenantAsync`; the state `active` by a compare-and-set when the gateway and Prism-Agents are applied; the event `studio.workspace.created`. Deletion: the state `deleting`; apps and triggers stopped; instances cancelled, then `IRunPlane.EraseTenantAsync` retried until it succeeds; `IAgentPlane.DeleteTenantAsync` and its operation followed; each context binding erased (from T10); `IModelPlane.DeleteTenantAsync` last; Studio's blobs and rows; a closing audit record with what each component reported. Each step idempotent and recorded on an operation resource. `GET /provisioning`. Suspension by an operator, which suspends the tenant in Prism-Agents as well |
| Tests | `WorkspaceProvisioningTests`: a workspace is active only when the gateway and Prism-Agents have it; a failure at each step in turn leaves the saga resumable and then complete · `WorkspaceDeletionTests`: after a deletion, a scan of every Studio table, and of each component through its plane, finds nothing of the workspace, and another workspace is untouched; a running instance is cancelled before erasure; a deletion interrupted at each step resumes · `IsolationTests`: the suite's isolation suite against `prism_studio` |
| Verify | `test-unit`, `test-component`, `test-security`, `test-e2e` |
| Done when | Creating and removing a workspace are one operation each, across Studio and the three components, and each can be shown to have finished |

### T4.6 — The projection of settings

**Requirements:** STU-CAT-12, STU-GOV-1, STU-OPS-6 · **Design:** L06, section 5 · **Depends on:** T4.4, T4.5 · **Size:** M

| | |
|---|---|
| Starts from | New. Prism-Agents' `TenantSettings` (`Tools`, `Sandbox`, `LimitCeiling`, `CaptureContent`, `Retention`, `Approvals`, `PrismRag`); Prism AI Workflow's node-configuration interface for gate overrides |
| Code | `SettingsProjector.ApplyAsync(workspace, target)`: the row locked with `SKIP LOCKED`; `Desired(workspace, target)` as a pure function of Studio's tables; `Merge` that replaces the projected fields and keeps the rest of the component's document; the applied and wanted versions; failure with backoff. The targets `agents`, `agents-approvals` and `workflow` (and `context:<binding>` from T10). The bump of `wanted_version` in the transaction of every change that a target depends on; the apply in the request; the leased job `projection-retry` every 30 seconds. `Desired` for `agents` from the policy now, and from MCP servers and sandbox profiles when T8 brings them. The screens' flag "not yet in effect", from the row's state |
| Tests | `ProjectorTests`: a change is applied once; a change that arrives during an apply leaves the row pending and is applied by the next pass; fields Studio does not project are untouched in the component's document; a component that is down leaves the row failed and the retry applies it · `DesiredTests`: for a table of policies, the tenant settings that must result · runtime: after a policy change that lowers the tool risk ceiling, Prism-Agents refuses a tool above it at run time |
| Verify | `test-unit`, `test-component`, `test-runtime` |
| Done when | What a workspace's policy says is what the components enforce, and the screen says when it is not yet so |

### T4.7 — Keys, tokens and secrets

**Requirements:** STU-WSP-6, STU-CAT-9, STU-SEC-3, STU-SEC-4 · **Design:** L08, sections 1.2 and 5; L06, section 2.2 · **Depends on:** T4.3 · **Size:** M

| | |
|---|---|
| Starts from | The moved API key and embed token code of Identity (`Domain/Credentials.cs`, `CredentialInfrastructure.cs`, `ApiKeyEndpoints.cs`); the moved `HostKeyRing.cs`; the minimal secrets of T2.3 |
| Code | API keys in the form `psk_<prefix>_<secret>` and embed tokens `pet_…`, each stored as a prefix and a hash, with a scope, an expiry and last use; the key scheme and the embed scheme of L08, section 1. `IServiceTokenSource.MintAsync(principal, audience)`: ES256 with the host's key ring, the claims of L06, section 2.2, a lifetime of at most five minutes, a cache for half of it; `/.well-known/jwks.json`; rotation every 30 days with a day of overlap. It serves the HTTP planes of T12.3 and, now, Prism-Agents' `IUserTokenProvider`, which Studio implements so that a run can retrieve as its user. `ISecretWriter`, with an implementation for the Data Protection provider; `PUT /secrets/{name}` that never echoes; `secrets` rows with name and kind; the audit records `studio.secret.set` and `.rotated`. A published secret-scanner pattern for the two key prefixes |
| Tests | `ApiKeyTests`: shown once; hashed; a constant-time comparison; scope; expiry; revoked · `EmbedTokenTests`: opens one app and nothing else; refused from an origin not on its list · `ServiceTokenTests`: the claims; the audience; the lifetime; verification against the published keys; a rotated key is accepted for a day · `SecretRouteTests`: no response, log line or audit record holds a value · `SecretLeakTests`, extended to every route |
| Verify | `test-unit`, `test-component`, `test-security` |
| Done when | Code can call an app with a key, a site can embed one with a token, Studio can prove who it acts for to a component over HTTP, and a secret is written once and never read back |

### T4.8 — Rate limits and the audit trail

**Requirements:** STU-OPS-3, STU-GOV-4, STU-SEC-7 · **Design:** L08, sections 6 and 7; L06, section 9 · **Depends on:** T4.3; `RAG-C3.5` · **Size:** M

| | |
|---|---|
| Starts from | Moved by Prism-RAG's C3.5 into `src/Modules/Operate`: the audit views and export, and the workspace export and deletion-completeness code of Platform. New: everything else here |
| Code | Migration `0010_limits_audit.sql`: `rate_counters`, `audit_outbox`. `RateLimiter`: the fixed-window upsert of L08, section 6, behind a token bucket in each instance; the limits of the table, in middleware and in the app runner's admission; `429` with `Retry-After`. `Auditor.RecordAsync` with the actions of L08, section 7: in process through `IAgentPlane.WriteAuditAsync`; when the design part runs apart, into `audit_outbox`, delivered in order for each workspace by the job `audit-delivery` in the runtime host. The audit records of every package so far are added: sign-in, members, grants, keys, workspaces, policy, secrets. The moved export and deletion-completeness code is joined to the saga of T4.5 |
| Tests | `RateLimiterTests`: a limit holds across two instances; the bucket asks the table about once a second for a busy key · `AuditCoverageTests`: every route that changes state is driven, and a record of the action the table names is written; a new state-changing route without a case fails the test · `AuditOutboxTests`: delivered once, in order, marked only after the writer returns · `AuditContentTests`: no record holds a secret value or a document's content |
| Verify | `test-unit`, `test-component`, `test-security` |
| Done when | Studio's actions are in the deployment's one audit trail, and a limit on requests holds whichever instance serves them |
