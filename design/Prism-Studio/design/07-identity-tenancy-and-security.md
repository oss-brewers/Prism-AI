# 07 — Identity, Tenancy and Security

Who may do what in Studio, how that reaches the components, and what Studio does to stay safe. Studio is the suite's identity when it runs as a platform: the Identity module of Prism-RAG moves here whole.

## 1. Identity

| Topic | Design | Origin |
|---|---|---|
| Accounts | A user with a normalised email, a display name, a locale. Local sign-in with a password hashed by a memory-hard function, or passkeys alone | Moved |
| Second factor | Time-based codes and passkeys; recovery codes. A workspace can require one of its members | Moved |
| External sign-in | OpenID Connect providers, by configuration. An external identity links to one user, by a verified email or by invitation | Moved |
| Provisioning | SCIM 2.0 for users and groups, with tokens for each identity provider | Moved |
| Sessions | A cookie session for the web client, behind the back-end-for-front-end pattern: the browser holds no token. Idle and absolute lifetimes | Moved |
| Keys | `api_keys`: a hash, a lookup prefix, a scope, an expiry, last use. `embed_tokens`: the same, bound to one app | Moved |
| A deployment with one workspace | `Tenancy:Mode = single`: no sign-in, one workspace, one implicit owner. Refused outside development unless the host binds to loopback or the operator confirms it in configuration | New |
| The host supplies identity | A deployment that has its own sign-in registers an authentication scheme, and Studio creates users from its claims on first sight. Local accounts are then off | New |

## 2. Workspaces are tenants

| Rule | Design |
|---|---|
| One identifier | A workspace's slug is the `tenant_id` of the suite contract, in every component. It never changes |
| Bound to the person | The workspace of a request is the one in its path or its session, checked against the person's memberships. A tenant named in a header is never trusted |
| Ambient | A middleware opens the workspace scope for the request, and a job opens it from its envelope. Stores read it from the scope |
| Twice enforced | A query filter in every store, and forced row-level security in PostgreSQL ([document 02](02-domain-and-data-design.md), section 4) |
| In a component | The plane passes the workspace as the tenant. In process, it is an argument. Over HTTP, it is the `tenant_id` claim of the token of section 4 |

## 3. Roles and permissions

Four roles in a workspace, and one of the deployment.

| Permission | Viewer | Builder | Administrator | Owner |
|---|---|---|---|---|
| Use apps shared with the workspace; see designs shared with the workspace | Yes | Yes | Yes | Yes |
| Create and edit designs, catalogue items of their own, context layers; run tests | | Yes | Yes | Yes |
| Publish a design; set an app's live version | | Yes | Yes | Yes |
| See runs of their own apps, with content | | Yes | Yes | Yes |
| See every run of the workspace, with content; cancel, suspend, resume | | | Yes | Yes |
| Decide approvals assigned to them | Yes | Yes | Yes | Yes |
| Decide any approval of the workspace | | | Yes | Yes |
| Model connections, secrets, MCP servers, sandbox profiles, required guardrails, policy | | | Yes | Yes |
| Members, groups, keys, quotas, retention, usage | | | Yes | Yes |
| Audit: read, export, verify | | | Yes | Yes |
| Delete the workspace; transfer ownership | | | | Yes |

The **operator** is a role of the deployment: every workspace's list and state, the deployment's policy, health, cross-workspace usage. An operator sees no content of a workspace they are not a member of, and their cross-workspace reads are audit records.

A grant gives a person or a group a role on one solution, design, catalogue item or app, beyond their workspace role: reader, editor or owner of that resource.

### 3.1 What a role is in a component

A person's role decides which permissions of each component a call may carry. The mapping is one table in code, tested against each component's list.

