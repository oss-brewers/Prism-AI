# The HTTP interface

The package `PrismAI.Agents.Server` exposes runs over HTTP for a host that does not want to write those endpoints itself. It is optional: an
application can call `IAgentRunner`, `IRunReader`, `IRunControl` and `ITenantAdministration` directly.

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Operations/Hosting.cs#program -->
```csharp
var builder = WebApplication.CreateBuilder(args);
var agents = builder.Services.AddPrismAgents(builder.Configuration);
new SupportComposition().Compose(agents, builder.Configuration);
builder.Services.AddPrismAgentsServer();   // the HTTP routes' services and the health checks
builder.Services.AddAuthentication();      // the deployment's own schemes
builder.Services.AddAuthorization();

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapPrismAgents("/agents-api").RequireAuthorization();   // also maps /health/live and /health/ready
```

[Deployment](deployment.md) explains the composition class this uses, and the sample [Server](../../samples/Server) runs one.

## Rules every route follows

| Rule | What it means |
|---|---|
| Authentication | Every request is authenticated by your host's own schemes; the package adds none, and refuses to map its routes on an application with no authentication outside development |
| Tenant | Resolved from the credential by your `ITenantResolver`. A caller who is not authenticated gets 401 with `tenant.unresolved`; one whose credential names no tenant gets 403 |
| Permissions | Each route calls one operation, which demands its permission ([permissions](../reference/permissions.md)) |
| Errors | Problem details with `code` (a code of [the error catalogue](../reference/error-codes.md)), `retryable` and `traceId`; the HTTP status follows the code's kind |
| Streams | Server-sent events: the id is the event's sequence, the name its type; `Last-Event-ID` resumes after a sequence; a comment line every 15 seconds keeps the connection open. A client that disconnects detaches and does not cancel the run. A failure after a stream has begun is its last frame, `event: error` |
| Idempotency | A start with `Idempotency-Key` (at most 200 characters) returns the first run when it is retried |
| Limits | A body of at most one mebibyte (`request.too_large`); at most eight open streams per caller of a tenant (`request.stream_limit`, retryable, with `Retry-After`). Both are set in `PrismAgentsServerOptions` |
| Request ids | A request id in a route is escaped: `%2F` for its slashes |
| Health | `/health/live` and `/health/ready` at the root, open to every caller ([health](health.md)) |

On the Prism AI Workflow run host, `app.MapPrismAgentsWorkflowApi(prefix)` also maps the part of Prism AI Workflow's own interface that is
safe for agents (the approval queue and decisions, an instance's read, timeline, cancel, suspend and resume, and the configuration of one
`tool:` or `risk:` subject), behind a filter that sets the tenant from the credential and checks the permission. Its other routes answer 404.

## Routes

Under the prefix you map (`/agents-api` in the OpenAPI document). Generated from the committed OpenAPI document,
[server-openapi.json](../reference/server-openapi.json), which the server's tests generate from the mapped routes; both are checked by the
build. The document holds the request and response shapes.

<!-- BEGIN GENERATED: routes -->
### Runs

| Route | What it does |
|---|---|
| `POST /agents/{agent}/runs` | Starts a run of the agent. With Accept: text/event-stream the response is the run's event stream; otherwise 202 with the run's location. Idempotency-Key makes a retried start return the first run. Needs runs.start. |
| `GET /runs` | The caller's tenant's runs, newest first, in pages of at most 200, by session, status, agent and time. Needs runs.read. |
| `GET /runs/{runId}` | The run record, with its status as the run host reports it and its host reference. Needs runs.read. |
| `GET /runs/{runId}/result` | The result of a run that has ended. Needs runs.read; its output and messages only with runs.read_content. |
| `GET /runs/{runId}/events` | The run's event stream as server-sent events: the id is the event's sequence, the name its type. Last-Event-ID (or after) resumes after a sequence. A client that disconnects detaches; it does not cancel the run. Needs runs.read. |
| `GET /runs/{runId}/files/{fileId}` | A file the run received or produced, as a stream. Needs runs.read_content. |
| `GET /runs/{runId}/pending` | What the run waits for while it is parked, as its run host reports it: each approval with its terms (no argument), and each question to the user with its question, the schema of its answer and its expiry. Empty for a run that waits for nothing. Needs runs.read. |
| `GET /runs/{runId}/files` | The records of the files the run received or produced, newest first, in pages of at most 200: name, media type, origin, size and SHA-256. Needs runs.read_content. |
| `POST /runs/{runId}/inputs/{requestId}` | Answers a question the run asked, as the caller; the answer is checked against the question's schema. Needs runs.answer, or the run's own user. |
| `POST /runs/{runId}/cancel` | Cancels the run; it ends cancelled. A second cancellation changes nothing. Needs runs.cancel. |
| `POST /runs/{runId}/suspend` | Suspends the run: the step in flight finishes, and no other starts until it is resumed. Needs runs.suspend. |
| `POST /runs/{runId}/resume` | Resumes a suspended run. Needs runs.suspend. |

