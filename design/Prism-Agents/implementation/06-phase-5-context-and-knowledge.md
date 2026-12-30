# Phase 5 — Context, memory and knowledge

**Goal.** What the model is sent, and where it comes from: a session's history, kept within the model's window by a strategy that never breaks a tool call from its result; context providers whose contributions are journalled; long-term memory; and the connection to Prism-RAG, through which an agent retrieves from a tenant's documents under the identity of the user who asked, and cites what it used.

**Milestone.** M5 — An agent knows.

**Effort.** 9.5 engineer-weeks in 8 work packages.

**Entry criteria.** Work packages 1.5, 2.3, 2.6 and 3.8 are complete. `RAG-1.0` has arrived, or a build of Prism-RAG with its retrieval and memory routes and its .NET client is available to the integration tier. Until then, work packages 5.5 to 5.8 are built against the recorded contract of [design 07](../design/07-context-memory-and-knowledge.md), section 6, served by a stub. *Revised 2026-12-30:* `RAG-1.0` now names Prism-RAG's first release, which will be the context layer; no Prism-RAG is released as the platform it was first built as ([STATUS](STATUS.md), section 2).

**Exit criteria.**

1. A session of a thousand turns stays within its model's window, and no request sent to a model holds a tool result without its call or a call without its result (`ContextIntegrityTests`).
2. What a context provider added to a step is in the journal, so that a replayed step sends the same request and `ReconstructStepAsync` can show it.
3. An agent with the Prism-RAG connection answers from a dataset that the asking user may read, and retrieves nothing from one that the user may not.
4. Every passage that reached the model is in `RunResult.Sources`, and every citation in the answer resolves to one of them.
5. With Prism-RAG unreachable, a run ends or continues as its definition says, within the timeout, and says which.

| WP | Title | Size | Depends on |
|---|---|---|---|
| 5.1 | Sessions and history | M | 1.5 |
| 5.2 | Context strategies and the integrity check | M | 5.1 |
| 5.3 | Context providers and their journal | M | 1.5 |
| 5.4 | Long-term memory | S | 5.3 |
| 5.5 | The Prism-RAG connection: the package, tenant configuration and identity | L | 5.3, 2.6, RAG-1.0 |
| 5.6 | The retrieval provider and the retrieval tools | L | 5.5, 2.3 |
| 5.7 | Sources and citations | M | 5.6 |
| 5.8 | Memory through Prism-RAG; telemetry and audit of retrieval | M | 5.6, 3.8 |

---

### WP-5.1 — Sessions and history

**Requirements:** MEM-1, STO-1; design 07 §2 · **Depends on:** WP-1.5 · **Size:** M

**Code** — `src/Prism.Agents` (`Prism.Agents.Sessions`)

| Type | Responsibility |
|---|---|
| `StoredChatHistoryProvider` | The framework's `ChatHistoryProvider` over `ISessionStore`: `ProvideChatHistoryAsync` reads a session's messages for a step, and `StoreChatHistoryAsync` appends the step's new messages. The append is part of the step's commit, so a replayed step does not append twice |
| Session rules | A session belongs to one tenant and one user. It records its entry agent and its active agent (for handoff, phase 7). One run at a time advances a session: a second start on a busy session is refused with `Conflict`, or queued, as the request says |
| `SessionMessageCodec` | Serialises framework messages with every content type the runtime produces (text, reasoning, calls, results, data and URI content, usage), with a format version |
| Provider-held history | When the model's provider holds the conversation (`ChatOptions.ConversationId`), the session stores the identifier and the messages still needed for audit and replay, as design 07 §2 says |
| Expiry | `expires_at` from the tenant's retention; an expired session cannot be continued |

**Tests** — `tests/Prism.Agents.Tests`, `src/Prism.Agents.Conformance`

| Test class | Tier | Cases |
|---|---|---|
| `StoredChatHistoryProviderTests` | Component | a second run of a session sees the first run's messages · a replayed step appends nothing twice · every content type round-trips · a busy session refuses or queues · another user's session cannot be continued without the permission |
| `TCK-STORE` (`SessionStoreConformance`) | Conformance | adds: order under concurrent appends, the codec's format version, expiry |
| `FrameworkAbstractionRuleTests` | Unit | history is reachable only through the framework's provider type (adds to WP-0.4) |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-conformance`

**Done when:** a conversation continues across runs and across processes; the session store is the only place history is kept.