| Studio | Prism-Agents | Prism AI Workflow | Prism Gateway | Prism-RAG |
|---|---|---|---|---|
| Viewer | `runs.start`, `runs.read`, `runs.answer`, `approvals.decide` | Start through an app; decide assigned approvals | — | Reader on what they are granted |
| Builder | The same, and `runs.read_content`, `runs.cancel` | The same, and read instances | `gateway.usage.read` | Editor on the context layers they are granted |
| Administrator | The same, and `runs.suspend`, `sessions.continue_any`, `settings.read`, `settings.write`, `policy.write`, `data.delete`, `audit.read`, `audit.export`, `audit.verify` | Every group of routes for the tenant; `prism.workflow.approve`, `prism.workflow.erase` | `gateway.settings.read`, `gateway.settings.write`, `gateway.connections.check`, `gateway.usage.read` | Owner of the tenant's datasets; its limits |
| Owner | The same, and `tenants.export` for its own | The same | The same, and `gateway.tenants.export` | The same |
| Operator | `tenants.manage`, `runs.read_all_tenants` | `prism.workflow.erase-tenant` | `gateway.usage.read_all_tenants`, `gateway.tenants.delete` | Tenant administration |

## 4. Calling a component

| Binding | How identity travels |
|---|---|
| In process | Studio sets the ambient principal for the call: the tenant, the subject, the groups and the permissions of the table above. Each component's authoriser (`IPermissionAuthorizer`, `IGatewayAuthorizer`, the workflow host's policy, `IKnowledgeAuthorizer`) is Studio's implementation, which reads that principal. Their defaults deny, so a component that Studio forgot to wire grants nothing |
| Over HTTP | Studio signs a token for the call: issuer Studio, audience the component, `tenant_id`, `sub`, `groups`, the permissions, a lifetime of at most five minutes. The component validates it against Studio's published keys. No long-lived credential of a person is ever sent to a component |
| As an app | The subject is `app:<id>` and the permissions are those the app was published with. The token says so in a claim, so that an audit record names the app and not a person |
| The end user's token for knowledge | Prism-Agents retrieves as the user when it is given the user's token. Studio implements its `IUserTokenProvider`: for a member, a token of the kind above for the audience Prism-RAG; for a visitor, the app's |

The components' permissions are for a tenant as a whole: none of them knows which runs are a person's own. That narrowing is Studio's. A viewer or a builder reaches a run only through its `run_links` row, which names the app and who started it, and Studio asks the component for that run and no other.

A person's permission is checked in Studio before the call and again in the component. The second check is not redundant: it is what holds when a component is reached without Studio.

## 5. Policy in three levels

```mermaid
flowchart TB
    D["Deployment · configuration\nPrism:Studio:Policy and each component's own"] --> W["Workspace · settings\nwhat administrators allow"]
    W --> G["Design · the canvas\nwhat a builder chose"]
    G --> P{Publication}
    P -->|within all three| V[Version]
    P -->|outside| R[Refused, with the rule]
```

| Subject | Deployment sets | Workspace narrows | Design chooses |
|---|---|---|---|
| Models | The connections and models a workspace may use | Permitted models; routes; quotas | A route, a default, fallbacks |
| Tools | The highest risk; the hosts tools may reach; the hosts MCP servers may be on | Allowed tools; a lower highest risk; registered MCP servers | Which tools; more approval |
| Sandbox | The least isolation; the widest limits | Profiles within them | A profile |
| Limits | The ceiling of steps, tokens, cost, time, depth, agents | A lower ceiling | Limits within it |
| Guardrails | — | Required guardrails for every agent | More guardrails |
| Approvals | Floors a workspace cannot lower | Rules by risk class; who approves | More approval |
| Context | Whether a context layer may be attached; which deployments | Bindings | Which layer |
| Content capture | Whether prompts and answers may be kept in telemetry | Off, or on | — |

Publication checks a design against all three (validation pass 6). The components check again at run time, each for what it owns. A design therefore cannot grant itself anything: the most it can do is choose within what it was given.

## 6. Secrets