### Data

| Route | What it does |
|---|---|
| `DELETE /runs/{runId}` | Deletes a run with the runs it started, their journals, context items and files. Needs data.delete. |
| `DELETE /sessions/{sessionId}` | Deletes a session, its messages, state and runs. Needs data.delete. |
| `DELETE /users/{userId}/data` | Deletes what Prism-Agents holds of a user of the caller's tenant. Needs data.delete. |
| `DELETE /users/{userId}/memory` | Deletes a user's long-term memory. Needs data.delete. |

### Approvals

| Route | What it does |
|---|---|
| `GET /runs/{runId}/approvals/{requestId}` | What an approver is shown for a call that waits, built from the journal; the arguments only with runs.read_content. Needs approvals.decide. |
| `PUT /runs/{runId}/approvals/{requestId}` | An approver's edit of the arguments of a call that waits: checked against the tool's schema and kept with the call; returns its SHA-256, which a decision through Prism AI Workflow's queue carries. Needs approvals.decide. |
| `POST /runs/{runId}/approvals/{requestId}` | Decides a call that waits for approval, as the caller: approve, approve with edited arguments, or reject with a reason. Needs approvals.decide; the approver rules apply. |
| `GET /approvals` | The pending approvals of the caller's tenant that the approver rules let the caller decide, oldest first, without arguments. Needs approvals.decide, and a run host that keeps a queue. |

### Tenant

| Route | What it does |
|---|---|
| `GET /tenant/settings` | A version of the caller's tenant's settings, the current one by default. Needs settings.read. |
| `PUT /tenant/settings` | Writes a new version of the caller's tenant's settings over the version read; a setting that would widen the deployment's is refused. Needs settings.write, and policy.write for a change of the approval policy. |
| `PUT /tenant/approval-policy` | Replaces the caller's tenant's approval policy for its tools and risk classes; a rule the deployment or an author locked cannot be relaxed. Needs policy.write. |
| `GET /tenant/quotas` | The caller's tenant's own quota limits. Needs settings.read. |
| `PUT /tenant/quotas` | Sets the caller's tenant's quota limits. Needs settings.write. |

### Administration

| Route | What it does |
|---|---|
| `GET /admin/tenants` | The tenants of the deployment. Needs runs.read_all_tenants in the system scope; audited. |
| `GET /admin/runs` | Runs of every tenant, newest first, without content. Needs runs.read_all_tenants in the system scope; audited. |
| `POST /admin/tenants/{tenant}` | Creates a tenant, or returns it when it exists. Needs tenants.manage in that tenant. |
| `POST /admin/tenants/{tenant}/suspend` | Suspends a tenant: new runs are refused and its runs are suspended. Needs tenants.manage. |
| `POST /admin/tenants/{tenant}/resume` | Lifts a tenant's suspension and resumes its suspended runs. Needs tenants.manage. |
| `POST /admin/tenants/{tenant}/deletion` | Requests the deletion of a tenant and all its data after the grace period. Needs tenants.manage. |
| `DELETE /admin/tenants/{tenant}/deletion` | Withdraws a deletion whose grace period has not passed. Needs tenants.manage. |
| `GET /admin/tenants/{tenant}/operations/{operationId}` | A tenant's operation, with its progress and whether it is overdue. Needs tenants.manage. |
| `GET /admin/tenants/{tenant}/export` | One zip archive of the tenant's data, with a manifest. Needs tenants.export. |
<!-- END GENERATED: routes -->

A start's body is `input` (a text, or messages of the roles `user` and `assistant`), and optionally `session`, `agentVersion`, `metadata` and
`dryRun`. The run acts for the caller. With `Accept: text/event-stream` the response is the run's event stream; otherwise 202 with the run's
location.

The [operator console](operator-console.md) is a browser application over these routes.
