# Phase 8 — Observability, hosting and tooling

**Goal.** What an operator and a developer need around the runtime: traces, metrics and logs under the suite's names, health checks, a way to see exactly what a model was sent, an HTTP surface, the rest of the command-line tool, record and replay, an evaluation harness, declarative agents, samples and documentation.

**Milestone.** M8 — Operable.

**Effort.** 15.5 engineer-weeks in 12 work packages (WP-8.11 and WP-8.12 added on 2026-12-24 at the owner's request).

**Entry criteria.** Phases 1 to 3 are complete. Work packages 8.4 and 8.9 need phase 4, and work package 8.9 needs phases 5 and 6. The others can start as soon as their own dependencies are done, and several are best done alongside earlier phases.

**Exit criteria.**

1. One trace shows a run from its start to its end across steps, model calls of Prism Gateway, tool calls, approvals and a resume in another process.
2. With content capture off, no message, argument, result or passage appears in any span, metric or log (`ContentCaptureTests`).
3. The runtime registers no exporter and no listener of its own (`NoDefaultExporterTests`).
4. Every endpoint of the server package refuses a caller without its permission and never serves another tenant's data.
5. The quick start of the documentation runs as written, checked by `QuickStartSampleTests`.
6. An agent's test suite can run from cassettes with no model and no network.

| WP | Title | Size | Depends on |
|---|---|---|---|
| 8.1 | Traces, metrics and logs | L | 1.9, 2.3 |
| 8.2 | Health checks | S | 3.2 |
| 8.3 | Reconstructing a step | M | 5.2, 3.2 |
| 8.4 | The server package | L | 4.8, 3.6 |
| 8.5 | The command-line tool: the rest | M | 3.11 |
| 8.6 | Record and replay, and the rest of the testing package | M | 0.7, 2.3 |
| 8.7 | The evaluation harness | L | 8.6 |
| 8.8 | Declarative agents | M | 1.1 |
| 8.9 | Samples and the quick start | M | 4.7, 5.6, 6.8 |
| 8.10 | Documentation | L | all of the above |
| 8.11 | The operator console | M | 8.4 |
| 8.12 | The reference host and its deployment | M | 8.4, 8.5, 8.8, 8.11, 4.12 |

---

### WP-8.1 — Traces, metrics and logs

**Requirements:** OBS-1, OBS-2, OBS-3, OBS-4, OBS-5, TEN-10, PLT-10; design 11 §1 to §5 · **Depends on:** WP-1.9, WP-2.3 · **Size:** L

**Code** — `src/Prism.Agents` (`Prism.Agents.Diagnostics`), `src/Prism.Agents.OpenTelemetry`

| Type | Responsibility |
|---|---|
| `PrismAgentsTelemetry` | The activity source and the meter named `Prism.Agents`, built on `System.Diagnostics` only, so that the core needs no telemetry package |
| Spans | The shape of design 11 §2: run, step, tool call, approval wait, context provider, sandbox execution, with the generative-AI semantic conventions where they exist. The model call's span is Prism Gateway's and is a child of the step, joined by the tags of WP-1.4. A resumed run links to or continues its trace as `Prism:Agents:Telemetry:ResumeMode` says |
| Metrics | The instruments of design 11 §3 under `prism.agents.*`: runs by end reason, steps, step duration, tool calls by outcome, approvals and their wait, quota refusals, journal commit time, sandbox executions. Token and cost metrics are Prism Gateway's and are not duplicated. The tenant is a dimension only when `Prism:Agents:Telemetry:MetricsByTenant` is set |
| Logs | Source-generated `ILogger` messages with stable event identifiers, and a scope that carries the tenant, the run, the step and the agent (OBS-3, TEN-10) |
| Content capture | `Prism:Agents:Telemetry:CaptureContent`, off by default. When on, content passes the redactor for the purpose `Telemetry` first, and the framework's `EnableSensitiveData` is set to match (OBS-4) |
| `AddPrismAgentsTelemetry` | In the OpenTelemetry package: adds the source and the meter to a host's tracer and meter providers. It adds no exporter (OBS-5) |
| Suite names | The names of spans, attributes and metrics that the suite's contract fixes, as constants that a test compares with the contract (PLT-10) |

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.OpenTelemetry.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `TraceShapeTests` | Component | the span tree of a run with a tool call matches the snapshot · the gateway's model span is a child of the step · a resume in another process joins the trace as configured · an error marks the right span |
| `MetricNamesTests` | Component | every instrument, unit and dimension matches the committed list · no token or cost instrument is defined here · the tenant dimension appears only with the option |
| `LogScopeTests` | Component | every log line of a run carries tenant, run, step and agent · event identifiers are unique and stable |
| `ContentCaptureTests` | Component | with capture off, a known marker placed in messages, arguments, results and passages appears in no span, metric or log · with capture on, it appears after redaction |
| `NoDefaultExporterTests` | Component | the core starts no listener and opens no port · with no telemetry package there is no export · the telemetry package adds sources and no exporter |
| `TelemetryTenantTests` | Component | each span and log of a run names its tenant · two tenants' runs never share a trace |
| `SuiteContractNamesTests` | Unit | the names used equal the suite contract's, read from the shared contract file |

**Coverage:** core thresholds · **Verify:** `test-component`

**Done when:** exit criteria 1 to 3 hold; the committed list of instruments is the one the documentation publishes.

*Note 2026-12-24 (WP-8.1):* the run's own messages are source-generated (`AgentLog`); the ad-hoc messages other areas wrote earlier move as those areas next change. The approval wait is a histogram measured when the decision is recorded, not a span: a wait is the gap between two segments of the run. The sandbox span is emitted by the policy's wrapper around every provider's sandbox. Token and cost metrics stay Prism Gateway's, as the table says, and design 11, section 3 is revised to match (STATUS, section 4).

---

### WP-8.2 — Health checks

**Requirements:** OBS-7; design 11 §7 · **Depends on:** WP-3.2 · **Size:** S

**Code** — `src/Prism.Agents` (`Prism.Agents.Diagnostics`)

| Type | Responsibility |
|---|---|
| `AddPrismAgentsHealthChecks` | Registers checks with the host's health-check service, tagged for liveness and readiness: the stores (a bounded query), the schema version, the run host, the sandbox provider's probe, the model gateway's own check, and the knowledge connection as degraded only |
| Check rules | Each check has a timeout, never calls a model, never reads tenant data, and reports no secret or connection string in its description |

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `HealthCheckTests` | Component, Integration | healthy when all are up · unready when the database is down · degraded, not unready, when an optional component is down · a slow dependency times out · no description holds a secret |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-integration`

**Done when:** an orchestrator can use the readiness check to route traffic and the liveness check to restart.

---

### WP-8.3 — Reconstructing a step

**Requirements:** OBS-6; design 11 §6; design 07 §1 · **Depends on:** WP-5.2, WP-3.2 · **Size:** M

**Code** — `src/Prism.Agents` (`Prism.Agents.Management`)

| Type | Responsibility |
|---|---|
| `IRunReader.ReconstructStepAsync` | Rebuilds the request a model was sent for a step, from the journal: the agent version's instructions, the history as the strategy left it (the request manifest), the context items, the tools offered, the parameters, and the response received |
| `StepReconstruction` | The result, with a flag for each part that could not be rebuilt exactly (content deleted by retention, lossy redaction, a version that is gone) and the reason |
| Access | Needs `runs.read_content`. Each use is audited |

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `StepReconstructionTests` | Component, Integration | the reconstructed request equals the request the scripted model recorded, for a plain step, a step after compaction, a step with context providers and a step with a tool selection · deleted content is flagged, not invented · it needs the permission and is audited |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-integration`

**Done when:** an engineer can answer "what exactly did the model see at step n" for any run whose content is still retained.

*Note 2026-12-24 (WP-8.3):* the request manifest gains the parts the reconstruction needs (`agent`, `parameters`, and the history's `kept_ranges` and `written_detail`); the audit action is `run.reconstruct`, added to design 09, section 8.1. The command-line tool (WP-8.5) prints a reconstruction through `IRunReader.ReconstructStepAsync` (STATUS, section 4).

---

### WP-8.4 — The server package

**Requirements:** DX-4; design 11 §9 · **Depends on:** WP-4.8, WP-3.6 · **Size:** L

**Code** — `src/Prism.Agents.Server` (`Prism.Agents.Server`)

| Type | Responsibility |
|---|---|
| `MapPrismAgents` | Maps the endpoints of design 11 §9 on a host's ASP.NET Core application: start a run, stream its events (server-sent events, resumable from a sequence number), get and list runs, cancel, suspend and resume, answer a question, list and decide approvals, read an approval request, read files of a run, read tenant settings |
| Authentication and tenancy | The host's authentication is used; the package adds none. The tenant comes from `ITenantResolver` on the request, and an endpoint filter refuses a request with no tenant |
| Authorisation | Every endpoint calls the same gate as the library's interfaces. A refusal is problem details with `code`, `retryable` and the trace identifier |
| Prism AI Workflow's interface | `MapWorkflowApi` is mapped behind the same filter, with a route allow-list, so that Prism AI Workflow's own interface never serves across tenants (ADR-025) |
| Limits | Request size limits, a limit on concurrent streams per caller, and idempotency keys on start |
| The interface description | An OpenAPI document generated at build and committed, compared by a gate |

**Tests** — `tests/Prism.Agents.Server.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ServerEndpointsTests` | Component | each endpoint's success shape · each error as problem details with its code · the event stream resumes from a sequence number · start with an idempotency key · the OpenAPI document matches the committed one |
| `ServerTenantFilterTests` | Component | a request with no tenant is refused on every route · no route returns another tenant's run, approval or file · the mapped workflow routes pass the same filter, and a route outside the allow-list is not found |
| `AuthorizationMatrixTests` | Component | adds a row for each endpoint (adds to WP-3.6) |

**Coverage:** adapter thresholds · **Verify:** `test-component`, `api-baseline`

**Done when:** exit criterion 4 holds; a host exposes the runtime over HTTP with one call and keeps its own authentication.

*Note 2026-12-24 (WP-8.4):* the routes are `MapPrismAgents(prefix)` and, for the Prism AI Workflow host, `MapPrismAgentsWorkflowApi(prefix)`; `AddPrismAgentsServer()` adds the health checks that `/health/live` and `/health/ready` serve. The permission of a start goes through `IPermissionGate`, the library's gate made public in the abstractions; the files of a run through `IRunControl.OpenFileAsync` (a row of the matrix, design 04, section 11); the queue of approvals through the core's `IApprovalQueue`; the admin routes through `ITenantAdministration` and `IRunReader.ListAcrossTenantsAsync`. Five codes join the catalogue (`request.invalid`, `request.too_large`, `request.stream_limit`, `file.not_found`, `host.not_supported`). The OpenAPI document is generated by `ServerEndpointsTests` and committed (`products/Prism-Agents/docs/reference/server-openapi.json`), as Prism Gateway's is. The routes are a table of the authorisation matrix, which the server's `AuthorizationMatrixTests` reads; `WorkflowApiFilterTests` holds the cases of Prism AI Workflow's routes. The hand-offs of WP-2.7 and WP-3.10 are built here: `prism-agents-mcp` and `prism-agents-tenant-deletions` (design 11, section 7). The plan names no runnable host or image, and none is built (STATUS, section 4).

---

### WP-8.5 — The command-line tool: the rest

**Requirements:** DX-5, SBX-3, STA-16; design 11 §10 · **Depends on:** WP-3.11 · **Size:** M

**Code** — `src/Prism.Agents.Cli`

| Command | Responsibility |
|---|---|
| `prism-agents trace <run>` | Prints a run's steps, tool calls, approvals and end reason from the stores; with `--step`, the reconstruction of WP-8.3. Content only with the permission and an explicit flag |
| `prism-agents sandbox probe` | Runs each configured provider's isolation probe and prints the level it gives on this machine (SBX-3) |
| `prism-agents agents list` | Lists the agent versions the stores have seen, with their hashes and the number of runs in flight on each (STA-16) |
| `prism-agents eval` | Runs an evaluation set with `--fail-under`, through the harness of WP-8.7 |
| `prism-agents tenants` | Create, suspend, resume, request deletion, export: the operations of WP-3.10, each audited with the operator's identity |

**Tests** — `tests/Prism.Agents.Cli.Tests`, `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `CliTests` | Component, Integration | each command's output as text and JSON · `trace` hides content without the flag · `sandbox probe` reports each provider · `agents list` shows versions with runs in flight · exit codes (adds to WP-3.11) |
| `IsolationLevelProbeTests` | Integration | the tool reports the level the provider's own probe returns (adds to WP-6.1) |

**Coverage:** adapter thresholds · **Verify:** `test-component`, `test-integration`

**Done when:** an operator can inspect a run, check the sandbox of a machine and manage a tenant from a terminal.

*Revised 2026-12-24 (WP-8.5; STATUS.md, section 4):* the tool runs a host's composition: `IPrismAgentsComposition` (the core), one public type of the host's assembly that the host calls after `AddPrismAgents`, which `--host <assembly>` (or `PRISM_AGENTS_HOST`, with `--host-type` where there are several) loads beside the tool's own assemblies, on a container the tool never starts; configuration from `--config` and the environment, `--connection` for the stores. `content rekey` (with the host's key provider, resumable with `--cursor`), `sandbox probe`, `trace` and `tenants` use it. `trace` reads the timeline from the stores and content only with `--content` and an `--operator` whom the host's authoriser grants `runs.read_content`, through `IRunReader`; `--step --content` prints WP-8.3's `ReconstructStepAsync`. `agents list [--in-flight]` and `runs versions` (design 11's name) read across tenants under the owner role (`PostgreSqlAgentVersionReport`). `eval` says it is not available until WP-8.7. The cases of `CliTests` are in `CliOperationsTests`, `CliTenantsTests`, `CompositionLoaderTests` and `CliHostCompositionTests`; `IsolationLevelProbeTests` is component, on the fake provider.

---

### WP-8.6 — Record and replay, and the rest of the testing package

**Requirements:** EVL-2, EVL-5; design 13 §4 · **Depends on:** WP-0.7, WP-2.3 · **Size:** M

**Code** — `src/Prism.Agents.Testing`

| Type | Responsibility |
|---|---|
| `Cassette`, `RecordingChatClient`, `ReplayChatClient` | Recording and replaying model calls. The cassette format and the two clients are Prism Gateway's testing package; this package wires them into `AgentTestHost` behind the test model gateway, and keys a cassette by agent version, so that a changed prompt is seen as a miss and not silently replayed |
| `RecordingToolSet`, `ReplayToolSet` | Records the results of real tools for a run and replays them, matched by tool name and arguments |
| Cassette hygiene | A recorded cassette passes the redactor before it is written. A known secret pattern in a cassette fails the recording |
| `AgentTestHost` additions | `WithCassette`, `WithApprover`, `WithPostgreSql` (a container, for integration tests of a host's agents), `Advance` for the clock, assertions on events, tool calls and the end reason |

**Tests** — `tests/Prism.Agents.Testing.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `CassetteTests` | Component | a recorded run replays with the same events · a changed request is a miss with a readable difference · a changed agent version is a miss · a secret pattern stops the recording |
| `ReplayToolSetTests` | Component | recorded tool results replay by name and arguments · an unrecorded call fails the test with the call |
| `TestDoublesTests` | Unit | the additions to the host (adds to WP-0.7) |

**Coverage:** adapter thresholds · **Verify:** `test-unit`, `test-component`

**Done when:** exit criterion 6 holds; a team can record once against a real model and run its agent tests offline afterwards.

*Revised 2026-12-24 (WP-8.6; STATUS.md, section 4):* the cassette is `AgentCassette`: one Prism Gateway `Cassette` for each agent version, keyed `name@configHash`, with the tool calls and the tools' declarations, in a versioned file. `WithCassette(cassette or path, CassetteMode)` puts the gateway's recording or replay client behind the test host's model gateway; replaying declares the cassette's models (a connection of their own for one that is not scripted), so an agent recorded against a real provider runs offline unchanged. A miss and a recording stopped on a secret reach the run as a model's failure; `RunAsync` and `VerifyReplay` fail the test with every miss, a tool's included (a tool's failure is a result the model reads). A streamed answer is checked whole for secrets; a tool's result passes the redactor for persistence. `WithPostgreSql` takes a server or starts a container; the testing package references the PostgreSQL stores and `Testcontainers.PostgreSql` (plan 00, section 3.1). `RunAsync` returns `AgentTestRun`, with `ShouldHaveEndedWith`, `ShouldHaveCalled`, `ShouldNotHaveCalled` and `ShouldHaveEmitted`.

---

### WP-8.7 — The evaluation harness

**Requirements:** EVL-3, EVL-4; design 13 §7 · **Depends on:** WP-8.6 · **Size:** L

**Code** — `src/Prism.Agents.Evaluation` (`Prism.Agents.Evaluation`)

| Type | Responsibility |
|---|---|
| `EvaluationSet`, `EvaluationCase` | A set of cases as files: input, optional session history, expectations, tags |
| `IEvaluator` | Scores one aspect of a run. Built in: the end reason, the tools called and their order, structured output against a schema, text by exact, contains and pattern matching, citations resolve, cost and steps within bounds. A model-graded evaluator is supported as an extension that names its judging model through Prism Gateway |
| `EvaluationRunner` | Runs a set against an agent, live or from cassettes, with bounded concurrency, and gathers scores, usage and cost per case |
| `EvaluationReport` | Results as JSON and Markdown: per case, per evaluator and in aggregate |
| `EvaluationBaseline` | Compares a report with a committed baseline and fails on a regression beyond a tolerance (EVL-4) |

**Tests** — `tests/Prism.Agents.Evaluation.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `EvaluationHarnessTests` | Component | a set runs and each built-in evaluator scores as expected · a failing case is reported with what differed · the run is deterministic from cassettes · concurrency is bounded · the report formats are stable (snapshot) |
| `EvaluationBaselineTests` | Component | no change passes · a regression beyond tolerance fails and names the cases · an improvement passes and can update the baseline |

**Coverage:** adapter thresholds · **Verify:** `test-component`

**Done when:** a pipeline can run `prism-agents eval --fail-under` on an agent and fail a pull request that makes it worse.

*Revised 2026-12-24 (WP-8.7; STATUS.md, section 4):* built on `Microsoft.Extensions.AI.Evaluation` 11.1.0 (with `.Quality` and `.Reporting`), whose `IEvaluator` is the only evaluator interface. `EvaluationRunner.For(AgentTestHost)` runs a set offline (scripted or from a cassette) and `ForServices(IServiceProvider)` live; each case is an ordinary run through `IAgentRunner`, given to the evaluators as an `AgentRunContext`; `WithConcurrency`, `WithCaseTimeout`, `WithCaller`, `WithJudge(model)` (through Prism Gateway, feature `evaluation`). `EvaluationSet.LoadAsync` reads a `.json` set or array of cases, a `.jsonl` file or a folder; a misspelt key is an error. The built-in evaluators (`EndReasonEvaluator`, `ToolCallsEvaluator`, `OutputSchemaEvaluator` with the runtime's `JsonSchemaCheck`, `OutputTextEvaluator`, `CitationsEvaluator`, `BudgetEvaluator`) score only what a case expects; a case that expects nothing is expected to complete. A metric passes unless its interpretation fails it, a boolean is false or the evaluator reported an error; a case scores the share of its metrics that passed, a set the mean. `EvaluationReport` writes JSON and Markdown (snapshot-tested) and the library's `ScenarioRunResult`s to an `IEvaluationResultStore`. `EvaluationBaseline.Compare(report, tolerance)` fails when the set's score falls more than the tolerance or a case is missing, and names the cases that got worse. `prism-agents eval` runs the host's composition live, or replays its models from `--cassette` on the test host (`AgentTestHost.Builder.WithComposition`); `--fail-under` and `--baseline`/`--tolerance`/`--update-baseline` set the exit code. The tests are `EvaluationHarnessTests` (10), `EvaluationBaselineTests` (5), `EvaluationSetTests` (unit) and `CliEvalTests` (4).

---

### WP-8.8 — Declarative agents

**Requirements:** EXT-4; design 04 §2.3 · **Depends on:** WP-1.1 · **Size:** M

**Code** — `src/Prism.Agents.Declarative` (`Prism.Agents.Declarative`)

| Type | Responsibility |
|---|---|
| `ConfigurationAgentDefinitionSource` | An `IAgentDefinitionSource` that reads definitions from `Prism:Agents:Agents:<name>`: instructions, model, parameters, limits, approval rules, and tools by the names they were registered under in code |
| Binding rules | Configuration can name a tool, a guardrail or a context provider that code registered. It cannot define code. An unknown name fails start-up |
| Validation | A declared definition passes the same validator as a built one, with errors that name the configuration key |
| Reload | A changed definition yields a new version by its hash, and runs in flight keep theirs |

**Tests** — `tests/Prism.Agents.Declarative.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `DeclarativeAgentTests` | Component | a definition in configuration equals the same definition built in code, by hash · an unknown tool name fails start-up with the key · every validation error names its key · a reload creates a new version and leaves runs in flight alone |

**Coverage:** adapter thresholds · **Verify:** `test-component`

**Done when:** an operator can change an agent's instructions or limits in configuration, and the change is a new, traceable version.

*Revised 2026-12-23 (WP-8.8; STATUS.md, section 4):* Agent Framework's declarative package is a release candidate at 1.29 (`Microsoft.Agents.AI.Declarative` 1.29.0-rc1), so this package reads the whole definition from configuration and stays stable (PLT-4; design 04, section 2.3). It references the core, for `AgentBuilder`, and registers with `AddDeclarativeAgents`; code registers what configuration may name with `AddNamedTool` and `AddNamedContextProvider`, and a tool of an `IToolProvider` in the container can be named too. Every declared agent is found through the catalogue when the host starts (`DeclarativeAgentsStartupCheck`), so the deployment's ceiling and Prism Gateway's catalogue are checked as for any source. Guardrails are not named, since they do not exist yet (WP-2.8). A run in flight keeps its version in the process that started it; after a restart a changed configuration no longer answers for it.

---

### WP-8.9 — Samples and the quick start

**Requirements:** DX-1, DX-3; design 01 §6 · **Depends on:** WP-4.7, WP-5.6, WP-6.8 · **Size:** M

**Code** — `samples/`, `tests/Prism.Agents.SampleTests`

| Sample | Shows |
|---|---|
| `QuickStart` | An agent with one tool in a console program: under thirty lines, in memory, one model from Prism Gateway |
| `DurableApprovals` | The Prism AI Workflow host on PostgreSQL, a tool that needs approval, a second process that decides |
| `KnowledgeAgent` | The Prism-RAG connection: retrieval as the user, sources and citations |
| `CodeInterpreter` | The code tool on the container provider, with a file in and a chart out |
| `MultiAgent` | Delegation, handoff and a sequential workflow under one budget |
| `ThirdPartyProvider` | A model provider registered with Prism Gateway by a third party, used with no change to the agent |

Each sample has a README with what it needs and how to run it, and runs with the scripted model by default, so that it needs no key to try.

*Revised 2026-12-24 (WP-8.9):* three samples more: `Approvals` (approvals on the in-process host), `Server` (the server package, with a self-test on the in-process test server) and `Evaluation` (an evaluation set and a baseline). A sample whose real mode needs a container engine or PostgreSQL (`CodeInterpreter --container`, `DurableApprovals` in two processes) runs a stand-in or the in-memory stores by default, and its real mode in the Integration tier of `tests/Prism.Agents.SampleTests` (`test-samples -Integration`) (STATUS.md, section 4).

**Tests** — `tests/Prism.Agents.SampleTests`

| Test class | Tier | Cases |
|---|---|---|
| `QuickStartSampleTests` | Samples | the quick start builds and runs with the scripted model · the code in the documentation's quick start is the code of the sample, compared by the documentation build · a new developer's steps are counted and stay within the number that DX-3 allows |
| `SampleTests` | Samples | each sample builds · each runs to its expected end with the scripted model, with containers where it needs them |
| `ThirdPartyProviderSampleTests` | Samples | the sample of WP-1.4, now complete |
| `EmbeddedRuntimeTests` | Samples | the quick start starts no service and opens no port (adds to WP-1.3) |

**Coverage:** n/a · **Verify:** `test-samples`

**Done when:** exit criterion 5 holds; every sample is run by the pipeline on every pull request.

---

### WP-8.10 — Documentation

**Requirements:** DX-2, NFR-MNT-2; design 11 §15 · **Depends on:** all of the above · **Size:** L

**Code** — `docs/` in the folder `products/Prism-Agents`, and XML documentation in `src/`

| Item | Content |
|---|---|
| Getting started | Installation, the quick start, the concepts on one page |
| Guides | Defining agents; tools and MCP; guardrails and hooks; approvals and questions; sessions and context; knowledge with Prism-RAG; code execution; multi-agent work; testing and evaluation |
| Operations | Deployment shapes, configuration reference (generated from the option classes), the database and migrations, upgrade and rolling upgrade, backup and restore, telemetry reference (generated from the instrument list), the security model, tenant administration, the runbook for each alert |
| Reference | The public API from XML documentation; the error catalogue (generated); the permissions; the audit actions; the sandbox protocol; the conformance suites and how to run them for an adapter |
| For adapter authors | One page for each extension point: the contract, the suite, a worked example |
| The documentation build | Every code block marked as compiled is compiled against the current packages; links are checked; generated pages are regenerated and compared (the gate of NFR-MNT-2) |

Every public type and member has XML documentation: the build treats a missing comment as an error in the packable projects.

**Tests** — the documentation build

| Check | Tier | Cases |
|---|---|---|
| The documentation build | Gate | compiled samples compile · no broken link · generated references are current · every option, error code, permission, audit action and instrument is documented |
| Review | Review | a reader who was not on the project follows the getting-started guide and each operations procedure on a clean machine, and the record of that review is kept (DX-2) |

**Coverage:** n/a · **Verify:** `verify`, the documentation build

**Done when:** the review record exists with no open finding of the highest severity; the documentation build is a required gate of the pipeline.

---

### WP-8.11 — The operator console

*Added 2026-12-24 at the owner's request (STATUS.md, section 4).*

**Requirements:** DX-6; design 11 §9.1, §9; design 08 §4.2 · **Depends on:** WP-8.4 · **Size:** M

**Code** — `src/Prism.Agents.WebUI.Operator` (React and TypeScript, Vite; no .NET project), and in `src/Prism.Agents.Server`

| Item | Responsibility |
|---|---|
| The console | Built as Prism Gateway's console is (`products/Prism-Gateway/src/Prism.Gateway.WebUI`): the same stack and pinned versions, `react` and `react-dom` its only runtime dependencies, the scripts `dev`, `build`, `typecheck`, `test`, `typegen`, `typegen:check`, `licences`, `licences:check`, and its `THIRD-PARTY-NOTICES.txt` |
| Approvals | The queue, or the waiting runs on a host with none; a request in full with its terms, quorum, expiry and arguments where the caller may read content; approve, reject with a reason, edit (checked) and approve |
| Questions | The waiting questions, shown as the agent's words; the answer checked against the question's schema before it is sent |
| Runs | Lists (the caller's tenant; every tenant for an operator); the record; the live event stream with `Last-Event-ID` resume; the result; the files; cancel, suspend, resume |
| Tenants | The caller's tenant's settings (with the version conflict), approval policy and quotas (the R-3 ceiling); the operator's tenants: list, create, suspend, resume, request and withdraw deletion, operations, export |
| Server routes | `GET /runs/{runId}/pending` and `GET /runs/{runId}/files`, with their rows of the authorisation matrix; the OpenAPI document regenerated |
| Serving | `MapPrismAgentsOperatorConsole(root, apiPrefix, path)`: the built files under the path, the routes' prefix written into the index, a deep-link fallback, the content security policy; `samples/Server` serves it with a development cookie sign-in |
| Build | `build.ps1 webui`, `webui-test`, `webui-typegen-check`, `webui-licences`; the pipeline job `operator-console` |

**Tests**

| Test | Tier | Cases |
|---|---|---|
| `OperatorConsoleTests` | Component | the index with the prefix written, the files, a deep link, the security headers · a missing asset is a 404 · the path without its slash redirects, another path may be given · a folder with no console, or an index that is not the console's, is refused · the prefix is written HTML-encoded |
| `OperatorConsoleRoutesTests` | Component | an approval's terms without its arguments · a question with its schema, and nothing once the run has ended · the files of one run only · no run of another tenant is found |
| `AuthorizationMatrixTests` (server) | Component | the two new rows (adds to WP-8.4) |
| The console's suite (`npm test`) | Pipeline | each page and flow against a fake host typed from the server's records and the OpenAPI document's bodies: signing in with a token or the host's sign-in, a 401, refusals; the queue and its fallback; an approval, an edit, a rejection; answering a question with and without a schema; watching a stream that resumes; cancel, suspend, resume; runs across tenants; tenant create, suspend, delete and withdraw, export; settings conflict, the R-3 ceiling, the approval policy · the typed client matches the committed OpenAPI document · the schema checker, the stream reader, the router |

**Coverage:** the server package's thresholds · **Verify:** `build.ps1 webui`, `test-component`, `api-baseline`

**Done when:** an operator decides an approval, answers a question, watches a run and manages a tenant from the console, served by a host with one call, under the host's own authentication; the console's suite and its typed client's check against the committed OpenAPI document pass in the pipeline.

### WP-8.12 — The reference host and its deployment

*Added 2026-12-24 at the owner's request: "create the Docker Compose and deploy scripts in Prism-Agents/deploy" (STATUS.md, section 4).*

**Requirements:** STO-3, STO-6, DX-6, NFR-SEC-1; design 11 §11.1, §9, §10 · **Depends on:** WP-8.4, WP-8.5, WP-8.8, WP-8.11, WP-4.12 · **Size:** M

**Code** — `hosts/Prism.Agents.Host` (not a package), `images/host`, `deploy/`, and in `build.ps1` and `build/scripts/Images.psm1`

| Item | Responsibility |
|---|---|
| The host | `PrismAgentsHostComposition` (`IPrismAgentsComposition`): Prism Gateway in process with providers from configuration; the PostgreSQL stores (runtime and management roles); the Prism AI Workflow run host on PostgreSQL, its schema migrated by `prism-agents migrate`; the example tools by name and the declarative agents; the remote sandbox provider when configured; the tenant from `prism_tenant`, the permissions from `prism_permission` (`ClaimsPermissionAuthorizer`). The program: JWT bearer authentication, `MapPrismAgents`, `MapPrismAgentsOperatorConsole`, the health routes, OpenTelemetry with no exporter unless configured, the `probe` verb; the offline model, refused outside `Development` |
| The image | `images/host/Dockerfile`: the host, the tool and the console, every base pinned by digest, the chiseled runtime base; `build.ps1 host-image` (reproducible, started hardened, `/health/live` and `/console/` answered, `image.lock.json`) and `host-image-scan`; left out of `release-images` |
| The deployment | `deploy/`: `compose.yaml` (PostgreSQL 17 over verified TLS, the one-shot `migrate`, the host, the executor and a collector in profiles), `auth-local.yaml`, `auth-oidc.yaml`, `.env.example`, `secrets.env.example`, `config/appsettings.Production.json` with one example agent, `postgres/` (TLS start, `pg_hba.conf`, the roles), `deploy.ps1`, `publish-image.ps1`, `smoke-test.ps1`, the README |
| The pipeline | The job `deployment`: builds the image, brings the stack up with the offline model, runs `smoke-test.ps1`, takes it down; pushes nothing |

**Tests**

| Test | Tier | Cases |
|---|---|---|
| `smoke-test.ps1` | Deployment | a call without a token is refused · a run of the example agent waits for approval, its pending request and the queue name the rule's approvers · another tenant's token finds no run · an operator approves over the API and the run completes with the tool's result · the console answers with its content security policy · both health routes answer |
| `Images.Tests.ps1` | Gate | the host's image is built like the executor's and left out of a release's images |
| `AgentBuildValidationTests` | Unit | a multi-tenant host checks its agents against Prism Gateway's catalogue for the default tenant, never the reserved `$system` (found by this work package) |

**Verify:** `build.ps1 host-image`, `deploy/smoke-test.ps1` on a stack brought up by `deploy.ps1`

**Done when:** `deploy.ps1 init` and `up` bring the stack up on one machine with both schemas migrated by a login that is not a superuser; a token from `deploy.ps1 token` starts a run of the example agent over the HTTP API, an operator approves its tool call through the API or the console, and the run completes; `down -Volumes -Force` removes everything the stack created.