| Rule | Design |
|---|---|
| Entered once | A form field that is never read back. The value goes to the deployment's secret store through the same provider the components read from. Studio's database holds the name, the kind and when it was set |
| Referred to by name | In a canvas document, a plan, a tenant setting and an exported package |
| Never in | A response of the API, the client's state, a log, a trace, a checkpoint, an event, a model's context. The redactor that the host registers for the components covers Studio's own logs |
| Used at the last moment | A tool reads its credential when it is called, in the process that calls. A plan carries the name through publication, storage and resolution |
| Rotated | By entering a new value. It takes effect without a restart and without republishing |
| Tested | "Test" on a credential runs the tool's own test, and shows the outcome and never the value |

## 7. Threats and what answers them

| Threat | Answer |
|---|---|
| An instruction hidden in a document, a tool result or a web page | Studio never builds a prompt by concatenating content into instructions: content goes into delimited source blocks that the components build. The `injection.detect` guardrail can be required by a workspace. A tool with an effect needs approval by policy, whatever the model asks |
| A builder designs an agent that exceeds what they should be able to do | Policy in three levels; publication refuses; the components enforce again |
| A design changes after it was approved | A version is immutable and addressed by content. An app's live version is a number, and every change of it is audited |
| A tool or an MCP server changes underneath a published design | A tool's registration is copied into the plan. An MCP server's tool list is pinned by hash, and a change withholds its tools until an administrator accepts it |
| Markup or script in model output, a document or a tool result | The client renders text as text, Markdown through a sanitiser with an allow-list, and never sets inner HTML from content. A content security policy forbids inline script. Links from content open with no referrer and no opener |
| A stolen embed token | It opens one app, from listed origins, at a rate limit, as a visitor |
| A forged or replayed webhook | A signature over the body and a timestamp; a replay window; a store of seen signatures |
| Request forgery from a server | Every address a builder supplies (a tool's URL, an MCP server, a webhook target, a context binding) passes the outbound guard, held to the suite's vectors, at save time and again at call time |
| One workspace reading another's data | The tenant on every call; row-level security; the suite's isolation suite against `prism_studio`; no cross-workspace query outside the operator's audited views |
| A person without the permission reading a run's content through an event stream | The stream is authorised as the run is, and content events are withheld from a caller who may read the run but not its content |
| Guessing a password | A limit by account and by address; a delay that grows; a second factor |
| A compromised design part | It holds no provider credential and no data of the components. It can publish, which is audited, and a runtime that reads artefacts over HTTP verifies each against its content hash |

## 8. Audit

Studio writes its own actions into the deployment's one audit trail, through the agent plane.

| Action | Recorded with |
|---|---|
| Sign-in, sign-out, a failed sign-in, a second factor added or removed | The user, the method, the address |
| A member added, removed or given another role; a grant; a key created or revoked | Who, to whom, what |
| A workspace created, suspended, exported, deleted | Who; what each component reported |
| A publication | The design, the version, the document hash, each artefact's hash, the policy version |
| A change of an app's live version; a pending change confirmed or refused | From, to, by whom |
| A change of policy, of a model setting, of a tool, an MCP server, a sandbox profile, a required guardrail | The difference, with secret values absent |
| A secret set or rotated | Its name, never its value |
| A cross-workspace read by an operator | Who, which workspace, what |

Each record has the suite's audit shape: tenant, actor, action, target, outcome, time, run and trace where there are any, and content referred to by hash. An action outside any workspace goes to the system chain.

## 9. Privacy

| Request | Studio does |
|---|---|
| Export a user's data | Their account, memberships, sessions and transcripts from Studio; then each component's export for the user |
| Delete a user's data | Their sessions and transcripts; then `DeleteUserDataAsync` on the agent plane and `ForgetUserAsync` on the context plane; then the account, unless a workspace's retention holds it. Audit records keep the user's identifier and no content |
| Retention | A workspace sets how long sessions, runs and uploads are kept. Studio deletes its own rows and projects the setting to each component |
