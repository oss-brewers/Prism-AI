# Configuration reference

Prism-Agents reads its settings from .NET configuration (`appsettings.json`, environment variables, user secrets, any provider you add),
under the root `Prism:Agents`. Every section is checked when the host starts: a value out of range stops the host with
`configuration.invalid`, and the message names the key and says what would be valid.

- In an environment variable, write `__` for each `:`: `Prism__Agents__Quotas__MaxConcurrentRuns=50`.
- A list is written with indexes: `Prism:Agents:Tools:HostedTools:0=WebSearch`, or as a JSON array in `appsettings.json`.
- A time span is written as `d.hh:mm:ss` or `hh:mm:ss`: `00:00:30` is 30 seconds, `7.00:00:00` is seven days.
- `prism-agents config explain` prints the effective value of every key and where it came from, with secrets masked, and says whether a host
  with that configuration would start ([the command-line tool](cli.md#prism-agents-config-explain)).

## How the layers narrow each other

A value set by the deployment is the widest anything can be. A tenant's settings can narrow it but never widen it, and an agent or a request
can narrow it again where that is allowed. A tenant administrator who asks for more than the deployment allows is refused with
`settings.exceeds_deployment`, and the attempt is recorded in the tenant's audit trail ([tenancy](../security/tenancy.md)).

| Changes take effect | Settings |
|---|---|
| At once, without a restart | A tenant's settings and quotas, the outbound allow-list, Prism Gateway's price table |
| When the process starts | Everything on this page |

## Settings that need a decision for 1.0

Some defaults fail closed and need a deliberate setting; [the changes that need your action](release-notes-actions.md) lists them with what to
do. In short:

| Key | Why |
|---|---|
| `Prism:Agents:Quotas:MaxConcurrentRuns` | The ceiling no tenant's limit of concurrent runs can pass. Without it, `DefaultConcurrentRuns` is the ceiling |
| `Prism:Agents:Tools:HostedTools` | The hosted tools of model providers the deployment permits. Empty by default: none is offered |
| `Prism:Agents:Stores:PostgreSql:ManagementConnectionString` | The login of the management role, which reads across tenants. Without it every read across tenants is refused |
| `Prism:Agents:Stores:PostgreSql:AllowInsecureTransport` | Lets the database connections go without verified TLS. Off by default; the start-up log names each connection it lets through |

The settings of agents defined in configuration, under `Prism:Agents:Agents:<name>`, are described in
[defining agents](../guides/defining-agents.md). Prism Gateway's settings (`Prism:Gateway`) are the gateway's own.

## Every key

Generated from the options classes and their documentation comments, and compared with them by the documentation build, so this table is
the code's. *Default* is the value when the key is absent; `none` means the key has no value.

<!-- BEGIN GENERATED: configuration -->
### `Prism:Agents:Tenancy`

The settings of tenancy, under `Prism:Agents:Tenancy`. Package: `PrismAI.Agents`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `Mode` | one of `Resolver`, `SingleTenant` | `Resolver` | How the tenant of a call is found. Default: `TenancyMode.Resolver`, the host supplies a resolver. |
| `DefaultTenant` | text | `default` | The tenant of a single-tenant host: letters, digits, hyphens, underscores and dots, at most 128 characters. Default: `default`. |
| `DeletionGrace` | time span (`d.hh:mm:ss`) | `7.00:00:00` | How long a tenant's deletion waits before it starts, during which it can be withdrawn. At least zero. |
| `DeletionDeadline` | time span (`d.hh:mm:ss`) | `30.00:00:00` | The time from a deletion request within which every store has removed the tenant's data. Longer than `TenancyOptions.DeletionGrace`. |
| `SettingsCacheExpiry` | time span (`d.hh:mm:ss`) | `00:00:30` | How long a tenant's effective settings are cached for one version of them. A change of the settings is a new version, and is seen by the next run at once; the expiry bounds how long a change of the deployment's own values takes to reach a cached version. Positive. |

### `Prism:Agents:Limits`

The default limits of a run, under `Prism:Agents:Limits`, and the deployment's ceiling for each, under `Prism:Agents:Limits:Ceiling`. A tenant may lower a ceiling, an agent and a request may set their own values, and nothing may exceed the ceiling above it. Package: `PrismAI.Agents`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `Ceiling:MaxSteps` | whole number | `200` | The most steps a run takes. |
| `Ceiling:MaxTokens` | whole number | `2000000` | The most input and output tokens over the whole tree of runs. |
| `Ceiling:MaxCost` | number, or empty | none | The most a run may cost, in the deployment's currency; null where no price is set. |
| `Ceiling:MaxActiveTime` | time span (`d.hh:mm:ss`) | `01:00:00` | The most time a run spends running; time parked is not counted. |
| `Ceiling:MaxToolCallsPerStep` | whole number | `64` | The most tool calls in one step. |
| `Ceiling:MaxParallelToolCalls` | whole number | `16` | The most tool calls that run at once. |
| `Ceiling:MaxDepth` | whole number | `5` | The most levels of delegation. |
| `Ceiling:MaxAgents` | whole number | `32` | The most agents in one tree of runs. |
| `Ceiling:RepeatedCallLimit` | whole number | `10` | How many times in a row the same tool may be called with the same arguments before the run ends. |
| `Ceiling:MaxOutputRepairs` | whole number | `5` | The most attempts to repair output that does not match its schema. |
| `MaxSteps` | whole number | `25` | The most steps a run takes. |
| `MaxTokens` | whole number | `200000` | The most input and output tokens over the whole tree of runs. |
| `MaxCost` | number, or empty | none | The most a run may cost, in the deployment's currency; null where no price is set. |
| `MaxActiveTime` | time span (`d.hh:mm:ss`) | `00:10:00` | The most time a run spends running; time parked is not counted. |
| `MaxToolCallsPerStep` | whole number | `16` | The most tool calls in one step. |
| `MaxParallelToolCalls` | whole number | `4` | The most tool calls that run at once. |
| `MaxDepth` | whole number | `3` | The most levels of delegation. |
| `MaxAgents` | whole number | `8` | The most agents in one tree of runs. |
| `RepeatedCallLimit` | whole number | `3` | How many times in a row the same tool may be called with the same arguments before the run ends. |
| `MaxOutputRepairs` | whole number | `2` | The most attempts to repair output that does not match its schema. |

### `Prism:Agents:Stores`

The settings of the stores, under `Prism:Agents:Stores`. Package: `PrismAI.Agents`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `InMemory:AllowInProduction` | `true` or `false` | `false` | Whether the in-memory stores may be used in the production environment. |
| `InMemory:MaxRunsPerTenant` | whole number | `10000` | The most runs kept for one tenant; past it, the oldest finished runs are evicted first. |
| `InMemory:MaxSessionsPerTenant` | whole number | `10000` | The most sessions kept for one tenant; past it, the least recently updated sessions with no run in flight are evicted first. |

### `Prism:Agents:Tools`

The deployment's tool policy, under `Prism:Agents:Tools`. A tenant's tool policy is narrowed to it: the tools allowed are those both allow, and the highest risk class is the lower of the two. Package: `PrismAI.Agents`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `Allowed` | list of text | none | The tools the deployment permits, by name; every tool when null. |
| `MaxRisk` | one of `ReadOnly`, `StateChanging`, `Destructive` | `Destructive` | The highest risk class the deployment permits. Default: `ToolRisk.Destructive`, every class. |
| `DefaultTimeout` | time span (`d.hh:mm:ss`) | `00:01:00` | How long a call of a tool may take when the tool leaves its `ToolDescriptor.Timeout` at the default of 60 seconds. |
| `HostedTools` | list of `CodeInterpreter`, `WebSearch`, `McpServer` | empty | The kinds of tool a model's provider runs itself that the deployment permits: none by default. A tenant's `ToolPolicy.HostedTools` may permit only kinds listed here; a hosted tool is offered only where the agent enables it, the tenant permits its kind and the deployment does too. |
| `McpServerHosts` | list of text | empty | The hosts at which a tenant may register an MCP server of its own, each a host name compared ignoring case, or `*.` and a domain for its subdomains. None by default: a tenant registers no server until the operator lists its host. |

### `Prism:Agents:Sandbox`

The deployment's sandbox policy, under `Prism:Agents:Sandbox`. A tenant's settings and an agent's definition may tighten it and never loosen it. Package: `PrismAI.Agents`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `Provider` | text | none | The id of the provider to use, such as `container`; when null, the first registered provider that runs the language and reaches the minimum level. |
| `MinimumIsolation` | one of `None`, `SharedKernel`, `UserSpaceKernel`, `VirtualMachine`, or empty | none | The minimum isolation level of every sandbox: at least `SandboxIsolation.SharedKernel`. When null, `SandboxIsolation.UserSpaceKernel` in a multi-tenant deployment and `SandboxIsolation.SharedKernel` where the host is single-tenant. A multi-tenant deployment that sets shared kernel on purpose is warned of it at every start. |
| `Limits:Processors` | number | `1` | Processors. |
| `Limits:CpuTime` | time span (`d.hh:mm:ss`) | `00:01:00` | Processor time. |
| `Limits:MemoryBytes` | whole number | `536870912` | Memory, swap included, in bytes. |
| `Limits:Processes` | whole number | `64` | Processes at once. |
| `Limits:WorkDiskBytes` | whole number | `268435456` | The work folder, in bytes. |
| `Limits:TempDiskBytes` | whole number | `67108864` | The temporary folder, in bytes. |
| `Limits:WallClock` | time span (`d.hh:mm:ss`) | `00:01:00` | Wall-clock time of one execution. |
| `Limits:OutputBytes` | whole number | `1048576` | What is kept of each output stream, in bytes. |
| `Limits:FileBytes` | whole number | `16777216` | One file copied in or out, in bytes. |
| `Limits:ExecutionFileBytes` | whole number | `67108864` | The files of one execution together, in bytes. |
| `Limits:ExecutionFiles` | whole number | `64` | How many files may be copied in, and how many copied out, for one execution. |
| `AllowedDestinations` | list of text | empty | The network destinations a tenant's policy may allow, each as `host:port`; none by default, so no sandbox has a network. |
| `IdleLimit` | time span (`d.hh:mm:ss`) | `00:10:00` | How long a session's sandbox may go unused before it is destroyed with its files. Positive. |

### `Prism:Agents:Secrets`

The settings of secrets, under `Prism:Agents:Secrets`. Package: `PrismAI.Agents`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `MaxAge` | time span (`d.hh:mm:ss`) | `00:05:00` | How long a secret fetched from the host's provider is kept before it is fetched again, so that a rotated credential takes effect without a restart. Positive, at most one day. |

### `Prism:Agents:Telemetry`

The settings of telemetry, under `Prism:Agents:Telemetry`. Package: `PrismAI.Agents`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `CaptureContent` | `true` or `false` | `false` | Whether prompt and response content may reach a span. Content is captured for a tenant only when this and the tenant's `CaptureContent` are both on, and then only after the redactor, with the purpose `Telemetry`. |
| `MetricsByTenant` | `true` or `false` | `false` | Whether the tenant is a dimension of every metric. Off by default: a deployment with thousands of tenants would otherwise multiply every series by that number. |
| `ResumeMode` | one of `Continue`, `Link` | `Continue` | How a segment of a run that resumes, after a park or in another process, joins the run's trace. Default: `TelemetryResumeMode.Continue`. |

### `Prism:Agents:Redaction`

The settings of redaction, under `Prism:Agents:Redaction`. Package: `PrismAI.Agents`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `AllowLossyResume` | `true` or `false` | `false` | Redact what a resumed step needs exactly, the model's response and the arguments of calls that have not run, as soon as it is recorded, rather than keeping it exact and encrypted until the step's commit. Needed to run a redactor with no key provider under a durable run host: a call whose arguments the redactor changed, and whose step a restart interrupted, is then not executed after the restart. |
| `MaskToolResults` | `true` or `false` | `false` | Pass every tool result through the host's redactor, for the purpose `ModelCall`, before it enters the history a model is sent. Off by default, because masking what a model is sent changes what an agent can do; credential values revealed in the process are masked in every result whatever this says. |

### `Prism:Agents:Files`

The limits of the file store, under `Prism:Agents:Files`. A write that passes a limit is cut off while it streams, and what it wrote is removed. Package: `PrismAI.Agents`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `MaxFileBytes` | whole number | `67108864` | The largest file, in bytes. |
| `MaxRunBytes` | whole number | `268435456` | The most bytes the files of one run may hold together. |
| `MaxTenantBytes` | whole number, or empty | none | The most bytes the files of one tenant may hold together; no limit when null. |
| `MaxModelPartBytes` | whole number | `20971520` | The largest part of a run's input that goes to a model, such as an image, in bytes: its bytes are held in memory for the request that carries them, so a larger part is refused before the run starts. |
| `AllowedMediaTypes` | list of text | empty | The media types a file may have, such as `text/csv` or `image/*`; every type when empty. |
| `AllowUriInput` | `true` or `false` | `false` | Whether a run's input may carry a part by reference (`UriContent`), which the model's provider fetches, not Prism-Agents: a switch that widens, so a tenant's `TenantSettings.AllowUriInput` takes effect only when this is on too. |

### `Prism:Agents:Http`

The HTTP settings of Prism-Agents, under `Prism:Agents:Http`. Package: `PrismAI.Agents`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `Outbound:AllowPrivateNetworks` | `true` or `false` | `false` | Lets calls reach private, loopback, link-local and other non-public addresses; for a closed deployment only. |
| `Outbound:AllowedHosts` | list of text | empty | Host names, compared without regard to case, that may be reached although they resolve to an address that is not public, by a client of every purpose: `http_fetch` and a tenant's model endpoint as much as the operator's own services. A destination of the operator's, such as a sandbox executor or an MCP server on the deployment's network, belongs in `OutboundHttpOptions.AllowedHostsByPurpose` instead, so that a destination a model or a tenant chose cannot reach it. A tenant can add nothing to it. |
| `Outbound:AllowedHostsByPurpose:<name>` | list of text | empty | Host names that may be reached although their address is not public, by the clients of one purpose alone, keyed by the purpose or by its family, the part before its first `:` (so `mcp` serves `mcp:orders`; configuration can name only a family, since it separates sections with `:`). The families of the framework are `sandbox` (the remote executor), `mcp`, `prism-rag`, `a2a`, `model` (a tenant's model endpoint, through `OutboundEndpointGuard`) and each tool's name, such as `http_fetch`. Compared without regard to case. A tenant can add nothing to it. |
| `Outbound:RequireTls` | `true` or `false` | `true` | Whether only `https` is allowed. Default: true. False turns plain http on for every client of the guard, which the start-up log says; a connection of the operator's that needs plain http has a setting of its own instead, such as `Prism:Agents:Sandbox:Remote:AllowPlainHttp` or an MCP registration's `AllowPlainHttp`. |
| `Outbound:Timeout` | time span (`d.hh:mm:ss`) | `00:00:30` | How long a call may take, its redirects included. Positive, at most 10 minutes. |
| `Outbound:ConnectTimeout` | time span (`d.hh:mm:ss`) | `00:00:10` | How long opening one connection may take. Positive, at most `OutboundHttpOptions.Timeout`. |
| `Outbound:MaxRedirects` | whole number | `5` | The most redirects a call follows, each checked as a new destination; 0 returns a redirect as it is. From 0 to 20. |
| `Outbound:MaxResponseBytes` | whole number | `10485760` | The most bytes of an answer a client buffers; a larger answer fails. A caller that reads a stream reads it through `CappedContent`. Positive. |

### `Prism:Agents:RunHost`

The settings of the run hosts, under `Prism:Agents:RunHost`. Package: `PrismAI.Agents`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `InProcess:EventLogCapacity` | whole number | `10000` | The most stored events kept for one run; past it the oldest are dropped, and a reader that asks for them is told of the gap. |
| `InProcess:FinishedRetention` | time span (`d.hh:mm:ss`) | `00:05:00` | How long a run's events and state are kept after it ends, for a late reader. |
| `InProcess:ReaderBufferCapacity` | whole number | `1024` | The events one reader may fall behind before it slows its own run. |
| `InProcess:MaxAttempts` | whole number | `3` | The attempts at a step whose advance failed as a failure of the host, such as a store that could not be reached, before the run ends with `host.retries_exhausted`. |
| `InProcess:RetryDelay` | time span (`d.hh:mm:ss`) | `00:00:01` | The wait before a step is advanced again after such a failure; it doubles with each attempt. |
| `InProcess:HostInstance` | text | none | The name of this process in the commits it writes; the machine's name and the process's identifier when null. |

### `Prism:Agents:Quotas`

The deployment's defaults for the quota Prism-Agents keeps: `Prism:Agents:Quotas`. A tenant's own limit in its quotas replaces a default, within the deployment's ceiling: a tenant's limit can never exceed it. Quotas on tokens and cost are Prism Gateway's. Package: `PrismAI.Agents`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `DefaultConcurrentRuns` | whole number, or empty | none | The most root runs of a tenant that are pending or running at once, for a tenant without a limit of its own; none when null. |
| `MaxConcurrentRuns` | whole number, or empty | none | The ceiling of a tenant's own limit on concurrent runs: a tenant administrator may set any limit up to it, and a write above it is refused with `settings.exceeds_deployment` and audited; a limit stored above it, before the ceiling was lowered, is applied as the ceiling. When null the ceiling is `QuotasOptions.DefaultConcurrentRuns`, so that a tenant can lower the deployment's default and not raise it; when both are null there is no ceiling. |
| `WarningFraction` | number | `0.8` | The share of a tenant's limit on concurrent runs at which an admission writes a warning to the log and increments `prism.agents.quota.warnings`, from above 0 to 1. |

### `Prism:Agents:Sessions`

The deployment's rules for sessions: `Prism:Agents:Sessions`. Package: `PrismAI.Agents`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `Retention` | time span (`d.hh:mm:ss`), or empty | none | How long a new session may be continued, from its creation: its `expires_at`, after which a start that continues it is refused with `session.expired` and retention may purge it. Kept until deleted when null. |

### `Prism:Agents:Approvals`

The deployment's approval settings, under `Prism:Agents:Approvals`. Package: `PrismAI.Agents`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `Rules` | list of DeploymentApprovalRule | empty | The deployment's own approval rules, for every agent. They are tried before an agent's, and are always locked: no tenant can relax them. |
| `Rules:<n>:Tools` | list of text | empty | The tools the rule covers, by name. |
| `Rules:<n>:MinimumRisk` | one of `ReadOnly`, `StateChanging`, `Destructive`, or empty | none | The lowest risk class the rule covers; none when null. |
| `Rules:<n>:Origins` | list of `Model`, `Sandbox`, `Delegate`, `Provider` | empty | The origins of the calls the rule covers; every origin when empty. |
| `Rules:<n>:Approvers` | list of text | empty | Who may approve, such as `group:security`. At least one. |
| `Rules:<n>:RequiredApprovers` | whole number | `1` | How many distinct approvers must approve. |
| `Rules:<n>:Expiry` | time span (`d.hh:mm:ss`), or empty | none | How long a request waits; `ApprovalsOptions.DefaultExpiry` when null. |
| `Rules:<n>:OnExpiry` | one of `Reject`, `EndRun`, `Approve` | `Reject` | What happens when nobody decides in time. |
| `Rules:<n>:EscalationAssignees` | list of text | empty | Who joins the approvers when the request first expires. |
| `Rules:<n>:AllowEdit` | `true` or `false` | `false` | Whether an approver may edit the arguments. |
| `Rules:<n>:SeparateFromRequester` | `true` or `false` | `false` | Whether the user the run acts for is refused as an approver. |
| `Rules:<n>:Reason` | text | none | Why the rule asks, for the approver. |
| `LockAuthorRules` | `true` or `false` | `false` | Whether every author's rule is locked as well, so that no tenant can relax it. |
| `AllowApproveOnExpiry` | `true` or `false` | `false` | Whether a rule may approve a call when nobody decided in time (`ApprovalExpiryAction.Approve`). |
| `DefaultExpiry` | time span (`d.hh:mm:ss`) | `1.00:00:00` | How long a request waits for a decision when its rule sets no expiry. |
| `QuestionExpiry` | time span (`d.hh:mm:ss`), or empty | none | How long a question to the user (`ask_user`) waits for its answer, from the response that asked it. When it passes, the run host's own sweep answers the question with "no answer was given in time", which the model reads as the call's result, and the run goes on. |
| `AllowCallerDecisions` | `true` or `false` | `false` | Whether the caller of a framework run (`PrismAgent`, `PrismRunOptions.Caller`) may answer the framework's approval content itself where the run host keeps a queue of approvals. The decision then goes through the approver rules as the caller's, as any other does. |

### `Prism:Agents:Retention`

The deployment's retention of content: `Prism:Agents:Retention`. A tenant's settings may set its own periods within `RetentionOptions.Minimum` and `RetentionOptions.Maximum`. Sessions keep the period of `Prism:Agents:Sessions:Retention`. Audit records have a retention of their own, which `prism-agents audit purge` applies. Package: `PrismAI.Agents`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `Runs` | time span (`d.hh:mm:ss`), or empty | `90.00:00:00` | How long a finished run is kept, with its journal, context items and files, after it ended; kept until deleted when null. |
| `UnfinishedFiles` | time span (`d.hh:mm:ss`) | `1.00:00:00` | How long a file whose writing never finished is kept. |
| `Minimum` | time span (`d.hh:mm:ss`) | `1.00:00:00` | The shortest period a tenant may set. |
| `Maximum` | time span (`d.hh:mm:ss`), or empty | none | The longest period a tenant may set; no bound when null. |
| `Interval` | time span (`d.hh:mm:ss`), or empty | none | How often a host process runs the retention service and the tenant deletions that are due; not in this process when null, where the operator runs `prism-agents retention purge` instead. One process at a time runs it. |
| `BatchSize` | whole number | `200` | How many runs, sessions or files one batch deletes. |

### `Prism:Agents:Stores:PostgreSql`

The settings of the PostgreSQL stores, under `Prism:Agents:Stores:PostgreSql`. The schema is `prism_agents`: its name is part of the policies, the roles and the suite's contract, so it is not a setting. Package: `PrismAI.Agents.Stores.PostgreSql`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `ConnectionString` | text | none | The application role's connection string to the shared database: every tenant without a database of its own, and the versions of agents. Required unless the host registers its own `ITenantConnectionResolver`. |
| `TenantConnectionStrings:<name>` | text | empty | Tenants with a database of their own: the tenant's identifier and the application role's connection string to that database, which has the same schema and policies. |
| `ManagementConnectionString` | text | none | The connection string of a login of the role `prism_agents_management` to the shared database: the management reader and the background services that find their work across tenants (the start-up sweep, retention, the deletion of tenants, the reconciliation of quotas) read through it, and the application role cannot (the database ignores its setting of the scope). Optional: without it every read across tenants is refused with `configuration.invalid`. Give it only to the processes that need such reads. The login is a member of `prism_agents_management` and of neither `prism_agents_app` nor `prism_agents_owner`, which the start-up check verifies. |
| `TenantManagementConnectionStrings:<name>` | text | empty | The management login's connection string to the database of a tenant of `PostgreSqlStoreOptions.TenantConnectionStrings`, by the tenant's identifier. A tenant's database without one is reached with its application connection string and the user name and password of `PostgreSqlStoreOptions.ManagementConnectionString`. |
| `RequireTenantDatabase` | `true` or `false` | `false` | Refuse a tenant that has no database of its own, rather than place it in the shared database. Off by default. |
| `CommandTimeout` | time span (`d.hh:mm:ss`) | `00:00:15` | The timeout of every command. |
| `AllowInsecureTransport` | `true` or `false` | `false` | Permits a connection that does not ask for TLS with verification of the server. Off by default. |
| `MinServerVersion` | whole number | `15` | The lowest major version of the server the start-up check accepts; at least `PostgreSqlStoreOptions.LowestServerVersion`. |
| `MaxServerVersion` | whole number | `18` | The highest major version of the server the start-up check accepts: the newest this release was tested on. |

### `Prism:Agents:RunHost:PrismWorkflow`

The settings of the Prism AI Workflow host, bound from `Prism:Agents:RunHost:PrismWorkflow`, with `PrismWorkflowRunHostOptions.VersionGrace` from `Prism:Agents:RunHost:VersionGrace`. Validated when the host starts. Package: `PrismAI.Agents.PrismWorkflow`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `MaxAttempts` | whole number | `3` | How many times an instance is attempted before a failure of the host ends its run with `host.retries_exhausted` (`StartInstanceRequest.MaxAttempts`). At least 1; 3 by default. |
| `HostInstance` | text | none | The name of this process, as the segments' commits and Prism AI Workflow's leases name it; the machine and the process when unset. |
| `DrainGrace` | time span (`d.hh:mm:ss`) | `00:00:20` | How long a process that is stopping waits for its runs to reach a step boundary before it gives them up, to be resumed from their last checkpoint by another. Positive; 20 seconds by default, within the 30 seconds that a stop is allowed. |
| `ProjectionSweepInterval` | time span (`d.hh:mm:ss`) | `00:00:05` | How often the projector looks for runs whose instance stored events in another process. Positive; 5 seconds by default. |
| `VersionGrace` | time span (`d.hh:mm:ss`) | `00:15:00` | How long a version of an agent that this process no longer holds stays resolvable for its runs in flight, counted from the last time a process reported it. Within it, a claim of such a run is rescheduled so that a process that holds the version takes it; past it, the run ends with `agent.version_unavailable`. Positive; 15 minutes by default. |
| `VersionReportInterval` | time span (`d.hh:mm:ss`) | `00:05:00` | How often this process reports the versions of agents it holds. Positive, and shorter than `PrismWorkflowRunHostOptions.VersionGrace`; 5 minutes by default. |

### `Prism:Agents:Mcp`

The operator's settings of the MCP client, under `Prism:Agents:Mcp`. Package: `PrismAI.Agents.Mcp`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `AllowStdio` | `true` or `false` | `false` | Whether an MCP server may be a process the host starts. Off by default: a stdio server runs on the host, with its rights. |
| `StdioCommands` | list of text | empty | The commands such a server may be started with, when `McpOptions.AllowStdio` is on; compared exactly. |
| `IdleTimeout` | time span (`d.hh:mm:ss`) | `00:05:00` | How long an unused connection is kept before the reaper closes it. Positive. |
| `ToolListRefresh` | time span (`d.hh:mm:ss`) | `00:01:00` | How long a server's tool list is used before it is listed again, for a server that does not announce a change. Positive. |
| `ConnectTimeout` | time span (`d.hh:mm:ss`) | `00:00:30` | How long a connection, its handshake included, may take to be made. Positive, at most 5 minutes. |
| `MaxConnectionsPerTenant` | whole number | `16` | How many connections to MCP servers one tenant may hold at once. At least 1. |
| `MaxDescriptionLength` | whole number | `1024` | The longest description of a server's tool that the model is shown, in characters; a longer one is cut. 64 to 8192. |
| `ReaperInterval` | time span (`d.hh:mm:ss`) | `00:00:30` | How often the reaper looks for idle and aged connections. Positive. |

### `Prism:Agents:PrismRag`

The deployment's settings of the Prism-RAG connection, `Prism:Agents:PrismRag`. A tenant's address, workspace and credential are its own settings (`TenantSettings.PrismRag`), never these. Package: `PrismAI.Agents.PrismRag`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `MaxRetries` | whole number | `2` | How many more times a call refused with 429, 503 or 504 is sent, after the time Prism-RAG asks for: the policy of a read-only tool. |
| `Timeout` | time span (`d.hh:mm:ss`) | `00:00:10` | The time a call may take when neither the tenant nor the agent says. |
| `MaxPassageCharacters` | whole number | `4000` | The most characters of a passage or a chunk a tool's result holds; a longer one is cut with a marker. |

### `Prism:Agents:Sandbox:Container`

The container provider's settings, under `Prism:Agents:Sandbox:Container`. The limits of each sandbox are not here: they come with each acquisition, from the deployment's, the tenant's and the agent's policy (`Prism:Agents:Sandbox`). Package: `PrismAI.Agents.Sandbox.Container`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `Endpoint` | URL | none | The address of the engine's API, such as `unix:///run/podman/podman.sock`; the platform's default socket or pipe when null. The engine is the operator's own endpoint, which the outbound guard does not cover. |
| `Runtime` | text | none | The OCI runtime each container is created with: empty for the engine's default, which gives the shared-kernel level; `runsc` for gVisor, the user-space-kernel level; a Kata runtime for a virtual machine. The level is measured, not taken from this name. |
| `PythonImage` | text | `python:3.13-slim@sha256:168d3a5d10f2152f8e8d77b6843ac82c22a846cfefeef7afdf9aa630404e82a7` | The image Python runs in, pinned by digest (`name@sha256:…`); a tag alone is refused with `sandbox.image_not_pinned`. |
| `JavaScriptImage` | text | `node:22-slim@sha256:be979e5523c76fa4d5ca4ebd3099078f220aa47ec39c48ad5b5df9314debd6eb` | The image JavaScript runs in, pinned by digest. |
| `WarmPool` | whole number | `1` | How many created containers that have never run code are kept ready for each image and set of limits, from 0 to 16. |
| `MaxAge` | time span (`d.hh:mm:ss`) | `01:00:00` | How long a container may exist before a sweep removes it, whoever made it: the bound on what a process that died leaves behind. Positive, at most one day. |
| `SweepInterval` | time span (`d.hh:mm:ss`) | `00:05:00` | How often expired containers and volumes are swept, the first time when the host starts. Positive. |
| `SeccompProfile` | text | none | A system-call filter stricter than the engine's default, as the JSON of a seccomp profile; the engine's default when null. The filter can never be turned off. |
| `EngineTimeout` | time span (`d.hh:mm:ss`) | `00:15:00` | The timeout of each call to the engine's API, above the longest execution. Positive. |
| `DeploymentEndpoints` | list of text | empty | The deployment's own endpoints, each a host, an address, `host:port` or a URI, such as the database's host: no sandbox's proxy connects to any of their addresses, whatever a network list allows. The engine's address, when it is reached over the network, is added; `ContainerSandboxBuilderExtensions.AddContainerSandbox` adds the hosts of the PostgreSQL stores' connection string (`Prism:Agents:Stores:PostgreSql:ConnectionString`). Private, loopback and link-local addresses are refused anyway. |
| `MaxSandboxes` | whole number | `32` | How many sandboxes the provider holds at once, kept for their sessions or in use, from 1 to 1024. An acquisition that would make one more first removes the sandbox of the session unused the longest; when every sandbox is in use it is refused as busy, before anything is made. |
| `MaxSandboxesPerTenant` | whole number | `8` | How many sandboxes the provider holds at once for one tenant (for the executor, one caller), from 1 to `ContainerSandboxOptions.MaxSandboxes`: the tenant's own session unused the longest gives way first, so that no tenant takes the provider's whole room. |
| `SizedWorkVolume` | `true` or `false` | `false` | Whether each sandbox's volume is made with the size of its work folder (`SandboxLimits.WorkDiskBytes`), by the local volume driver's `size` option, which the engine honours only on an XFS data root mounted with project quotas, and refuses elsewhere. Off by default: without it the work folder is held by the file-size limit of each process, the size checked after each execution, and the disk watch, which ends a session whose work folder reaches its size between executions. |

### `Prism:Agents:Sandbox:Remote`

The remote provider's settings, under `Prism:Agents:Sandbox:Remote`. The executor's address is the operator's configuration, never a tenant's; the limits of each execution come with each acquisition, from the deployment's, the tenant's and the agent's policy (`Prism:Agents:Sandbox`). Package: `PrismAI.Agents.Sandbox.Remote`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `Url` | URL | none | The executor's base address, such as `https://executor.internal:8443/`. Its connections pass the outbound guard (`Prism:Agents:Http:Outbound`), under the purpose `sandbox:remote`: an executor on a private address is listed in the guard's `AllowedHostsByPurpose:sandbox`, not in its `AllowedHosts`, which every purpose shares. An `http` address needs `RemoteSandboxOptions.AllowPlainHttp`. |
| `AllowPlainHttp` | `true` or `false` | `false` | Lets the provider reach the executor over plain `http`, to the host of `RemoteSandboxOptions.Url` alone, while every other client of the outbound guard still needs TLS. The host's start-up log names the connection. Required for an `http` address. |
| `TokenSecret` | text | none | The name of the deployment's secret that holds the executor's bearer token, read through the host's secret provider; no token is sent when null, which only an executor in development accepts. |
| `AllowProtocol10` | `true` or `false` | `false` | Lets the provider talk protocol 1.0 to an executor that does not speak 1.1, such as Prism-RAG's executor of today. Such an executor applies the time and memory limits alone and reports no isolation level, so it serves only a minimum of shared kernel, and its executions are audited as without the other limits and the image. |
| `TrustedIsolation` | one of `None`, `SharedKernel`, `UserSpaceKernel`, `VirtualMachine` | `SharedKernel` | The highest isolation level this executor is trusted to give: the level an executor reports is a claim, and a claim above this is reported at this level, with a warning. Default: `SandboxIsolation.SharedKernel`, so that an operator lists an executor for a higher level on purpose. |
| `Languages` | list of text | `python`, `javascript` | The languages the executor runs, as the provider declares them before it has asked the executor, and those of an executor of protocol 1.0, which does not say. Default: `python` and `javascript`. |
| `ExecutionMargin` | time span (`d.hh:mm:ss`) | `00:00:30` | How long beyond an execution's wall-clock limit the provider waits for its answer before it gives up, without sending it again. Positive, at most 10 minutes. |
| `CapabilitiesLifetime` | time span (`d.hh:mm:ss`) | `00:05:00` | How long what the executor said of itself is kept before it is asked again. Positive. |

### `Prism:Agents:Sandbox:Executor`

The executor's settings, under `Prism:Agents:Sandbox:Executor`. Package: `PrismAI.Agents.Sandbox.Executor`.

| Key | Type | Default | What it does |
|---|---|---|---|
| `Callers` | list of ExecutorCaller | empty | The callers the executor accepts, each with its bearer token. The caller's name separates its sessions from every other's. |
| `Callers:<n>:Name` | text | empty | The caller's name: letters, digits, hyphens, underscores and dots, as a tenant id. |
| `Callers:<n>:Token` | text | empty | The caller's bearer token, at least 32 characters. |
| `MaxConcurrentSandboxes` | whole number | `4` | Sandboxes in use at once. |
| `MaxQueue` | whole number | `16` | Requests that may wait for a sandbox, queued fairly by caller. |
| `QueueTimeout` | time span (`d.hh:mm:ss`) | `00:00:10` | How long a request waits for a sandbox before the answer is "busy". |
| `RetryAfter` | time span (`d.hh:mm:ss`) | `00:00:02` | What a busy answer tells the client to wait, in its `Retry-After`. |
| `Limits:Processors` | number | `1` | Processors. |
| `Limits:CpuTime` | time span (`d.hh:mm:ss`) | `00:01:00` | Processor time. |
| `Limits:MemoryBytes` | whole number | `536870912` | Memory, swap included, in bytes. |
| `Limits:Processes` | whole number | `64` | Processes at once. |
| `Limits:WorkDiskBytes` | whole number | `268435456` | The work folder, in bytes. |
| `Limits:TempDiskBytes` | whole number | `67108864` | The temporary folder, in bytes. |
| `Limits:WallClock` | time span (`d.hh:mm:ss`) | `00:01:00` | Wall-clock time of one execution. |
| `Limits:OutputBytes` | whole number | `1048576` | What is kept of each output stream, in bytes. |
| `Limits:FileBytes` | whole number | `16777216` | One file copied in or out, in bytes. |
| `Limits:ExecutionFileBytes` | whole number | `67108864` | The files of one execution together, in bytes. |
| `Limits:ExecutionFiles` | whole number | `64` | How many files may be copied in, and how many copied out, for one execution. |
| `AllowNetwork` | `true` or `false` | `false` | Whether a request's network list may be enforced, by the container provider's egress proxy. |
| `MaxIdle` | time span (`d.hh:mm:ss`) | `01:00:00` | The longest idle limit of a session. |
| `DefaultIdle` | time span (`d.hh:mm:ss`) | `00:10:00` | The idle limit of a session whose request names none. |
| `ReapInterval` | time span (`d.hh:mm:ss`) | `00:00:15` | How often sessions past their idle limit are ended. |
<!-- END GENERATED: configuration -->