*Revised 2026-12-24 (WP-5.1):* as built, the codec is `Prism.Agents.Storage.SessionMessageCodec` in the abstractions, `StoredChatHistoryProvider` is internal, a conversation identifier is never sent (design 07 §2 over this plan's provider-held history), and a busy session is refused or queued through `RunRequest.WhenSessionBusy` ([STATUS](STATUS.md), section 4).

---

### WP-5.2 — Context strategies and the integrity check

**Requirements:** MEM-2, MEM-3, GWY-10; design 07 §3 · **Depends on:** WP-5.1 · **Size:** M

**Code** — `src/Prism.Agents` (`Prism.Agents.Context`)

| Type | Responsibility |
|---|---|
| `ContextStrategyChatClient` | Completes the seam of WP-1.4: before a model call, applies the definition's strategy to the messages when they exceed the budget for the model's window |
| `ContextStrategies` | The built-in strategies: `None`, a sliding window, summarisation with a model named for the purpose, and the framework's compaction through `AsChatReducer`. Each is an `IChatReducer`, so a host can supply its own |
| `ContextWindowGuard` | The last line: a request that still exceeds the window after the strategy is refused before the call with a clear error, rather than sent and rejected |
| Token counting | `ITokenCounter` from Prism Gateway's catalogue for the step's model (`IModelCatalogue.GetTokenCounter`, GWY-10). When the gateway has no counter for a model, a conservative estimate is used and the guard's margin widens |
| `ContextIntegrityChecker` | After every strategy: each tool result has its call and each call its result, the system instructions are first and unchanged, the latest user message is present, and reasoning content that a provider requires to accompany a call is kept. A violation fails the step, and never silently repairs |
| Journal of the outcome | What the strategy removed or summarised is recorded in the step's request manifest, so that the request can be reconstructed |

**Tests** — `tests/Prism.Agents.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ContextStrategyTests` | Component | each strategy keeps a long history within budget · `None` leaves it to the guard · summarisation calls its own model with its own tags · a host's reducer is used · the manifest records what changed |
| `ContextIntegrityTests` | Unit | property tests over generated histories: after any strategy, no orphan call or result, instructions first, latest user message kept · a reducer that breaks a pair fails the step with the pair named |
| `ContextWindowGuardTests` | Unit | a request over the window is refused before the call · the margin widens with an estimated counter |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`

**Done when:** exit criterion 1 holds; no strategy, built-in or supplied, can send a model a broken history.

*Revised 2026-12-24 (WP-5.2):* as built, in `Prism.Agents.Contexts`; a strategy whose result breaks the history is replaced by the window of whole turns and logged as `context.strategy_rejected`, as design 07 §3 says, and the step fails only when that window cannot make it whole ([STATUS](STATUS.md), section 4).

---

### WP-5.3 — Context providers and their journal

**Requirements:** CTX-1, SEC-3; design 07 §1, §4 · **Depends on:** WP-1.5 · **Size:** M

**Code** — `src/Prism.Agents` (`Prism.Agents.Context`)

| Type | Responsibility |
|---|---|
| `JournalledContextProvider` | Wraps each `AIContextProvider` of a definition. On `ProvideAIContextAsync` it records what the provider added (instructions, messages, tools) as `run_context_items` of the step; on a replay it returns the recorded items and does not call the provider again |
| Provider options | Per provider: `MaxTokens` for its contribution, a time limit, and what a failure does, `FailRun` or `Continue` |
| Untrusted contributions | What a provider adds is delimited as data with its origin, like a tool result. A provider cannot replace the system instructions (SEC-3) |
| `StoreAIContextAsync` forwarding | After a step commits, providers are told what was said, once per committed step |
| Provider state | A provider's per-session state lives in `AgentSession.StateBag` and is serialised with the session |

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.SecurityTests`

| Test class | Tier | Cases |
|---|---|---|
| `ContextProviderTests` | Component | a provider's items reach the model · they are journalled per step · a replay does not call the provider · the token limit truncates with a marker · a failure follows `FailRun` or `Continue` · a time limit applies · the store callback fires once per committed step |
| `UntrustedContentTests` | Component | provider content is delimited and cannot alter instructions (adds to WP-2.4) |
| `PromptInjectionFixtureTests` | Security | the fixtures, supplied by a context provider (adds to WP-2.4) |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-security`

**Done when:** exit criterion 2 holds; any framework context provider works unchanged and gains journalling.

*Revised 2026-12-24 (WP-5.3):* as built, in `Prism.Agents.Contexts`; the items are written through `IContextItemStore` when supplied, the providers are told what was said once when the run has completed (design 07 §4 over this plan's once per committed step), and the cases of WP-2.4's classes are in `UntrustedContextTests` and `PromptInjectionContextTests` ([STATUS](STATUS.md), section 4).

---

### WP-5.4 — Long-term memory

**Requirements:** MEM-4, MEM-5; design 07 §5 · **Depends on:** WP-5.3 · **Size:** S

**Code** — `src/Prism.Agents.Abstractions` (`Prism.Agents.Memory`), `src/Prism.Agents`

| Type | Responsibility |
|---|---|
| `MemoryScope` | Whose memory a provider reads and writes: the user, the session, the agent, the tenant. The scope always includes the tenant |
| Memory as a context provider | Long-term memory is an `AIContextProvider` with a declared scope. The runtime ships the contract and the registration, and no vector store: an implementation comes from the Prism-RAG connection (WP-5.8) or from the host (MEM-5) |
| `IUserDataEraser` for memory | A memory provider registers an eraser, so that deleting a user or a tenant reaches what it stored |

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.ArchitectureTests`

| Test class | Tier | Cases |
|---|---|---|
| `LongTermMemoryTests` | Component | a fact stored in one session is recalled in another of the same user · it is not recalled for another user or tenant · each scope · deleting the user removes it |
| `ContextProviderTests` | Component | a memory provider is journalled like any other (adds to WP-5.3) |
| `PackageDependencyRuleTests` | Unit | the core references no vector store and no embedding package (adds to WP-0.4) |

**Coverage:** core thresholds · **Verify:** `test-component`, `architecture`

**Done when:** memory is a provider with a scope, and the core carries no storage for it.

---

### WP-5.5 — The Prism-RAG connection: the package, tenant configuration and identity

**Requirements:** CTX-2, CTX-4, CTX-5, CTX-12; design 07 §6.1 to §6.3 · **Depends on:** WP-5.3, WP-2.6, RAG-1.0 · **Size:** L

**Code** — `src/Prism.Agents.PrismRag` (`Prism.Agents.PrismRag`)

| Type | Responsibility |
|---|---|
| `UsePrismRag` | The composition extension. The package is the only one that references `PrismAI.RAG.Client`; reaching Prism-RAG over MCP instead is a configuration choice that uses `Prism.Agents.Mcp` (ADR-019) |
| `PrismRagConnection` | A tenant's connection: the base address, the workspace or tenant on the other side, credentials as a `SecretReference`, timeouts. Read from the tenant's settings (CTX-4); a tenant with no connection has no knowledge tools and no provider |
| `PrismRagClientFactory` | Clients keyed by tenant, over the guarded HTTP factory, with the API version pinned |
| `IUserTokenProvider` | Supplies the asking user's token for the call. Retrieval runs as the user (CTX-5): with no user token, retrieval is refused, unless the tenant has configured a service identity and the definition allows it |
| `PrismRagContract` | The routes and shapes the package depends on, as recorded contract files, with the version of Prism-RAG's API they were read from |

Extraction: starts from Prism-RAG's `KnowledgeFormatter`, which formats passages for a model. The in-process providers `KnowledgeContextProvider` and `MemoryContextProvider` are not moved: they are reached through WP-5.8's in-process option.

**Tests** — `tests/Prism.Agents.PrismRag.Tests`, `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `PrismRagTenantConfigurationTests` | Component | each tenant uses its own address and credentials · a tenant with no connection gets no knowledge tool · a changed connection applies without a restart · an address the outbound guard blocks is refused |
| `PrismRagIdentityTests` | Component | the user's token is sent · no token refuses retrieval · the service identity is used only where tenant and definition both allow · one user's token is never used for another's run |
| `PrismRagContractTests` | Component | each request the package sends and each response it reads matches the recorded contract (WireMock) · an unknown field is tolerated · a missing required field is a clear error |
| `PackageDependencyRuleTests` | Unit | only this package names `PrismAI.RAG.Client` (adds to WP-0.4) |
| `PrismRagLiveTests` | Live | the contract against a running Prism-RAG: manual, never a gate |

**Coverage:** adapter thresholds · **Verify:** `test-component`, `test-integration`, `architecture`

**Done when:** a tenant can be connected to its Prism-RAG by a setting; every call carries the identity the design requires; the contract files are committed with their source version.

*Revised 2026-12-24 (WP-5.5):* as built, against Prism-RAG's current code and its client `PrismAI.RAG.Client` 0.1.0 from `build/local-feed` (`build.ps1 rag-feed`), to be re-checked at `RAG-1.0` (WP-9.5); the package references the core for `UsePrismRag` on `AgentBuilder`; the contract tests run against an in-process fake that applies the committed contract, not WireMock; a client is made per call over the outbound guard and never shared; the tenant's key is used only for a run with no user, as design 07 §6.3 says; `PrismRagLiveTests` is not built ([STATUS](STATUS.md), sections 2 and 4). *Revised 2026-12-30:* the client is `PrismAI.RAG.Client` 1.0.0 since 2026-12-29, packed from the context layer's code. The committed contract is still the one read on 2026-12-24 from the description of Prism-RAG as first built, with its routes under `/api/v1`; the context layer's description serves its routes under `/rag/v1`. Reading the contract again against it is open (WP-9.5; [STATUS](STATUS.md), section 2, `RAG-1.0`).

---

### WP-5.6 — The retrieval provider and the retrieval tools

**Requirements:** CTX-2, CTX-3, CTX-6, CTX-10; design 07 §6.4, §6.5, §6.8 · **Depends on:** WP-5.5, WP-2.3 · **Size:** L

**Code** — `src/Prism.Agents.PrismRag`

| Type | Responsibility |
|---|---|
| `PrismRagContextProvider` | An `AIContextProvider` that retrieves for the user's latest message before a step and adds the passages as delimited data, within `PassageTokenBudget`. Journalled by WP-5.3 |
| `PrismRagRetrievalOptions` | The retrieval parameters a definition may set: datasets, the number of passages, the retrieval mode, filters, the passage budget, the re-ranking switch (CTX-3). Mapped to the request of Prism-RAG's retrieval route |
| The retrieval tools | `search_knowledge` and the tools of design 07 §6.5: `read_chunks`, `list_datasets`, `list_documents`, `search_metadata`. Ordinary tools through the pipeline, read-only risk, results untrusted |
| Dataset scope | A definition names the datasets it may search, and a tenant may narrow them. A request for a dataset outside the scope is denied before any call, whatever the model asks for (CTX-6) |
| `KnowledgeFailure` | `FailRun` ends the run with `KnowledgeUnavailable`; `Continue` proceeds with a note to the model that knowledge was not available. A timeout, a refusal and an outage are distinguished in the error (CTX-10) |

**Tests** — `tests/Prism.Agents.PrismRag.Tests`, `tests/Prism.Agents.IntegrationTests`, `tests/Prism.Agents.SecurityTests`

| Test class | Tier | Cases |
|---|---|---|
| `PrismRagContextProviderTests` | Component | passages for the latest message reach the model, delimited · the passage budget is honoured · a replayed step retrieves nothing again · no retrieval when there is no user message |
| `PrismRagRetrievalToolsTests` | Component | each tool's descriptor, call and result · each runs through the pipeline with its origin · a tool's result is bounded by the result policy |
| `PrismRagRetrievalOptionsTests` | Unit | each option maps to its request field · defaults · an option the server does not support is reported |
| `PrismRagDatasetScopeTests` | Component | a dataset outside the definition's scope is denied before a call · a tenant's narrower scope wins · the model cannot widen scope through tool arguments |
| `PrismRagUnavailableTests` | Component | timeout, refusal and outage with `FailRun` and with `Continue` · the run ends with `KnowledgeUnavailable` or continues with the note · the timeout bounds the wait |
| `PromptInjectionFixtureTests` | Security | the fixtures, placed in a retrieved passage (adds to WP-2.4) |

**Coverage:** adapter thresholds · **Verify:** `test-component`, `test-integration`, `test-security`

**Done when:** exit criteria 3 and 5 hold; a retrieved passage is never treated as an instruction.

*Revised 2026-12-24 (WP-5.6):* as built, the tools are design 07 §6.5's (`retrieve` in place of `search_knowledge`), over the REST binding alone; the definition's datasets are enumerated in the tools' schemas, so the pipeline refuses another at validation, and the tenant's narrower list is checked before any request; the client retries, not the pipeline ([STATUS](STATUS.md), section 4).

---

### WP-5.7 — Sources and citations

**Requirements:** CTX-7, CTX-8; design 07 §6.6 · **Depends on:** WP-5.6 · **Size:** M

**Code** — `src/Prism.Agents.Abstractions`, `src/Prism.Agents` (`Prism.Agents.Knowledge`), `src/Prism.Agents.PrismRag`

| Type | Responsibility |
|---|---|
| `SourceReference` | A passage that reached the model: a run-local number, the dataset, the document, the chunk, the title, a locator, the score, and the step that retrieved it |
| `SourceRegistry` | Per run, in the journal: assigns stable numbers to passages across steps and across the provider and the tools, and removes duplicates. Survives a resume |
| `RunResult.Sources` | Every passage that reached the model in the run |
| `CitationExtractor`, `RunResult.Citations` | Reads the markers the model was asked to write, maps each to a registered source with the span of the answer it supports, and reports a marker that matches no source as invalid, never as a citation |
| Citation instruction | The text added to the instructions that tells the model how to cite; under the definition's control |

**Tests** — `tests/Prism.Agents.Tests`, `tests/Prism.Agents.PrismRag.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `SourceRegistryTests` | Component | numbers are stable across steps · the same chunk retrieved twice has one number · sources of the provider and of tools share one registry · the registry is the same after a resume · the result lists every source |
| `CitationTests` | Component | markers map to sources with spans · an unknown marker is reported invalid · an answer with no marker has no citation · streaming yields the same citations as the final text |

**Coverage:** core thresholds · **Verify:** `test-component`

**Done when:** exit criterion 4 holds; a caller can show, for each cited sentence, the passage that supports it.

*Revised 2026-12-24 (WP-5.7):* as built, `SourceReference` in `Prism.Agents.Knowledge` of the abstractions; the registry's registrations are context items of their step; a provider hands its sources to the journal with `KnowledgeSources.Attach`; `RunResult.InvalidCitations` reports an invalid marker, which is also removed from the output; the citation instruction is placed with the passages, under `PrismRagRetrievalOptions.Cite` and `.CitationInstruction` ([STATUS](STATUS.md), section 4).

---

### WP-5.8 — Memory through Prism-RAG; telemetry and audit of retrieval

**Requirements:** CTX-9, CTX-11, CTX-13; design 07 §6.7, §6.9, §6.10 · **Depends on:** WP-5.6, WP-3.8 · **Size:** M

**Code** — `src/Prism.Agents.PrismRag`

| Type | Responsibility |
|---|---|
| `PrismRagMemoryProvider` | Long-term memory over Prism-RAG's memory routes, with the `MemoryScope` of WP-5.4, and an `IUserDataEraser` that calls Prism-RAG's deletion for a user (`ITenantAdministration.DeleteUserMemoryAsync`) |
| Telemetry | A span for each retrieval with the tenant, the datasets, the number of passages and the duration; counters and a duration histogram under the suite's names. Query text and passages are captured only when content capture is on (CTX-11) |
| Audit | A `knowledge.retrieve` record for each retrieval: who, which datasets, how many passages, the outcome. No query text and no passage |
| In-process option | Inside a Prism-RAG host, `AddContextProvider` can register Prism-RAG's own `KnowledgeContextProvider` and `MemoryContextProvider` directly, with no HTTP hop (CTX-13). The same journalling, scope and audit apply |

Extraction: starts from Prism-RAG's `PrismRagMemoryProvider`.

**Tests** — `tests/Prism.Agents.PrismRag.Tests`, `tests/Prism.Agents.IntegrationTests`

| Test class | Tier | Cases |
|---|---|---|
| `PrismRagMemoryTests` | Component | store and recall through the memory routes · scope is honoured · deleting a user calls the deletion route · an outage follows the knowledge failure setting |
| `PrismRagTelemetryTests` | Component | each retrieval has its span, counters and audit record · no query text or passage appears with content capture off · the tenant is on each |
| `PrismRagInProcessTests` | Component | Prism-RAG's own providers registered in process are journalled, scoped and audited like the remote ones |
| `LongTermMemoryTests` | Integration | the cases of WP-5.4 against the Prism-RAG memory provider |

**Coverage:** adapter thresholds · **Verify:** `test-component`, `test-integration`

**Done when:** an operator can see every retrieval in traces and in the audit trail without seeing its content; memory through Prism-RAG honours deletion.

*Revised 2026-12-24 (WP-5.8):* as built, deletion is `PrismRagMemoryEraser`, registered by `AddPrismRag`, item by item until Prism-RAG has a route for it (`RAG-FORGET`); `PrismRagInProcessTests` and the integration-tier `LongTermMemoryTests` are not built ([STATUS](STATUS.md), sections 2 and 4).
