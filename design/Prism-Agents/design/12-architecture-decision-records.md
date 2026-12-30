# 12 — Architecture Decision Records

Each record gives the context, the decision, the alternatives weighed and the consequences. A decision changes only through a new record that supersedes it.

Status is one of two. **Accepted** records a decision that the owner has taken: the record says which decision of the requirements (D1 to D13) or of the suite architecture it restates, and adds how this design applies it. **Proposed** records a position that this design takes and that the owner has not yet confirmed. The design documents are written as if every proposed record stands, so that each can be reviewed as a whole and not as a list of options.

| ADR | Title | Status |
|---|---|---|
| [001](#adr-001--middleware-around-the-frameworks-loop-not-a-second-engine) | Middleware around the framework's loop, not a second engine | Accepted (D1) |
| [002](#adr-002--version-10-is-extracted-from-prism-rags-runtime) | Version 1.0 is extracted from Prism-RAG's runtime | Accepted (D12) |
| [003](#adr-003--package-namespace-and-schema-names) | Package, namespace and schema names | Proposed |
| [004](#adr-004--one-step-per-segment-with-a-journal-beneath-the-loop) | One step per segment, with a journal beneath the loop | Proposed |
| [005](#adr-005--the-run-host-is-a-port-with-two-hosts) | The run host is a port, with two hosts | Accepted (D11) |
| [006](#adr-006--tool-call-approvals-are-raised-from-inside-the-step) | Tool-call approvals are raised from inside the step | Proposed, pending the probe |
| [007](#adr-007--one-tool-pipeline-for-every-origin-of-a-call) | One tool pipeline for every origin of a call | Proposed |
| [008](#adr-008--the-postgresql-driver-directly-with-sql-migrations) | The PostgreSQL driver directly, with SQL migrations | Proposed |
| [009](#adr-009--tenant-isolation-in-layers-with-row-level-security) | Tenant isolation in layers, with row-level security | Proposed (open question 3) |
| [010](#adr-010--one-audit-trail-chained-per-tenant) | One audit trail, chained per tenant | Proposed |
| [011](#adr-011--the-sandbox-is-a-provider-port-with-two-providers) | The sandbox is a provider port with two providers | Accepted (D6) |
| [012](#adr-012--prism-agents-owns-the-remote-sandbox-protocol) | Prism-Agents owns the remote sandbox protocol | Proposed (open question 1) |
| [013](#adr-013--files-are-stored-in-postgresql-by-default) | Files are stored in PostgreSQL by default | Proposed |
| [014](#adr-014--a-failure-is-retried-at-one-level) | A failure is retried at one level | Proposed |
| [015](#adr-015--handoff-is-a-tool-call-that-changes-the-active-agent) | Handoff is a tool call that changes the active agent | Proposed |
| [016](#adr-016--operations-throw-a-run-that-ends-returns-a-result) | Operations throw; a run that ends returns a result | Proposed |
| [017](#adr-017--pending-tool-arguments-are-kept-exact-until-the-call-has-run) | Pending tool arguments are kept exact until the call has run | Proposed |
| [018](#adr-018--the-run-host-is-the-authority-for-status-the-run-record-is-a-projection) | The run host is the authority for status; the run record is a projection | Proposed |
| [019](#adr-019--prism-rag-is-reached-over-rest-by-default-and-over-mcp-by-choice) | Prism-RAG is reached over REST by default, and over MCP by choice | Proposed (within D8) |
| [020](#adr-020--permissive-licences-enforced-by-the-build) | Permissive licences, enforced by the build | Accepted (D4) |
| [021](#adr-021--stable-framework-surface-only-guarded-by-a-probe) | Stable framework surface only, guarded by a probe | Accepted (D9), with a proposed exception |
| [022](#adr-022--an-agents-version-defaults-to-a-hash-of-its-definition) | An agent's version defaults to a hash of its definition | Proposed |
| [023](#adr-023--the-time-limit-counts-active-time) | The time limit counts active time | Proposed |
| [024](#adr-024--sandboxed-code-cannot-call-host-tools-in-version-10) | Sandboxed code cannot call host tools in version 1.0 | Proposed |
| [025](#adr-025--the-server-package-maps-prism-ai-workflows-interface) | The server package maps Prism AI Workflow's interface | Accepted (suite plan, AG-4) |

---

## ADR-001 — Middleware around the framework's loop, not a second engine

**Context.** Microsoft Agent Framework supplies the agent loop, the model and tool interfaces, workflows and telemetry, and releases a minor version about every ten days. Decision D1 says that Prism-Agents builds on it and does not duplicate it. A production service still needs things the framework leaves to its user: limits, policy, tenancy, a durable record, audit.

**Decision.** Prism-Agents adds its behaviour only through the framework's public extension points. A model is an `IChatClient` behind a chain of decorators, a tool is an `AIFunction` invoked through the function-invoking client's `FunctionInvoker`, context comes from `AIContextProvider`, history from `ChatHistoryProvider`, and an agent built here is an `AIAgent`. The inner agent is a `ChatClientAgent` given a finished chat-client chain with `UseProvidedChatClientAsIs`. No package declares an interface that stands in for a framework one, and an architecture test enforces it ([01](01-solution-structure-and-conventions.md), section 3; [04](04-agent-runtime.md), sections 3 and 5.2).

**Alternatives.** *An own loop over `IChatClient`*: full control of ordering and checkpoints, but a second engine to keep in step with the framework, and an agent that the framework's workflows and hosting would not accept. *A fork or internal access*: every framework release becomes a merge. *The framework's own middleware only at agent level*: too coarse, since a budget, a retry and a tool policy each act on one model call or one tool call.

**Consequences.** An agent works wherever the framework accepts one (PLT-1). The design depends on behaviours of the framework's loop, which were run at the pinned versions and which the probe repeats on every build ([04](04-agent-runtime.md), section 12). Where the framework has no extension point, the feature waits for one.

## ADR-002 — Version 1.0 is extracted from Prism-RAG's runtime

**Context.** Prism-RAG has an agent runtime that passes its checks: a model gateway, provider plugins, tool governance, an MCP client, a sandbox with two providers and an executor, a hash-chained audit log, and the test doubles and conformance kits for them. Decision D12 says that Prism-Agents starts from that code, after Prism-RAG 1.0 has shipped. The requirements expect that most of what Prism-Agents adds exists there.

**Decision.** Move what exists, behind seven named replacements for Prism-RAG's own types, and prove each moved part with the kit it passed before the kit grows. Rewrite six parts, each with its reason recorded: retry of a model call, the model resolver, the run service and built-in host, sandbox selection, the sandbox executor, and persistence. Build new what Prism-RAG does not have ([01](01-solution-structure-and-conventions.md), section 11).

**Alternatives.** *Write version 1.0 fresh*: a second implementation of code that works. *Share Prism-RAG's assemblies*: the dependency would point up, from the agent layer to the knowledge layer. *Extract before Prism-RAG 1.0*: puts a release with 112 work packages in review at risk.

**Consequences.** The code was read type by type for this design, and about half of what Prism-Agents needs exists: the step journal, the run-host contract, cost, guardrails, risk classes, sandbox sessions and isolation levels, tenancy as a library concept, and the stores are new. The estimate behind D12 should be read with that in mind. The spike of the simplification plan confirms the reading by compiling the gateway in an empty solution.

*Revised 2026-12-30 (decision D12, as revised):* the condition "after Prism-RAG 1.0 has shipped" no longer applies. Before anything was released, the owner decided that Prism-RAG is the suite's context layer, so no Prism-RAG 1.0 is released as the platform this record describes, and the release that the alternative *Extract before Prism-RAG 1.0* would have put at risk is not made. The extraction ran against Prism-RAG's code at commit `dfcd05ab`, by the owner's decision of 2026-12-23 (the [extraction record](../implementation/extraction-record.md)). That code's `src` and `tests` trees are kept unchanged under the tag `prism-rag-platform-fixed-point`. Prism-RAG itself no longer holds the model gateway, the agent runtime, the sandbox or the hash-chained audit log (its work packages C2.3, C3.3, C3.5 and C3.6).

## ADR-003 — Package, namespace and schema names

**Context.** Prism AI Workflow publishes packages as `PrismAI.Workflow.*` with namespaces `Prism.Workflows.*`. Prism-RAG's client is `PrismAI.RAG.Client`. The suite contract fixes the service name `prism-agents`, metric names under `prism.agents.` and configuration keys under `Prism:Agents:` (decision D13). The requirements name no package.

**Decision.** Packages are `PrismAI.Agents.*`. Assemblies and namespaces are `Prism.Agents.*`. No namespace has a segment named `Workflow`; the Prism AI Workflow host is `Prism.Agents.PrismWorkflow`. The database schema is `prism_agents`, with the roles `prism_agents_owner` and `prism_agents_app`. The telemetry source and meter are `Prism.Agents`. The tool is `prism-agents` ([01](01-solution-structure-and-conventions.md), section 1).

**Alternatives.** *`OssBrewers.Prism.Agents`*: the prefix that Prism Flowline used and that Prism AI Workflow has left. *`Prism.Agents.Workflow` for the host package*: inside such a namespace the framework's `Workflow` type cannot be written unqualified, which is the reason Prism AI Workflow gives for its own plural.

**Consequences.** The three products are found under one prefix. A rename after the first release is a breaking change, so the names need the owner's confirmation before any package is published.

## ADR-004 — One step per segment, with a journal beneath the loop

**Context.** A durable host needs an edge at which to checkpoint, park, yield at shutdown and suspend. The framework's loop runs from the first model call to the final answer in one call, and a host that resumes from a checkpoint runs work again. The requirements ask that a recorded model response is not requested again (STA-13), that a recorded tool result is not produced again (STA-14), and that execution is at least once with stable call identifiers (STA-4).

**Decision.** The framework's loop is run one step at a time. A step is one model call and the tool calls its response requests, and one call of `RunAsync` on the inner agent. The loop is ended after the calls of one response with `FunctionInvocationContext.Terminate`. Behind that stands a second barrier: the journal client passes one request to the model in each segment and answers any further one itself, so a step ends even where nothing set `Terminate`. The journal sits beneath the function-invoking client: it records the response before any tool runs, each call's verdict and result, and commits the step in one transaction that is conditional on the run's next step. A step that runs again reads the journal and repeats nothing it recorded ([04](04-agent-runtime.md), section 5; [02](02-domain-and-data-design.md), section 6).

**Alternatives.** *Checkpoint the framework's session after each call*: the session does not know which tool calls have run. *An own loop* (ADR-001). *One workflow node per tool call*: the graph would change shape with every response. *Record the whole run and deduplicate at the tool*: leaves the model call, the expensive part, repeated.

**Consequences.** The same code runs in process and on Prism AI Workflow. A step with one tool call costs five database round trips ([02](02-domain-and-data-design.md), section 12). A tool that changes state runs again if the process stops while it runs, with the same call id, so such a tool should accept the id as an idempotency key; the documentation says so. The behaviours this rests on were run against `Microsoft.Extensions.AI` 11.0.1 and Agent Framework 1.28.0, in serial, concurrent and streaming invocation, and held. The runs also showed that `Terminate` alone is not enough: a response that ends with a call to a tool the agent lacks sets nothing, and the client then asks the model again. That is why the second barrier exists ([04](04-agent-runtime.md), sections 5.6 and 12). The probe repeats the runs on every build.

## ADR-005 — The run host is a port, with two hosts

**Context.** Decision D11: durable runs are hosted on Prism AI Workflow, behind a run-host port, and Prism-Agents builds no durable run host. A developer must also be able to run an agent with no service but a model provider (DX-1).

**Decision.** `IRunHost` keeps a run alive, and `IRunStepper` advances it by one step. The host knows nothing of models or tools, and the stepper knows nothing of leases or checkpoints. Two hosts ship: an in-process host in the core, without durability, and the Prism AI Workflow host in its own package. Both pass `TCK-RUNHOST` ([08](08-run-hosting-and-human-in-the-loop.md), sections 1 to 3 and 8).

**Alternatives.** *Bind the engine to Prism AI Workflow*: no agent without it, and the core would reference a second product. *A durable host of Prism-Agents' own*: the duplicate that the suite is removing. *The framework's durable-task extension as the host*: it brings a second durable engine and no approval queue.

**Consequences.** Prism AI Workflow's release gates Prism-Agents' durable features: conditions FLW-1 to FLW-8, and eighteen further findings from reading its code ([08](08-run-hosting-and-human-in-the-loop.md), section 5). The in-process host must state plainly what it does not do, and it does: its descriptor is not `Durable`, and the suite asserts that.

## ADR-006 — Tool-call approvals are raised from inside the step

**Context.** Open question 6 asks how a tool-call approval reaches Prism AI Workflow's gates: by a change in Prism AI Workflow, or by running each gated call as a gated node. Its code shows that neither is needed and that the second does not work. A gate sits in front of a node; a gate that a loop revisits passes on the earlier decision, because nothing consumes an approval; and a rejected gate ends the instance. It also shows that a node can raise an approval itself, through the approval coordinator, and that such an approval has assignees, a quorum and an expiry and appears in the same queue.

**Decision.** The turn node raises one approval per call that needs one, under the subject `tool:<name>`, and the run parks on a request port. The approval's view names the call and holds a hash of its arguments, not the arguments: an approver reads the full request from Prism-Agents, so no content enters the run host's stores or its event history. When every approval of the step is decided, an observer answers the request, and the step resumes and reads the decisions as data. A rejection is a tool result, and the run continues. A gate declaration per tool, which no message ever reaches, lets a tenant tighten that tool's policy through Prism AI Workflow's own node configuration ([08](08-run-hosting-and-human-in-the-loop.md), sections 3.3 and 4).

**Alternatives.** *A gated node per tool call*: fails for the reasons above. *An approval store in Prism-Agents*: a second queue, against D11 and HIL-9. *Wait for a first-class approval from inside a node in Prism AI Workflow*: the right end state (finding N12), and not on the critical path.

**Consequences.** No change to Prism AI Workflow is known to be needed for version 1.0. The host compensates for what Prism AI Workflow does not yet do: separation of approver and requester, escalation, a tenant check on a decision, a locked gate keeping its assignees, an approval that a replayed superstep would raise twice, and an instance that a decision reaches in the instant before it parks. That last one stays parked until the host's sweep moves it, which is the one place where the host writes an instance's status itself. Each compensation is marked in the code with its finding and removed when the finding is closed. **This record depends on the probe**: if questions P2, P5, P6 or P15 fail, the shape does not hold and the record is rewritten around a change in Prism AI Workflow.

*Revised 2026-12-23 (WP-0.6):* the probe ran (design 08, section 6), and P2, P5, P6 and P15 passed. Meanwhile Prism AI Workflow's change FL-4 made an approval raised from inside a node first-class — the end state this record named as an alternative (finding N12) — and closed the findings behind most compensations. **The decision now reads:** the turn node raises one approval per call that needs one, under the subject `tool:<name>`, with the request id as its idempotency key and as raised by the node; it raises every approval of the step and then halts once; the run parks on the approvals, with no request port; when the last is settled the turn is delivered its message again and reads the outcomes as data. The view by reference, the rejection as a tool result and the gate declarations per tool are unchanged. **Consequences now:** the request port, the observer that answered it, and the sweep are gone, and so are the compensations for separation of duties, escalation, the tenant check on a decision, the floor of a locked gate, the replayed raise and the gate on the turn: Prism AI Workflow does each of them, and the probe saw it. Three new findings (N19 to N21) have interim measures in the host package and proposals to Prism AI Workflow ([the WP-0.6 record](../implementation/records/wp-0.6-prism-ai-workflow-proposals.md)). The shape depends on Prism AI Workflow's changes being released as they were probed.

## ADR-007 — One tool pipeline for every origin of a call

**Context.** A tool call can come from the model, from code in a sandbox, or from an agent that delegates. Policy, approval, guardrails and audit must apply to each (SEC-2, SEC-7, SBX-9). The framework's function middleware sees only calls that its own loop makes.

**Decision.** There is one pipeline, in two phases. Screening decides the verdict of every call of a response before anything executes, and the verdict is journalled with the response. Execution reads the verdict. `IToolCallPipeline` is the same pipeline for a call that does not come from the model, and a sandbox provider that lets code call a host tool has no other route to one ([06](06-tools-and-guardrails.md), sections 2 and 11).

**Alternatives.** *Checks in each tool*: every tool author must get security right. *The framework's `ApprovalRequiredAIFunction` and approval middleware*: approval only, with no assignees, quorum or expiry, and no place for policy or audit. *A separate, lighter path for code*: the shorter path is the one an attacker takes.

**Consequences.** A decision is made once and survives a restart, so policy is not evaluated a second time with a different answer. The two phases can be days apart. Every denial, execution and refused authorisation is an audit record.

## ADR-008 — The PostgreSQL driver directly, with SQL migrations

**Context.** Prism-RAG persists through an object-relational mapper over a large model. What Prism-Agents stores is narrow: keyed writes of a journal, conditional updates, an append-only audit table, and every statement must run under row-level security with a tenant setting that is local to its transaction.

**Decision.** The PostgreSQL stores use Npgsql directly, with hand-written SQL in one batch per write and the tenant setting as the first statement of the batch. The schema is a set of versioned SQL migration files, applied by the command-line tool under the owner role and never by an application at start-up ([02](02-domain-and-data-design.md), sections 7 and 8).

**Alternatives.** *Entity Framework Core*: what Prism-RAG uses, but it adds a dependency and a model to a package with a dozen statements, and hides the statement order on which the tenant setting depends. *A micro-mapper*: little gained over data readers for this shape. *Migrations at start-up*: the application role would need rights to change the schema.

**Consequences.** This is a rewrite that PLT-11 asks to be justified, and this record is the justification. The round trips of a step are visible and countable. The application role cannot alter a table or edit the audit trail.

## ADR-009 — Tenant isolation in layers, with row-level security

**Context.** Decision D5 makes the framework multi-tenant. The suite contract asks for one database, one schema per product and row-level security on every tenant-owned table. Open question 3 asks whether one set of tables is the default, with a database per tenant as an option.

**Decision.** One set of tables is the default. Isolation has six layers: a tenant is resolved or the run is refused; every store operation takes the tenant, and only one audited scope reads across tenants; each tenant has its own provider clients, connections, sandboxes and cache entries; the stores name the tenant in every transaction, with a setting that is local to it; every tenant-owned table has four row-level policies; and the runtime's database role owns nothing and cannot bypass a policy. One suite, `TCK-TENANCY`, attacks every layer of every adapter, the run host's tables included. A database per tenant is an option, through a connection resolver ([09](09-tenancy-security-and-audit.md), section 4; [02](02-domain-and-data-design.md), section 7).

**Alternatives.** *Filtering in code only*: one missing filter is a breach. *A schema or database per tenant as the default*: migrations and connection pools multiply with tenants. *Only row-level security*: a wrong setting would be the only defence.

**Consequences.** The two session settings, `prism.tenant_id` and `prism.scope`, are proposed for the suite contract so that the three schemas share one policy. Prism AI Workflow's store members take no tenant, so its PostgreSQL stores need an ambient tenant, which the host package sets (FLW-7).

## ADR-010 — One audit trail, chained per tenant

**Context.** The suite gives the audit store to Prism-Agents and asks for one hash-chained trail per deployment, with one export. Prism-RAG's log is one chain for the whole database. A tenant must be able to export and verify its own records (SEC-15), and its records must be removable at the end of retention without breaking another tenant's proof.

**Decision.** One table holds the trail, and each tenant has its own chain within it: a record's hash covers the previous record of the same tenant. A head row per tenant serialises appends. An anchor record carries the chain across a purge. The hash recipe is Prism-RAG's and is published, so an export verifies without the framework. Content is referred to by hash and never copied ([09](09-tenancy-security-and-audit.md), section 8).

**Alternatives.** *One global chain*: appends of every tenant queue behind one lock, and an export for one tenant cannot be verified alone. *A table per tenant*: tables multiply. *An external ledger*: a second mandatory service.

**Consequences.** The moved code changes in one respect, the scope of the chain. Prism AI Workflow and Prism-RAG write into the same trail through its interface. Verification reports the first broken link of a tenant.

## ADR-011 — The sandbox is a provider port with two providers

**Context.** Decision D6 and section 10 of the requirements: code execution ships in version 1.0, behind a provider interface, with a container provider and a remote provider, and policy decides how strong the isolation must be.

**Decision.** As decided. This design adds that a provider reports the isolation level it measured from the runtime, not the one its configuration claims; that a sandbox belongs to one tenant and one session; and that a request needing a control the provider lacks is refused, not weakened ([10](10-sandbox-and-files.md), sections 1 to 8).

**Alternatives.** Section 10 of the requirements weighs eight options and records why these two were chosen.

**Consequences.** One provider and one image serve a laptop and a multi-tenant deployment, and the step between them is configuration. The port grows beyond Prism-RAG's, so the extracted providers are adapted, and `TCK-SANDBOX` grows after they have passed it as it was.

## ADR-012 — Prism-Agents owns the remote sandbox protocol

**Context.** Open question 1. The remote provider speaks the protocol of Prism-RAG's remote sandbox, which carries no isolation level, session or network list. SBX-13 extends it. The simplification plan moves the sandbox, with its executor, to Prism-Agents.

**Decision.** The protocol's definition moves with the sandbox. Prism-Agents publishes it as a versioned document with an OpenAPI description. Version 1.1 adds the missing fields in a way that a 1.0 executor can refuse cleanly. Prism-RAG's executor stays valid at 1.0, and Prism-RAG adopts 1.1 when it takes its sandbox from Prism-Agents ([10](10-sandbox-and-files.md), section 8).

**Alternatives.** *Prism-RAG keeps the definition*: the owner of the sandbox would not own its wire format. *A new protocol*: two executors to operate. *A suite-level document*: a fourth place to version.

**Consequences.** One executor image serves both products. `TCK-EXECUTOR` tests an executor against the published description at both versions. The owner's confirmation is needed, because it commits Prism-RAG to a later change.

*Revised 2026-12-30:* Prism-RAG has no sandbox and no executor any more. Both were deleted in its change into the context layer, which was decided before any release (its work package C3.6), and it takes neither from Prism-Agents. What this record says of Prism-RAG's executor, of Prism-RAG adopting version 1.1, of one executor image serving both products and of committing Prism-RAG to a later change no longer applies. The rest stands: Prism-Agents owns the protocol's definition and its executor.

## ADR-013 — Files are stored in PostgreSQL by default

**Context.** Code execution needs files in and out (section 7.13 of the requirements). PostgreSQL is the only service that a durable deployment may need (STO-3), and one backup must restore everything (NFR-REL-4).

**Decision.** The default file store keeps a file as chunks in PostgreSQL, streamed in both directions, with a SHA-256 that is verified on read, and limits on the size of a file and of the files of one run, which a tenant's settings can lower. Object storage is a separate package behind the same interface and the same conformance suite ([10](10-sandbox-and-files.md), section 15; [02](02-domain-and-data-design.md), section 4.8).

**Alternatives.** *Object storage as the default*: a second mandatory service. *Large objects*: they sit outside row-level security. *The local file system*: not shared between instances and not in the backup.

**Consequences.** Simple to operate and consistent with a backup. Large files load the database, which the limits bound and the object-storage package relieves.

## ADR-014 — A failure is retried at one level

**Context.** STA-15 asks that a failure is retried at one level only. Without a rule, a model call can be retried by the vendor's SDK, by an HTTP handler, by the gateway and by the run host, which multiplies attempts and delay. Prism-RAG retries in an HTTP resilience handler.

**Decision.** A model call is retried by the gateway's chat-client decorator and nowhere else: each provider package switches its SDK's retries off. A tool call is retried by the tool pipeline and nowhere else: a read-only tool by default, a tool that changes state only when its author says so. The run host repeats a step only after a failure of its own, such as a store it cannot reach or a lost process, and never a step that ended the run ([05](05-model-gateway.md), section 5.2; [06](06-tools-and-guardrails.md), section 4.2; [08](08-run-hosting-and-human-in-the-loop.md), section 3.7).

**Alternatives.** *Keep the HTTP handler*: the core would depend on an HTTP stack, a third party's provider need not have one, and a retry there cannot see the run's cancellation, time or budget. *Retries at the host only*: a transient provider error would repeat the whole step.

**Consequences.** The number of attempts and the longest wait are known and bounded. A third party's provider gets the same policy. This is one of the six recorded rewrites.

## ADR-015 — Handoff is a tool call that changes the active agent

**Context.** ORC-1 asks for handoff, in which one agent passes a conversation to another, and ORC-4 to ORC-6 ask for limits, depth and attribution across every agent involved. The framework has a handoff workflow builder, which is a workflow of its own.

**Decision.** A handoff is a generated tool, `handoff_to_<agent>`. Calling it changes the session's active agent at the step boundary, in the same run, under the same limits, journal and checkpoint. Delegation, by contrast, starts a child run with its own record and a share of the parent's budget ([04](04-agent-runtime.md), section 10).

**Alternatives.** *The framework's handoff workflow*: the conversation would move into a second graph, with its own checkpoints and no shared budget, and the step would stop being the unit. *Handoff as a child run*: the conversation would not move; that is delegation.

**Consequences.** Handoff and delegation both pass the tool pipeline, so policy and approval apply to them. The framework's builder remains usable where an author wants a workflow of agents (ORC-3). The set of agents a run can reach is fixed by the version it started under.

## ADR-016 — Operations throw; a run that ends returns a result

**Context.** EXT-6 asks for documented error types with stable codes, each stating whether a retry can succeed. Prism-RAG's code returns a result type from every call. A run that reaches its step limit has not malfunctioned.

**Decision.** An operation that is refused or fails throws an `AgentException` carrying an `AgentError`. A run that ends, for any reason, returns a `RunResult` with the reason and, on failure, the error. Adapters throw the port exceptions that Prism-RAG's code throws today, and the caller maps them. Over HTTP an error is problem details with the code and the retry flag ([01](01-solution-structure-and-conventions.md), section 8).

**Alternatives.** *A result type everywhere*: Prism-RAG's convention, but not the convention of the framework or of .NET libraries that a host composes with. *Exceptions for run endings*: a limit that was reached would look like a crash.

**Consequences.** The moved code keeps its port exceptions and loses its result type. A caller distinguishes "the run ended with a limit" from "the run could not be started" without parsing a message.

## ADR-017 — Pending tool arguments are kept exact until the call has run

**Context.** SEC-8 asks that redaction runs before content is stored. STA-13 and STA-4 ask that a recorded tool call survives a restart and executes exactly as the model asked. If the arguments of a call that waits for approval were redacted when recorded, the resumed step could not execute the call.

**Decision.** The arguments of a recorded call that has not yet executed are kept exact, encrypted, until the call's result is recorded. The step commit then replaces them with their redacted form. That needs a key provider, so a deployment that registers a redactor and no key provider is refused at start-up under a durable host. An operator can accept the alternative on purpose. Arguments are then redacted at once, and a call whose arguments the redactor changed is not executed after a restart: its result tells the model so, and the model may make the call again in its next step. In neither case is the model asked again for the step ([02](02-domain-and-data-design.md), section 9).

**Alternatives.** *Never redact arguments*: breaks SEC-8. *Always redact at once*: an approved call could not run after a restart. *Keep the arguments in the host's checkpoint*: content would enter a store that this design keeps free of content.

**Consequences.** There is a window, from the model's response to the call's result, in which exact arguments exist at rest, encrypted and bound to their row. The window can be days long for a call that waits for approval. The threat model names it ([09](09-tenancy-security-and-audit.md), section 12). The approval's view in the run host holds a hash of the arguments and nothing more, for the same reason.

## ADR-018 — The run host is the authority for status; the run record is a projection

**Context.** STA-12 fixes the statuses of a run, and STO-1 gives the execution state to the run host. Prism-Agents also needs a run record of its own, for what the host does not know: the agent and its version, the session, usage, the reason the run ended.

**Decision.** The host is the authority for where a run stands. The run record's status is a projection, updated from the host's events and repaired by a sweep. A caller reads status through the host. The record adds the facts that only Prism-Agents has, and is the source for listing and for usage ([08](08-run-hosting-and-human-in-the-loop.md), sections 3.5 and 3.6; [02](02-domain-and-data-design.md), section 4.4).

**Alternatives.** *The run record as the authority*: two components would each believe they decide whether a run is running. *No run record*: listing by session or agent would be a query over another product's tables.

**Consequences.** A projection can lag by one event, and the design says where that is visible. A cancelled or failed instance and its run record cannot disagree for longer than the sweep's interval.

## ADR-019 — Prism-RAG is reached over REST by default, and over MCP by choice

**Context.** Decision D8: the connection is required for version 1.0 and goes over Prism-RAG's public API and MCP server. CTX-5 asks that retrieval can run under the end user's identity, so that an agent sees only what that user may see.

**Decision.** The context provider and memory use the REST API through Prism-RAG's generated .NET client. The retrieval tools have two bindings: REST, the default, and Prism-RAG's own MCP endpoint. In both, a wrapper in Prism-Agents limits every call to the datasets the agent was configured with ([07](07-context-memory-and-knowledge.md), section 6).

**Alternatives.** *MCP only*: the REST API accepts a user's token and the MCP server a key, so retrieval as the end user needs REST. *An in-process reference to Prism-RAG*: the dependency would point up, and the seam is loose by the suite's choice. *REST only*: a deployment that prefers Prism-RAG to define the tools would have no way to say so.

**Consequences.** A contract test checks every operation the package calls against Prism-RAG's published description. Seam S2 waits on a Prism-RAG release that contains the retrieval and memory routes.

## ADR-020 — Permissive licences, enforced by the build

**Context.** Decision D4: Apache License 2.0. NFR-LIC-2 asks that a mandatory package depends only on components whose licences permit redistribution under those terms. Several .NET test and mapping libraries have moved to commercial licences in recent years.

**Decision.** An allow-list of licences is a file in the build, and a build step fails on any dependency, direct or transitive, that is not on it. A dependency under another licence may appear only in an optional package whose description says so. The same rule covers test tooling ([01](01-solution-structure-and-conventions.md), section 12; [13](13-test-strategy-and-quality-gates.md), section 3).

**Alternatives.** *Review by hand*: a transitive dependency changes licence unnoticed. *No rule for test projects*: a contributor could not build without a paid licence.

**Consequences.** Some popular libraries are excluded by name. Third-party notices are generated from the same resolved graph.

## ADR-021 — Stable framework surface only, guarded by a probe

**Context.** Decision D9 sets the lowest framework version at 1.29, and PLT-4 keeps preview packages out of the core. The framework's surface was verified for this design by reflection and compilation at version 1.28.0, the newest available where the work was done. The behaviours of its tool loop that the step design rests on were run at that version as well. Two findings matter. The compaction strategies sit in a stable package and are marked experimental. And the approval content types were renamed in a minor release of `Microsoft.Extensions.AI`.

**Decision.** The core references stable packages only. No experimental type appears in a public signature. The one experimental part that the design uses, the compaction strategies, is behind one adapter file, and the public surface speaks of the stable `IChatReducer`. A probe project pins every type, member and behaviour the design relies on and fails the build when one changes. Hosting, A2A and AG-UI, which are previews, are outside version 1.0's core ([01](01-solution-structure-and-conventions.md), section 10; [04](04-agent-runtime.md), section 12; [07](07-context-memory-and-knowledge.md), section 3).

**Alternatives.** *Own strategies in place of the framework's*: a duplicate of what the framework supplies, against D1. *Expose the experimental types*: a breaking change in the framework becomes one in Prism-Agents. *No probe*: a change is found in production.

**Consequences.** The whole surface must be verified again at 1.29 before implementation starts; the probe is how. The owner should confirm that using an experimental part of a stable package behind an adapter is within PLT-4.

## ADR-022 — An agent's version defaults to a hash of its definition

**Context.** AGT-16 asks that an agent definition has a version, and STA-16 that a run resumes under the version it started with. A version that a developer must remember to raise will not be raised.

**Decision.** When no version is named, it is derived from a SHA-256 over a canonical form of the definition, including the hashes of every agent it can reach. A named version is recorded with its hash, and a process that registers the same name and version with another hash is refused at start-up ([04](04-agent-runtime.md), section 2.1).

**Alternatives.** *A required manual version*: forgotten changes run under an old label. *The assembly's version*: changes with every build, so no parked run would ever find its version again.

**Consequences.** A changed definition is a new version, and a parked run resumes only where its version is still deployed, or ends with `agent.version_unavailable`. The hash cannot see code: the body of a tool, a predicate, a hook. The documentation says that changing such code under an unchanged version is the developer's decision.

## ADR-023 — The time limit counts active time

**Context.** AGT-3 and AGT-4 ask for a wall-clock limit on a run. A run that waits two days for an approver has not run for two days, and a limit of ten minutes that counted the wait would end every approved run.

**Decision.** `MaxActiveTime` counts the time during which a host instance is advancing the run. Parked time is bounded separately, by the expiry of the approval or the question that the run waits for ([04](04-agent-runtime.md), section 6).

**Alternatives.** *Elapsed time from start to end*: unusable with approvals. *Two limits that both must be set*: one more thing to get wrong; the expiry already exists.

**Consequences.** The requirement says "wall-clock timeout", and this reads it as active time. The owner should confirm the reading, and the requirement's wording should then say so.

## ADR-024 — Sandboxed code cannot call host tools in version 1.0

**Context.** SBX-9 requires that a tool call made from sandboxed code passes the same policy, approval and audit as a call the model makes. The requirement is a constraint on such calls; it does not ask that they exist. Neither moved provider has a channel from the guest to the host.

**Decision.** The contract is defined: a provider that offers such calls declares the capability and routes every call through `IToolCallPipeline`. Neither provider of version 1.0 declares it, so code in a sandbox cannot reach a host tool. The conformance suite has the cases ready for a provider that adds the capability ([10](10-sandbox-and-files.md), section 12).

**Alternatives.** *A bridge in 1.0*: a new channel out of the sandbox, to be built and attacked, for a use that the model can serve by making the call itself. *No contract*: the first provider to add a bridge would invent its own path.

**Consequences.** SBX-9 holds because no path exists that could break it. Under a durable host such a call could not wait for approval in any case, since a run cannot park inside a running program. The owner should confirm that this reading of SBX-9 is the intended one.

## ADR-025 — The server package maps Prism AI Workflow's interface

**Context.** The simplification plan, item AG-4: Prism-Agents has no HTTP interface of its own for runs and approvals, and its server package maps Prism AI Workflow's. Prism AI Workflow's routes and services check no tenant.

**Decision.** The optional server package adds only the routes that speak of agents: starting a run, its record, its events, its result and its files. For the approval list and its decisions, for cancel, suspend and resume, and for a tenant's approval policy, it maps Prism AI Workflow's routes behind a filter that sets the tenant from the credential, answers 404 for a record of another tenant, and checks the permission. Prism AI Workflow maps every route or none, so the filter also allows only the routes on its list. Reading an approval request in full, proposing an edit of its arguments and answering a question are routes of the package's own under both hosts, because the arguments and the schema of an answer are in Prism-Agents. With the in-process host it supplies small routes of its own for the same operations ([11](11-observability-hosting-and-operations.md), section 9).

**Alternatives.** *A complete interface of its own*: two interfaces for instances and approvals. *Map Prism AI Workflow's routes unfiltered*: a caller could decide another tenant's approval.

**Consequences.** One interface for approvals across agents and business workflows. The filter is a security control that exists only because of finding N3, and is removed when Prism AI Workflow checks the tenant itself.
