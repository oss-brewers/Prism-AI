# 09 — Architecture Decision Records

Each record gives the context, the decision, the alternatives weighed and the consequences. Status is **Accepted** unless stated. A decision changes only through a new record that supersedes it.

| ADR | Title | Status |
|---|---|---|
| [001](#adr-001--target-net-10-lts) | Target .NET 10 (LTS) | Accepted |
| [002](#adr-002--microsoft-agent-framework-for-all-agent-and-workflow-execution) | Microsoft Agent Framework for all agent and workflow execution | Accepted |
| [003](#adr-003--model-access-through-microsoftextensionsai-and-protocol-family-plugins) | Model access through `Microsoft.Extensions.AI` and protocol-family plugins | Accepted |
| [004](#adr-004--modular-monolith-with-role-selectable-hosts) | Modular monolith with role-selectable hosts | Accepted |
| [005](#adr-005--ports-plugins-capability-negotiation-and-conformance-kits) | Ports, plugins, capability negotiation and conformance kits | Accepted |
| [006](#adr-006--postgresql-as-the-only-mandatory-dependency) | PostgreSQL as the only mandatory dependency | Accepted |
| [007](#adr-007--typed-search-port-with-shared-collections) | Typed search port with shared collections | Accepted |
| [008](#adr-008--the-database-is-the-system-of-record-for-background-work) | The database is the system of record for background work | Accepted |
| [009](#adr-009--ingestion-pipelines-are-workflows-that-pass-handles) | Ingestion pipelines are workflows that pass handles | Accepted |
| [010](#adr-010--own-canvas-format-compiled-to-the-programmatic-workflow-api) | Own canvas format compiled to the programmatic workflow API | Accepted |
| [011](#adr-011--atomic-re-indexing-through-generations-and-a-transition-guard) | Atomic re-indexing through generations and a transition guard | Accepted |
| [012](#adr-012--native-code-runs-in-a-supervised-parser-host) | Native code runs in a supervised parser host | Accepted |
| [013](#adr-013--resource-oriented-api-one-host-role-gated-administration) | Resource-oriented API, one host, role-gated administration | Accepted |
| [014](#adr-014--standard-authentication-hashed-keys-encrypted-secrets) | Standard authentication, hashed keys, encrypted secrets | Accepted |
| [015](#adr-015--explicit-migration-step-with-expand-and-contract) | Explicit migration step with expand and contract | Accepted |
| [016](#adr-016--react-single-page-application-for-the-web-client) | React single-page application for the web client | Accepted |
| [017](#adr-017--own-openai-compatible-facade-until-framework-hosting-is-stable) | Own OpenAI-compatible facade until framework hosting is stable | Accepted |
| [018](#adr-018--quality-gates-fail-the-build) | Quality gates fail the build | Accepted |
| [019](#adr-019--own-parsed-document-model-with-a-bridge-to-ecosystem-readers) | Own parsed-document model with a bridge to ecosystem readers | Accepted |
| [020](#adr-020--structured-citations-with-two-stage-attribution) | Structured citations with two-stage attribution | Accepted |
| [021](#adr-021--chunks-are-durable-stage-results-the-index-is-a-projection) | Chunks are durable stage results; the index is a projection | Accepted |
| [022](#adr-022--three-layer-tenant-isolation) | Three-layer tenant isolation | Accepted |
| [023](#adr-023--managed-pluggable-text-analysis) | Managed, pluggable text analysis | Accepted |
| [024](#adr-024--permissively-licensed-dependencies-only-in-the-core) | Permissively licensed dependencies only in the core | Accepted |
| [025](#adr-025--explicit-agent-composition-for-agentic-retrieval) | Explicit agent composition for agentic retrieval | Accepted |
| [026](#adr-026--no-wire-compatibility-with-the-reference-implementation) | No wire compatibility with the reference implementation | Accepted |
| [027](#adr-027--deterministic-model-test-seams-are-part-of-the-product) | Deterministic model test seams are part of the product | Accepted |
| [028](#adr-028--the-workflow-host-is-a-port-prism-workflow-is-an-optional-provider) | The workflow host is a port; Prism Workflow is an optional provider | Accepted |

---

## ADR-001 — Target .NET 10 (LTS)

**Context.** .NET 10 is the current long-term-support release (supported to November 2028). .NET 11 became generally available on 2026-11-10 as a standard-term release with the same support end date. Agent Framework targets .NET 8, 9 and 10.

**Decision.** Target `net10.0` with C# 14. Pin the SDK in `global.json`. Run a non-blocking CI job that builds and tests on the .NET 11 SDK.

**Alternatives.** *.NET 11*: newest runtime and language, but two weeks old at the time of writing, with no support-window advantage. *.NET 8*: wider install base but older language and library features, and ends support in 2026.

**Consequences.** Stable base with ecosystem support on day one. A planned move to .NET 12 (LTS, expected November 2027) before November 2028.

## ADR-002 — Microsoft Agent Framework for all agent and workflow execution

**Context.** The product needs a graph runtime with branching, loops, parallelism, pause and resume, checkpoints, an agent loop with tools, context injection, history compaction, and multi-agent patterns. The reference implementation maintains its own runtime of roughly 89,000 lines for this.

**Decision.** Use Microsoft Agent Framework for .NET (stable 1.x packages) for all of it. Prism-RAG contributes only adapters: a canvas compiler, node executors, context providers, a checkpoint store, and an event projector.

**Alternatives.** *Build a runtime*: full control, very high cost and risk. *Semantic Kernel process framework or other libraries*: superseded by or less aligned with the stated direction. *An external workflow engine (durable functions, Temporal)*: strong durability but a second runtime to operate and a poor fit for token-level streaming and in-process tools.

**Consequences.** Far less code to own; behaviour follows the framework's semantics (superstep execution, at-least-once after resume); upgrades need the probe project (document 04, section 14); preview framework packages are kept out of the core.

## ADR-003 — Model access through `Microsoft.Extensions.AI` and protocol-family plugins

**Context.** The reference implementation carries about 104 vendor driver types behind one wide interface, with unsupported operations implemented as stubs that fail at run time. Many vendors expose an OpenAI-compatible protocol, and about 30 of those drivers already derive from a shared OpenAI-compatible base.

**Decision.** All model use goes through `IChatClient` and `IEmbeddingGenerator`, plus small Prism-RAG interfaces for rerank, speech and OCR. Ship a handful of protocol-family plugins (OpenAI, OpenAI-compatible, Azure, Anthropic, Google, Bedrock, Ollama, HTTP rerank). A provider implements only the capability factories it supports.

**Alternatives.** *One plugin per vendor*: unbounded maintenance. *A single universal gateway dependency outside the process*: adds a service and hides provider features.

**Consequences.** New OpenAI-compatible vendors need configuration only. Cross-cutting behaviour (metering, limits, telemetry, resilience) is applied once in the gateway pipeline. Vendor-specific features need explicit plugin work.

## ADR-004 — Modular monolith with role-selectable hosts

**Context.** The product has about twelve cohesive areas and several background roles. Small deployments must be a single process; large ones must scale roles separately.

**Decision.** One codebase of modules with contracts-only dependencies, enforced by architecture tests; two host executables whose background roles are chosen by configuration; a separate migrator and parser host.

**Alternatives.** *Microservices*: independent deployment but heavy operational cost and distributed transactions for a product that is usually self-hosted. *Unstructured monolith*: quick at first, then entangled.

**Consequences.** Simple deployment and transactions; clear seams if a module must later be extracted; discipline required to keep boundaries (automated).

## ADR-005 — Ports, plugins, capability negotiation and conformance kits

**Context.** Provider independence is a headline requirement. The reference implementation's abstractions leak product specifics into callers.

**Decision.** Every external dependency and processing step is a port in `PrismRag.Abstractions`. Plugins register implementations as keyed services. Plugins declare capabilities; the platform supplies fallbacks. Each port has an abstract conformance suite that every implementation must pass.

**Alternatives.** *Abstractions without conformance tests*: providers drift apart. *Lowest-common-denominator interfaces*: wasted capability. *Product checks in application code*: unmaintainable.

**Consequences.** Swapping a provider is configuration plus a data move. Writing a port and its kit costs more up front than a direct integration; the cost is repaid at the second implementation.

## ADR-006 — PostgreSQL as the only mandatory dependency

**Context.** The reference implementation needs five infrastructure services before first use. PostgreSQL with `pgvector` and full-text search can cover relational data, hybrid search, queuing and leases at small to medium scale.

**Decision.** PostgreSQL is the default for the relational store, search store, job queue, event bus and leases; blobs default to the filesystem. Every one of these is a port with scale-out alternatives.

**Alternatives.** *Embedded stores (SQLite and an embedded vector library)*: simplest install, no path to multi-instance. *Mandatory specialised stores*: best peak performance, high entry cost.

**Consequences.** One-container-plus-database installs; a documented ceiling (about five million chunks) above which a specialised search store is recommended.

## ADR-007 — Typed search port with shared collections

**Context.** Search stores differ widely. Per-tenant indexes do not scale to many tenants.

**Decision.** A typed `ISearchIndex` with a portable query and filter model and a required `IndexScope`. Collections are shared across workspaces and split by vector dimension. The generic `Microsoft.Extensions.VectorData` connectors are usable through a bridge plugin with reduced capabilities; native plugins exist where richer features (field boosts, rank features, server-side fusion, regex) matter.

**Alternatives.** *Use `Microsoft.Extensions.VectorData` as the port*: attractive, but its hybrid search model does not cover weighted multi-field lexical queries, rank features, regex or ordered scans. *Per-dataset collections*: simple isolation, poor scalability and cross-dataset search.

**Consequences.** Full control of ranking semantics with a wide choice of stores; the port is ours to maintain.

## ADR-008 — The database is the system of record for background work

**Context.** Publishing a job to a broker and updating the database are two writes; a failure between them loses or duplicates work.

**Decision.** Job, run and schedule state lives in PostgreSQL. Enqueuing is an outbox effect in the same transaction as the state change. Brokers, when used, carry only a job id and act as transport and wake-up. Handlers are idempotent.

**Alternatives.** *Broker as source of truth*: fewer database writes, but dual-write risk and harder inspection. *Distributed transactions*: unavailable or impractical across these systems.

**Consequences.** No lost work; uniform status, retry and dead-letter behaviour across queue plugins; slightly more database load.

## ADR-009 — Ingestion pipelines are workflows that pass handles

**Context.** Ingestion needs ordered stages, progress, cancellation, retry and resume — the same needs as agent runs.

**Decision.** Compile pipelines to Agent Framework workflows. Stages exchange handles to results in the blob store and are idempotent by content hash.

**Alternatives.** *A bespoke stage runner*: duplicates the workflow runtime. *Passing content through messages*: large checkpoints and memory pressure.

**Consequences.** One execution, event and checkpoint model for pipelines and agents; custom pipelines reuse the canvas and node plugin model.

## ADR-010 — Own canvas format compiled to the programmatic workflow API

**Context.** The framework has a declarative workflow format. The product needs a node-graph document with layout, plugin-defined node types, nested containers and its own variable model.

**Decision.** Store canvases in a Prism-RAG JSON format and compile them with `WorkflowBuilder`. Offer conversion to and from the framework's declarative format as an optional interoperability adapter.

**Alternatives.** *Adopt the declarative format as storage*: ties the editor to a schema designed for a different authoring model and expression language.

**Consequences.** Freedom to evolve the editor and node catalogue; an extra compiler to maintain and test thoroughly.

## ADR-011 — Atomic re-indexing through generations and a transition guard

**Context.** Re-parsing a document must not make it disappear or appear half-indexed. Search stores generally lack multi-record transactions.

**Decision.** Write the new version under a new generation number; switch `active_generation` in the relational store in one transaction; delete the old generation afterwards. Queries discard hits of non-active generations for the small set of documents in transition, with a guard delay tied to the cache lifetime of that set.

**Alternatives.** *Delete then insert*: a visible gap. *Per-document aliases or collections*: unworkable at scale. *Store-specific transactions*: not portable.

**Consequences.** Store-independent atomicity proven by the conformance kit; a few seconds of guard delay per re-index; temporary double storage for the document.

## ADR-012 — Native code runs in a supervised parser host

**Context.** PDF rendering and ONNX inference use native libraries. In-process native faults crash the whole server, and the reference implementation's native build is fragile.

**Decision.** Parsers that need native code run in `PrismRag.ParserHost` child processes with time and memory limits, restarted on fault. Everything else is managed code.

**Alternatives.** *In-process native calls*: fastest, least safe. *A separate parsing service*: stronger isolation, more deployment complexity for small installs.

**Consequences.** A bad document fails alone; small process-management cost; the same host can later run as a remote service.

## ADR-013 — Resource-oriented API, one host, role-gated administration

**Context.** The reference implementation returns HTTP 200 with an application code for errors, exposes internal operations and aliases on the public router, and runs administration as a separate service with its own login.

**Decision.** A resource-oriented REST API with standard status codes and RFC 9457 problem details; cursor pagination, entity tags and idempotency keys; administration as a role-gated area of the same API and UI.

**Alternatives.** *RPC-style API*: simpler mapping, weaker tooling. *GraphQL*: flexible queries, more complexity for streaming and uploads. *Separate admin service*: two identity paths.

**Consequences.** Standard client tooling works; one authentication system; contract tests guard compatibility.

## ADR-014 — Standard authentication, hashed keys, encrypted secrets

**Context.** In the reference implementation, API tokens are stored as plain values and provider keys as plain columns.

**Decision.** Cookie sessions with a backend-for-frontend pattern for the UI, OIDC for external sign-in, API keys and embed tokens stored as hashes, and all third-party secrets held through `ISecretStore` with envelope encryption and keys outside the database.

**Alternatives.** *Tokens in browser storage*: exposed to script. *Plain secrets with database-level encryption only*: readable by anyone with query access.

**Consequences.** A database leak does not yield working credentials; operators must protect and back up the key ring.

## ADR-015 — Explicit migration step with expand and contract

**Context.** Automatic migration at start-up couples start-up to schema changes and is unsafe with several instances.

**Decision.** A dedicated `PrismRag.Migrator` step applies migrations; hosts verify the schema version and refuse incompatible schemas; schema changes follow expand-then-contract across releases.

**Alternatives.** *Migrate on start-up with a lock*: convenient for single instances only.

**Consequences.** Rolling upgrades are possible; one more deployment step (automated in generated assets; the minimal profile's entrypoint runs it before the host).

## ADR-016 — React single-page application for the web client

**Context.** The UI's hardest parts are a node-graph editor, a PDF viewer with highlight overlays, a code editor and rich Markdown rendering. These are strongest as JavaScript libraries. The back end is .NET, so a C# client (Blazor) would keep one language across the stack but would reach those libraries only through interop.

**Decision.** Build the web client as a React single-page application in TypeScript, built with Vite and served as static files by the API host. It talks only to the public API through a typed client generated from the committed OpenAPI description; that client is also the published TypeScript library. The canvas uses an established React graph library. This was decided by the product owner on 2026-11-24 and replaces the initial proposal of a Blazor WebAssembly client.

**Alternatives.** *Blazor WebAssembly with interop islands* (the initial proposal): one language end to end and compile-time sharing of contracts, but a thinner component ecosystem, a larger first download, and interop wrappers around exactly the widgets that matter most. *Blazor with a server circuit*: simplest data access, but stateful connections and weaker scale characteristics. *Server-rendered pages*: unsuited to streaming chat and a canvas editor.

**Consequences.**

- A second toolchain (Node.js, npm workspaces, TypeScript, Vite, Vitest, ESLint) joins the build and CI; the solution root (`Prism-RAG/`) carries a `package.json` and lock file.
- Contract safety between UI and API comes from generated types plus a drift check in CI, instead of shared C# types.
- The TypeScript client is exercised by the UI on every build, so FR-API-031 is proven continuously.
- The canvas risk drops from a spike with a fallback to a short validation of performance and keyboard operation (WP-0.8).
- Web unit tests run under Vitest and their coverage is merged into the solution's gate; browser journeys stay in the .NET end-to-end project so they can start the whole system through the Aspire test host.
- Front-end and back-end skills are distinct; the staffing plan carries a web stream.

## ADR-017 — Own OpenAI-compatible facade until framework hosting is stable

**Context.** Agent Framework's hosting packages provide OpenAI-compatible endpoints but are pre-release at the pinned version.

**Decision.** Implement the OpenAI-compatible endpoints in `PrismRag.Api` over module contracts. Re-evaluate when the hosting packages are stable.

**Alternatives.** *Adopt the preview hosting now*: less code, exposure to breaking changes on a public contract.

**Consequences.** A small, well-tested adapter to maintain; no preview dependency on a public surface.

## ADR-018 — Quality gates fail the build

**Context.** The reference implementation reports coverage but does not gate on it.

**Decision.** CI fails on: line and branch coverage below thresholds (overall, core projects, changed lines); conformance kit failures; architecture rule violations; public contract breaks; and retrieval-quality regressions beyond tolerance. Mutation score is enforced on a schedule for core projects.

**Alternatives.** *Advisory metrics*: erode. *Coverage only*: measures execution, not assertion strength — hence mutation testing and conformance kits.

**Consequences.** Slower merges when quality slips, by design; thresholds are reviewed each release.

## ADR-019 — Own parsed-document model with a bridge to ecosystem readers

**Context.** `Microsoft.Extensions.DataIngestion` offers document readers and chunkers but is in preview at the pinned date, and citations need block positions carried end to end.

**Decision.** Define `ParsedDocument` with typed blocks and positions as the contract between parsers and chunkers. Provide an optional plugin that adapts ecosystem readers to `IDocumentParser`.

**Alternatives.** *Adopt the preview library's document model*: less code, preview risk in the core, positions not guaranteed.

**Consequences.** Stable core contract; ecosystem readers still usable; convergence can be revisited when the library is stable.

## ADR-020 — Structured citations with two-stage attribution

**Context.** Answers must be verifiable. Models cite inconsistently.

**Decision.** Ask the model to emit source markers; validate them against the passages actually supplied; attribute remaining factual sentences by similarity with a descending threshold; return citations as structured spans separate from text.

**Alternatives.** *Markers only*: missing or invented citations. *Similarity only*: ignores the model's own grounding and costs an embedding call per answer. *Inline markers in stored text*: hard to render and re-use.

**Consequences.** Higher citation coverage and precision; one extra embedding call when sentences are uncited; clients get data they can render freely.

## ADR-021 — Chunks are durable stage results; the index is a projection

**Context.** The search store must be replaceable and rebuildable.

**Decision.** Persist chunk sets (with enrichment) as compressed files in the blob store per document generation, and manual changes in `chunk_overrides`. Treat the search index as derived: it can be rebuilt or migrated without re-parsing.

**Alternatives.** *Chunks only in the search store*: a store loss means re-parsing everything. *Chunks in relational tables*: doubles a very large table.

**Consequences.** Cheap durable storage, fast index rebuilds, straightforward store migration; chunk edits must update both the override and the index.

## ADR-022 — Three-layer tenant isolation

**Context.** A cross-tenant leak is the most damaging class of defect.

**Decision.** Enforce workspace scope in the application (ambient context and global query filters), in the database (row-level security with a non-owner application role), and in the search and blob ports (mandatory scope in every request and key).

**Alternatives.** *Application filters only*: one missed filter leaks. *A database or schema per tenant*: strong isolation, heavy operations at thousands of tenants.

**Consequences.** Defence in depth with an automated isolation suite; system-level operations need an explicit, audited scope.

## ADR-023 — Managed, pluggable text analysis

**Context.** Full-text quality depends on language-aware analysis. The reference implementation uses a native tokenizer binding and pre-tokenised index fields.

**Decision.** `ITextAnalyzer` plugins in managed code: a standard analyser (Unicode segmentation, case folding, stemming, stop words) and an optional dictionary-based CJK analyser. Stores with server-side analysis use their own analysers for indexing; the managed analyser is always used for query term weighting, ranking and citation matching, and for indexing on stores without analysis or without the analysis of a language (PostgreSQL has no Chinese configuration, so `search.postgres` indexes the CJK analyser's tokens for Chinese records; design 02, section 5.2).

**Alternatives.** *Native tokenizer*: build and platform burden. *Store analysers only*: ranking and citation code would have no analyser.

**Consequences.** No native dependency for text; a small difference between store-side and client-side tokenisation is possible and is bounded by conformance fixtures.

## ADR-024 — Permissively licensed dependencies only in the core

**Context.** Several popular .NET libraries have moved to commercial licences.

**Decision.** Mandatory dependencies must be MIT, Apache-2.0, BSD, PostgreSQL or equivalent. Copyleft or commercial dependencies may appear only in optional plugins that declare them in their manifest. Test projects follow the same rule.

**Consequences.** No licence surprises for adopters; some widely used libraries are deliberately not used.

## ADR-025 — Explicit agent composition for agentic retrieval

**Context.** The framework ships a preset that bundles planning, modes, file memory, skills and approvals.

**Decision.** Compose the agentic retrieval agent explicitly from `ChatClientAgent`, the to-do provider, the compaction provider and Prism-RAG retrieval tools. Reserve the preset for an optional deep-agent node.

**Alternatives.** *Use the preset and switch features off*: quicker, but behaviour depends on preset defaults that may change.

**Consequences.** A minimal, testable agent whose behaviour is fully specified by Prism-RAG.

## ADR-026 — No wire compatibility with the reference implementation

**Context.** Matching the reference implementation's API and storage formats would allow reuse of its clients but would import its design constraints.

**Decision.** Design the API, storage and canvas format afresh. Provide an optional, offline migration toolkit that imports exported data and re-ingests documents.

**Alternatives.** *Compatibility layer*: large surface to match and maintain against a moving target.

**Consequences.** A cleaner product; existing users of the reference implementation migrate through import rather than drop-in replacement. The toolkit (`tools/PrismRag.Migration`, WP-10.5) is a client of the public API like any other: it makes users, workspaces, models, datasets, documents, assistants and agents through the endpoints an administrator would use, and never writes to the database, so that the import goes through the same validation, authorisation and audit as everything else. The source formats are described only in the tool's versioned mapping document.

## ADR-027 — Deterministic model test seams are part of the product

**Context.** Model-dependent behaviour is the hardest part to test and the easiest to regress.

**Decision.** Ship scripted, recording and replaying `IChatClient` implementations, a deterministic embedding generator and in-memory plugins for every port in `PrismRag.Testing`, and include them in the plugin SDK.

**Consequences.** Fast, offline, deterministic tests across the solution and for plugin authors; cassettes need refreshing when prompts change, which is a visible and reviewable diff.

## ADR-028 — The workflow host is a port; Prism Workflow is an optional provider

**Status.** Accepted by the repository owner on 2026-11-25. The port is planned as WP-3.15 and the Prism Workflow provider as WP-6.18. The conditions of the third point are part of the decision: the probe WP-3.14 checks them, and if one cannot be met the provider is withdrawn by a new record, while the port stays. On 2026-12-12 the probe was run again against Flowline 1.1.0, which carries the changes the first run found missing: the four conditions hold, the fourth only once 1.1.0 is published on nuget.org, and WP-6.18 is built on that version, on a branch that is merged after the publication. As built, the provider needs no adapter for Prism Workflow's blob store, because the platform's checkpoint store holds every checkpoint, and none for live notifications: an observer reads Prism Workflow's event store, woken at once by the replica that runs the instance and at an interval for the others. Control signals between replicas use the platform's event bus (document 04, section 6.7).

**Context.** Document 04, section 6 has `WorkflowRunService` call Agent Framework directly and own everything that makes a run durable: leases, recovery, the event history, pending requests and checkpoints. Prism Workflow, a product of the same owner, is a durable workflow host built on the same framework. It already has an instance store with leases, checkpointed resume, a sequenced event history with streaming, approval gates with quorum, expiry and escalation, retry classification, and an interface and a control plane for operating instances. Hosting Prism-RAG's runs on it would give one operations surface for the workflows of both products. When this record was written Prism Workflow targeted .NET 9 and Agent Framework 1.16.0, kept its durable records in SQL Server only, built its workflow registry once at start-up, and was published to a package feed that needs a credential.

**Decision.**

1. The engine that executes workflow runs is an infrastructure port, `IWorkflowHost` in `PrismRag.Abstractions.Agents`, with a conformance kit, `TCK-WORKFLOWHOST`. `WorkflowRunService` stays the only entry point for modules and reaches execution through the port and nothing else. What section 6 describes becomes the built-in provider, `workflowhost.inprocess`, which needs PostgreSQL alone. Document 04, section 6.7 draws the line between the service and a host.
2. Prism Workflow is offered as a second provider, `workflowhost.prismworkflow`, with the agents it hosts, in release R4. It was planned for R3 and moved on 2026-12-11 under the rule of WP-6.18: the changes to Prism Workflow that it needs are not made, and release 1.0 (R1, R2 and R3 together) does not wait for them. Its stores are implemented on PostgreSQL inside the plugin, in the platform's database and under its workspace isolation. Its checkpoint store, blob store and cross-replica notifications are not new stores: they are the platform's own checkpoint store, blob port and event bus, reached through adapters.
3. The provider is built only when four conditions hold, which the probe checks: Prism Workflow targets .NET 10 and the Agent Framework version this repository pins; a workflow that was not registered at start-up can be run; executors, events and request ports made by the canvas compiler behave under Prism Workflow as the conformance kit demands; and the package can be restored from a feed that needs no credential.

**Alternatives.** *Keep the run service on the framework directly and add no port*: least work, and no way to host runs on Prism Workflow later without reworking the service. *Replace the built-in host by Prism Workflow*: least code to own, but it would put a second product, SQL Server stores and a credentialled package feed on the critical path of R1, against ADR-006. *Use Prism Workflow's document format for canvases*: rejected by ADR-010 for the framework's own declarative format, and for the same reason here. *Couple the products over HTTP only* — a canvas node and an agent tool that start a workflow on a Prism Workflow service: needs no port and no shared framework version, and remains worth doing; it does not give one record of runs.

**Consequences.** ADR-002 is unchanged: both hosts execute Agent Framework workflows, so node executors, the compiler and checkpoints are the same under either. ADR-006 and ADR-008 hold for both hosts, because the Prism Workflow provider's records are in PostgreSQL too. The port costs an interface, a kit and an in-memory host up front, and it fixes where durability lives before the run service is written, which is cheaper than moving it afterwards. A second host is a second behaviour to keep conformant; the kit is the means, and a host that fails it is not shipped. An in-process plugin shares the host's framework assemblies, so the two products must move to a new Agent Framework version together, through the probe project of document 04, section 14. A run then has two records, the platform's `runs` row and Prism Workflow's instance; the host's record is authoritative for execution state and the platform's row is a projection of it.

## ADR-029 — Protocol adapters are plugins; those on preview packages load dynamically

**Status.** Proposed by WP-10.6 on 2026-12-07, for the owner's review.

**Context.** FR-API-021 and the AG-UI endpoint expose published agents through protocols whose Agent Framework hosting packages are pre-release at the pinned version (1.28.0-preview). No host may resolve a pre-release package (`build/PreviewAdapters.txt`, ADR-017). The hosting maps one agent per fixed path from a keyed singleton, and its task-returning A2A handler is internal. A run of a published agent must stay the caller's run of the published version: permission-checked, metered, and recorded in the caller's session.

**Decision.**

1. A protocol adapter is a plugin of the catalogue port `ProtocolAdapter`, which registers an endpoint module (`IEndpointModule`); the host records it under the port and maps its routes with the modules' own, under `/api/v1/agents/{agentId}/…`, so that authentication, permissions, rate limits and headers apply as to the run routes.
2. An adapter on a preview package (A2A, AG-UI) is not compiled into any host: a deployment adds it as a dynamic plugin, allow-listed by hash. An adapter on stable packages (the declarative-workflow conversion) is compiled in and maps nothing until it is enabled.
3. Every adapter runs an agent through `PublishedAgent`, an `AIAgent` over the Agents module's `IAgentCompletions`, never through the agent's workflow directly; the framework's hosting supplies the protocol, the session store and the task store, scoped to the caller, the workspace and the agent.

**Alternatives.** *Compile the preview adapters into the API host*: fewer steps for an operator, and a pre-release dependency on the platform's main surface, against ADR-017. *Wrap each agent's workflow with `AsAIAgent()` and map it once*: the framework's intended path, but it would bypass the run routes' permission checks, metering and sessions, and the hosting maps agents known at start-up, not those a workspace publishes later. *Write the protocols ourselves*: no preview dependency, and a second implementation of a moving specification to keep conformant.

**Consequences.** The adapters can move to the framework's stable hosting by replacing a project, without changing the routes. An operator who wants A2A or AG-UI publishes the adapter into the plugin folder and allow-lists its files. The adapters' task and session state is in memory and per host replica: a task is read back on the replica that ran it, and a restart forgets it.
