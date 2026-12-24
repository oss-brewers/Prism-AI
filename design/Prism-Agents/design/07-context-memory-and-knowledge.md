# 07 — Context, Memory and Knowledge

This document specifies what a model is sent at each step and where each part comes from: the session's history, the strategy that keeps it within the model's context window, the context providers that add knowledge and memory, and the connection to Prism-RAG. It satisfies sections 7.4 and 7.5 of the requirements.

Prism-Agents implements no retrieval, no ranking and no memory store. It uses Agent Framework's extension points for context, and Prism-RAG's public interfaces for knowledge (decision D8).

Code blocks are **contract sketches**: normative for names, shapes and semantics, not implementations.

## 1. What the model is sent

![What a model request is made of: instructions, tool declarations, history after the context strategy, context from providers, and the new input; each part with its source and what is recorded about it](images/context-assembly.svg)

*Figure 1. The parts of one model request, in order.*

| # | Part | Comes from | Recorded in the step's request manifest as |
|---|---|---|---|
| 1 | Instructions | The agent's definition, and standing lines that the engine adds: tool results and context blocks are data, not instructions | A hash, the agent version, and the version of the standing lines. The definition's text is in `agent_versions` ([02](02-domain-and-data-design.md), section 4.2), and a release keeps the text of every version of the standing lines |
| 2 | Tool declarations | The step's tools, in a fixed order ([06](06-tools-and-guardrails.md), section 6) | The names, and a hash of the declarations. The declarations of the agent's own tools are in `agent_versions`. The declaration of a tool that was bound at run time, such as an MCP server's, is kept in the manifest |
| 3 | History | The session's messages, after the context strategy of section 3 | The range of sequence numbers, and the text of anything the strategy wrote or shortened: a summary, or a tool result that it cut |
| 4 | Context | What each context provider supplied (section 4) | The key of each context item |
| 5 | The new input | The run's input at the first step. At later steps the previous step's tool results are already history | The message hashes |

The order keeps the stable parts first, so that a provider's prompt cache can serve them ([05](05-model-gateway.md), section 8). The manifest is what lets a step be reconstructed exactly (OBS-6): `IRunReader.ReconstructStepAsync` reads the manifest and assembles the same request from the stores. What can be read again is recorded by reference, and what cannot is recorded as text.

No part of a tool result or of supplied context is ever placed in part 1 by the framework's own components (SEC-3).

## 2. Sessions and history

Session history is kept in a pluggable store (MEM-1). Agent Framework's extension point for it is `ChatHistoryProvider`.

```csharp
namespace Prism.Agents.Context;

public sealed class StoredChatHistoryProvider : ChatHistoryProvider
{
    public StoredChatHistoryProvider(ISessionStore sessions, IStepCommitBuffer buffer);
    protected override ValueTask<IEnumerable<ChatMessage>> ProvideChatHistoryAsync(InvokingContext context, CancellationToken ct = default);
    protected override ValueTask StoreChatHistoryAsync(InvokedContext context, CancellationToken ct = default);
}
```

| Aspect | Design |
|---|---|
| Reading | `ProvideChatHistoryAsync` reads the session's messages through `ISessionStore`. A segment keeps what it has read, and a later step of the same segment reads only what was appended |
| Writing | `StoreChatHistoryAsync` does not write. It hands the step's request and response messages to the step's commit buffer, and they are stored with the rest of the step in one transaction ([02](02-domain-and-data-design.md), section 6). A step that does not commit leaves no message behind |
| Stores | The in-memory `ISessionStore` and the PostgreSQL one. Both are behind the same provider (STO-2) |
| Where history is not kept | In a provider's own conversation storage. `ChatOptions.ConversationId` is never set, so an agent behaves the same on every provider and a session can move between models |
| The session | `PrismAgentSession : AgentSession` carries the session id and the tenant. A session that the host starts for a user belongs to that user: another user of the same tenant needs the permission `sessions.continue_any` to continue it |
| Authorship | A message records the agent that wrote it. After a handoff the history shows who said what |
| Large parts | An image or a file over 64 KiB is a reference into the file store. The bytes are loaded when a model is called. *Revised 2026-12-24 (STATUS.md, section 4):* as built, the reference is a `HostedFileContent` marked `prism.input_part`, loaded by the budget client, the last of Prism-Agents' decorators; a file that is gone reaches the model as a text that says so (design 04, section 9.2) |

Prism-RAG's `ConversationHistoryProvider` reads from its Conversations tables and stores nothing through the provider. `StoredChatHistoryProvider` replaces it, because Prism-Agents owns its session store.

*Revised 2026-12-24 (WP-5.1):* as built, `StoredChatHistoryProvider` is internal, in `Prism.Agents.Sessions`, made by the stepper for each step with the messages the segment has read; each message it returns carries its sequence (`prism.seq`), so that the request manifest can name the range a strategy kept. A message is stored in the form of `SessionMessageCodec` (`Prism.Agents.Storage`): the framework's serialisation with a property `format_version`; a message of a later format is refused with `session.format_unsupported`. A conversation identifier that a response carried is removed before the next request (`ContextStrategyChatClient`). The rules of a session are checked at admission: an expired session (`expires_at`, from `Prism:Agents:Sessions:Retention` until a tenant has a retention) is refused with `session.expired`; another user's needs `sessions.continue_any`; one run at a time advances a session, and a start on a session that another run holds is refused with `session.busy` or waits for that run to end, as `RunRequest.WhenSessionBusy` says. That check reads the session's runs before the creation, and the store checks again in the transaction that creates the run (`NewRun.ExclusiveSession`, `RunAdmissionOutcome.SessionBusy`; on PostgreSQL `prism_agents.claim_session`, `V0006__session_claim.sql`), so that of two starts on one session in the same instant one alone is created *(revised 2026-12-24, the integration pass; [STATUS](../implementation/STATUS.md), section 4)*.

## 3. Context strategies

A long session eventually exceeds the model's context window. The framework detects that and applies a configurable strategy (MEM-2).

**The abstraction.** A context strategy is an `IChatReducer` of `Microsoft.Extensions.AI`:

```csharp
Task<IEnumerable<ChatMessage>> ReduceAsync(IEnumerable<ChatMessage> messages, CancellationToken cancellationToken);
```

Prism-Agents defines no interface of its own for this, because a stable one exists (PLT-2). A developer supplies a strategy by implementing it.

**When it runs.** `ContextStrategyChatClient` sits beneath the step journal ([04](04-agent-runtime.md), section 5.2). Before each model call it estimates the request with `ITokenCounter`. When the estimate passes a share of the usable window — 80% of the context window less the maximum output — it applies the strategy to the history, and to nothing else.

**Built-in strategies.**

| `ContextStrategies.` | Does | Built on |
|---|---|---|
| `DropOldest(keepTurns)` | Keeps the most recent turns | The framework's sliding-window strategy |
| `Summarize(model)` | Replaces the oldest turns with a summary written by a model | The framework's summarisation strategy |
| `Automatic(model)` — the default for an agent with tools | Shortens old tool results, then summarises the oldest turns, then keeps a window, then truncates | The framework's pipeline strategy, as Prism-RAG composes it |
| `None` | Refuses a request that does not fit, with `context.window_exceeded` | The extracted `ContextWindowGuard` |

The framework's compaction strategies ship in a stable package and are marked experimental (the diagnostic `MAAI001`). They are reached through one adapter file, `FrameworkCompaction.cs`, which converts each to an `IChatReducer` with the framework's `AsChatReducer` and holds the one suppression. No public type of Prism-Agents mentions them, so a change to them in a later framework version changes that file and nothing else. This is Prism-RAG's `CompactionSelector`, moved.

**What no strategy may do (MEM-3).** After every strategy, built-in or supplied, `ContextStrategyChatClient` checks the result:

| Check | Why |
|---|---|
| Every function call has its result in the list, and every result has its call | A provider rejects a request with one and not the other, and a model shown a call without its result repeats it |
| A call's results follow the message that made the call | As above |
| The most recent user message is present | A strategy that drops the question leaves nothing to answer |

The instructions cannot be removed, because a strategy never sees them: they travel in `ChatOptions.Instructions`, not in the message list. A result that fails a check is discarded. The built-in window strategy, which removes whole turns and therefore cannot split a pair, is applied in its place, and a `context.strategy_rejected` warning is logged and counted. A faulty strategy degrades to a safe one; it does not break a run.

| Other rules | |
|---|---|
| The stored history is not rewritten | A strategy shapes what one request carries. The session keeps every message until retention removes it |
| A summary is made once | The session's state keeps the summary and the sequence number it covers. Later steps start from it |
| A summary is a model call | It goes through the gateway, under the run's budget, attributed to the strategy |

*Revised 2026-12-24 (WP-5.2):* as built, the strategies are in `Prism.Agents.Contexts` (a namespace `Prism.Agents.Context` would hide the name `Context` in every file under `Prism.Agents`). `Automatic()` is the default of every agent, and summarises only where a model is named. The built-in strategies keep the latest turn, from the most recent user message, whole and reduce what comes before it: the framework's token-driven strategies keep their most recent groups, which need not hold the question. A strategy's result that fails the check is discarded and the window of whole turns applied, as above; the step fails with `context.integrity_violated` only when that window cannot make the history whole. With an estimated token count the guard keeps a margin of a tenth of the usable window. A summary is written for each request that needs one: keeping it in the session's state is not built yet ([STATUS](../implementation/STATUS.md), section 4).

## 4. Context providers

An agent accepts any Agent Framework `AIContextProvider` (CTX-1). Retrieval reaches an agent through context providers and tools, and in no other way. Prism-RAG is the first source (section 6); a connection to another source is a separate package that supplies a provider, tools or both (MEM-5).

```csharp
agent.AddContextProvider(provider, ContextCadence.Run);       // the default: asked once per run
agent.AddContextProvider(provider, ContextCadence.Step);      // asked before every model call
```

Each provider is wrapped in a `JournalledContextProvider`, which is what makes supplied context durable and uniform.

| Cadence | The provider is asked | Later steps, and a replayed step |
|---|---|---|
| `Run` | At the first step, for the run's input | Read the context item that was recorded. The provider is not asked again, so the model sees the same passages at every step of the run, and a resumed run retrieves nothing twice |
| `Step` | Before every model call | A replayed step reads its own item |

| What CTX-1 asks | How |
|---|---|
| It counts against the token budget | Supplied context is part of the request that the budget reserves for. A provider also has its own allowance, `MaxTokens`, and is asked to stay within it |
| It is recorded with its source | The context item holds the content, a hash, and the source of each passage (SEC-3). `context.supplied` carries the sources |
| It passes the redaction step | Before the item is stored, and before any of it is exported as telemetry (SEC-8) |
| It appears in traces | A span per provider call, with the provider, the number of items and their tokens. Content only where content capture is on (OBS-4) |
| It is data | Messages from a provider are placed as context blocks, delimited, after the history. They are not added to the instructions |

| Further rules | |
|---|---|
| The storing side | A provider's `StoreAIContextAsync` is called once, when the run has ended, with the run's messages. That is where a memory provider writes. After a restart it can be called again for the same run, so a provider keys what it writes by the run id |
| A provider that fails | Each registration says `FailRun`, the default, or `Continue`. With `Continue` the run goes on without that provider's context, and the result and the trace say so |
| A provider that takes too long | Has a timeout, 10 seconds by default |
| Tools from a provider | `AIContext.Tools` may add tools. Each must be a registered tool that the agent's tenant may use, or it is dropped (SEC-2) |
| Provider state | Lives in `AgentSession.StateBag`, under the provider's state keys, and is stored with the session |

*Revised 2026-12-24 (WP-5.3):* as built, a context item is written when its provider has supplied it, before the model is called, through `IContextItemStore` (keyed by run, step and provider key; the first is kept), and the step commit writes none: a step entered again reads its item, and a provider of cadence `Run` is read by every later step. A provider's key is its options' `Key` or its type's name. What it supplies, instructions included, is one user message after the history, `<context source="key">…</context>`, recorded with its estimated tokens; a contribution beyond `MaxTokens` is cut with a marker. Its tools are dropped and their names recorded, since a tool from a provider cannot be journalled. A provider is asked with the run's own messages as the call's messages and earlier runs' as history. Two providers whose state keys collide are refused when the agent is built. The constructors of the framework's provider contexts are marked for evaluation in Agent Framework 1.29, so a second adapter file, `FrameworkContext.cs`, holds their suppression.

## 5. Long-term memory

Long-term memory persists across sessions, is scoped by tenant, user and agent, and reaches the agent through context providers (MEM-4).

| Aspect | Design |
|---|---|
| Shape | A memory provider is an `AIContextProvider`. Before a model is called it supplies the items that match the current message. After the run it sends the exchange for storage |
| Scope | The provider is given a `MemoryScope` of tenant, user and agent from the run context. It never chooses the scope itself |
| Store | Prism-Agents ships no memory store. The first implementation is Prism-RAG's memory (section 6.7). Another source is a separate package |
| Erasure | A memory provider also implements `IUserDataEraser`, so that deleting a user's memory removes it wherever it is held (MEM-6) |

```csharp
public interface IUserDataEraser
{
    ValueTask EraseAsync(TenantId tenant, string userId, CancellationToken ct);
    ValueTask EraseTenantAsync(TenantId tenant, CancellationToken ct);            // when the tenant itself is deleted (TEN-8)
}
```

*Revised 2026-12-24 (WP-5.4):* as built (`Prism.Agents.Memory`), a memory provider derives `MemoryContextProvider`, an `AIContextProvider` that is also an `IUserDataEraser`, with a declared `MemoryScopeLevel`: `User` (tenant, agent and user), `Session`, `Agent` or `Tenant`. The runtime hands every provider an agent that answers `MemoryScope.Of(agent)` with the run's scope, and the base class narrows it to its level; at a level that needs a user, a run without one is served nothing. `AgentBuilder.AddMemory` registers it as a context provider asked before every model call, and `AddMemoryProvider` registers it as an eraser. `IUserDataEraser.EraseAsync` takes a `UserId`.

## 6. The Prism-RAG connection

Prism-RAG's context layer gives an agent passages retrieved from a tenant's documents, each with its source, and memory. The connection is required for version 1.0, and it reaches Prism-RAG over its public REST API and its MCP server (decision D8).

### 6.1 The package

| Aspect | Design |
|---|---|
| Package | `PrismAI.Agents.PrismRag`. The core does not depend on it, and Prism-Agents works without it (CTX-12) |
| Dependencies | Prism-RAG's .NET client, `PrismAI.RAG.Client`, which is generated from its OpenAPI description. `PrismAI.Agents.Mcp` for the MCP binding of section 6.5 |
| Versions | The package states the range of Prism-RAG API versions it supports. A contract test checks every operation the package calls against Prism-RAG's published description, and fails when one is missing or has changed shape |
| What it needs of Prism-RAG | The retrieval routes, the memory routes and the MCP server, in a released version. Seam S2 of the suite architecture waits on that release |

```csharp
agent.UsePrismRag(rag => rag
    .Retrieve(options => options with { Datasets = ["policies", "contracts"], TopN = 8 })   // the context provider
    .WithRetrievalTools()                                                                  // the model may also search when it chooses
    .WithMemory("support-memory"));
```

A developer can use either way of retrieving, or both (CTX-2).

*Revised 2026-12-24 (WP-5.5):* as built, the package is `Prism.Agents.PrismRag`, added to a host with `AddPrismRag()` (`Prism:Agents:PrismRag`) and to an agent with `UsePrismRag(rag => rag.Retrieve(…).WithRetrievalTools().WithMemory("support-memory"))`; it references the core as well as the abstractions. The routes and shapes it depends on are the committed contract `Contract/prism-rag-v1.contract.json`, read from Prism-RAG's API 1.0.0 (`PrismRagContract`), supported range `>=1.0.0 <2.0.0`.

### 6.2 Tenant configuration (CTX-4)

Each tenant has its own Prism-RAG endpoint, workspace and credential, in its settings:

```json
{ "prismRag": { "endpoint": "https://rag.example.com", "workspace": "018f…", "credential": "secret:tenants/acme/prism-rag" } }
```

| Rule | Detail |
|---|---|
| The credential | A reference. The secret provider holds the key, and it is fetched when a client is built, as model credentials are ([05](05-model-gateway.md), section 7) |
| A run uses its own tenant's configuration | The client is made from the run's tenant settings and is cached under that tenant. There is no path from a run to another tenant's configuration (TEN-7) |
| The endpoint | Comes from tenant settings, so it passes the outbound guard, over TLS (SEC-11) |
| In the suite | A Prism-Agents tenant is a Prism-RAG workspace. The workspace id is the tenant id |

*Revised 2026-12-24 (WP-5.5):* as built, the setting is `TenantSettings.PrismRag` (`Endpoint`, `Workspace`, `Credential`, `AllowServiceIdentity`, `Datasets`, `Timeout`), read for each call. A client is made for one call over the outbound guard's handler and disposed of, so none is shared between tenants or users. A request's `UserTokens["prism-rag"]` is held in memory by `IRunTokens` while the run is in the process that received it; the tenant's key serves only a run with no user, where the tenant's settings and the definition (`PrismRagRetrievalOptions.AllowServiceIdentity`) both allow it.

### 6.3 Whose identity retrieval runs under (CTX-5)

| The host supplies | Retrieval runs as | Effect |
|---|---|---|
| The end user's Prism-RAG access token, as `RunRequest.UserTokens["prism-rag"]` | That user | Prism-RAG's dataset permissions and document access lists apply |
| Nothing | The tenant's API key | The key's own scope applies |

| Rule | Detail |
|---|---|
| The audit record says which | `knowledge.retrieve` carries `identity: user` or `identity: tenant_key` |
| The binding follows the identity | A run that retrieves as a user uses the REST binding for its retrieval tools, whatever binding the agent names, because Prism-RAG's MCP endpoint takes a key and not a user's token (section 6.5). An agent that requires the user's identity and allows only the MCP binding is refused when it is built |
| A token is never stored | It is held in memory for the segment that received it. It is in no journal, checkpoint or event |
| A durable run that resumes later | Has no token. `IUserTokenProvider`, which the host implements, is asked for a fresh one for the run's user. A run that began as a user and can get no token fails its retrieval. It does not fall back to the tenant's key, which could see more than the user may |

```csharp
public interface IUserTokenProvider
{
    ValueTask<string?> GetTokenAsync(TenantId tenant, RunPrincipal user, string audience, CancellationToken ct);
}
```

### 6.4 The context provider (CTX-2, CTX-3)

`PrismRagContextProvider : AIContextProvider` retrieves passages for the current message before the model is called.

```csharp
public sealed record PrismRagRetrievalOptions
{
    public required IReadOnlyList<string> Datasets { get; init; }
    public int? TopN { get; init; }
    public double? SimilarityThreshold { get; init; }
    public double? KeywordWeight { get; init; }
    public string? RerankModel { get; init; }
    public JsonElement? MetadataCondition { get; init; }
    public IReadOnlyList<string>? CrossLanguages { get; init; }
    public int PassageTokenBudget { get; init; } = 4_000;
    public bool Cite { get; init; } = true;
    public KnowledgeFailure OnUnavailable { get; init; } = KnowledgeFailure.FailRun;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);
}
```

| Step | What happens |
|---|---|
| 1 | The provider sends the user's message and the options to Prism-RAG's retrieval route. Every option but the last four is passed on as it is: Prism-Agents does no retrieval and no ranking of its own |
| 2 | It fits the passages into `PassageTokenBudget`, in the order Prism-RAG ranked them, and drops what does not fit |
| 3 | It numbers each passage in the run's source registry (section 6.6) and returns them as one delimited context block, with the instruction to cite by number |
| 4 | The wrapper of section 4 records the block and the sources as a context item |

Its cadence is `Run`: it retrieves for the run's input, once.

### 6.5 Retrieval tools (CTX-2, CTX-6)

The model can also search when it chooses to. The tools are the five that Prism-RAG's MCP server offers.

| Tool | Does | Risk |
|---|---|---|
| `retrieve` | Ranked passages for a question, from named datasets | read-only |
| `read_chunks` | The text of named chunks, with neighbours, in reading order | read-only |
| `list_datasets` | The datasets available to the agent | read-only |
| `list_documents` | The documents of a dataset, with their status | read-only |
| `search_metadata` | The documents that match metadata conditions | read-only |

| Binding | How | When |
|---|---|---|
| REST, the default | The tools are `AIFunction`s in this package that call the REST API through the client | Always possible. Needed for retrieval as the end user, because the REST API accepts a user's token |
| MCP | The tools come from Prism-RAG's own MCP endpoint, through `PrismAI.Agents.Mcp` | Where the tenant's API key is the identity, and a deployment prefers that Prism-RAG define the tools |

**Only the configured datasets (CTX-6).** In both bindings each tool is wrapped. An argument that names a dataset outside the agent's list is refused at validation, and the model is told which datasets it has. `list_datasets` returns the configured datasets and no others. `read_chunks` names documents and chunks, not datasets, so its arguments alone cannot be judged: the wrapper accepts a document only if an earlier call of the same run returned it from a configured dataset, as a passage of `retrieve` or a row of `list_documents` or `search_metadata`. The source registry holds those, and any other document is refused. The wrapper is in Prism-Agents, so the limit holds even where Prism-RAG's key could read more.

Each passage that a tool returns joins the source registry, so the model cites a passage the same way wherever it came from.

*Revised 2026-12-24 (WP-5.6):* as built, the REST binding alone; the MCP binding and the build-time refusal of an MCP-only agent that needs the user's identity wait for tenant-registered MCP servers. The definition's datasets are enumerated in the tools' schemas, so validation refuses another; the tenant's narrower list is checked by the tool before any request. Over REST, `search_metadata` compares the documents' metadata in Prism-Agents and `read_chunks` reads a range in reading order, until Prism-RAG has routes for them ([STATUS](../implementation/STATUS.md), section 2, `RAG-META`). A tenant with no connection is still offered the tools, which answer that knowledge is not connected.

### 6.6 Sources and citations (CTX-7, CTX-8)

```csharp
public sealed record SourceReference(int Number, string Dataset, string Document, string? DocumentName, string Chunk,
    IReadOnlyList<int> Pages, JsonElement? Positions, double Score, Uri? Url);
```

| Aspect | Design |
|---|---|
| What is kept | Everything Prism-RAG returns about where a passage came from: dataset, document, chunk, pages or positions, and score (CTX-7) |
| The registry | One per run. It gives each passage a number that is unique in the run, whether the context provider or a tool supplied it |
| The result | `RunResult.Sources` lists the sources supplied at each step |
| Citing | Passages are given to the model numbered, with instructions to cite as `[n]` |
| Checking | When the run ends, every marker in the answer is looked up in the registry. A marker that names a passage not supplied in this run is removed from the answer |
| Structured citations | `RunResult.Citations`: each remaining marker, its place in the answer and its source (CTX-8) |

Prism-RAG's own citation attribution, which matches sentences to passages after the fact, stays in Prism-RAG. This design checks markers and does not infer them.

*Revised 2026-12-24 (WP-5.7):* as built, `SourceReference` also carries the step that first supplied a passage and what supplied it (`Step`, `Origin`). The registry (`ISourceRegistry`, opened for a step by `ISourceRegistries`) keeps each registration as a context item of its step, keyed `$sources:<origin>:<key>`, so its numbers are the same after a restart; a provider reaches it as a service of the agent it is handed, and hands the sources of what it supplies to the journal by attaching them to its message (`KnowledgeSources.Attach`). `RunResult.InvalidCitations` reports each marker removed. Markers are checked only in a run that was given a passage. The instruction to cite is placed with the passages, never in the agent's instructions.

### 6.7 Memory (CTX-9)

`PrismRagMemoryProvider : AIContextProvider, IUserDataEraser` makes a Prism-RAG memory serve as an agent's long-term memory.

| Moment | What it does |
|---|---|
| Before the model is called | Searches the configured memory for items that match the current message, scoped to the run's user and agent, and supplies them |
| After the run | Sends the exchange to Prism-RAG for storage. Prism-RAG extracts what it keeps |
| On deletion of a user's memory | Calls Prism-RAG's forget operation for that user (MEM-6) |

### 6.8 When Prism-RAG cannot be reached (CTX-10)

| Rule | Detail |
|---|---|
| Timeout | Every call has one: 10 seconds by default |
| Retry | The policy of a read-only tool: two more attempts on a transient failure ([06](06-tools-and-guardrails.md), section 4.2) |
| `KnowledgeFailure.FailRun`, the default | The run ends failed, `knowledge.unavailable`. An agent that was built to answer from documents does not answer without them |
| `KnowledgeFailure.Continue` | The run continues without the passages. The result's sources for that step say that knowledge was unavailable, and the trace span is marked |
| A retrieval tool | Returns an error result, as any tool does. The model can try again or say that it could not look |

### 6.9 Telemetry and audit (CTX-11)

| Signal | Content |
|---|---|
| A trace span for each retrieval | Tenant, the identity used, the datasets, the number of passages, the duration |
| An audit record, `knowledge.retrieve` | The same, with the run and the hash of the query |
| Passage text | Only where content capture is on (OBS-4) |
| The trace context | `traceparent` is sent on every call to Prism-RAG, over REST and MCP, so that its spans join the run's trace |

### 6.10 Inside a Prism-RAG host (CTX-13)

When Prism-Agents runs inside Prism-RAG, as it will once Prism-RAG's assistants run on it, there is no network between them. Prism-RAG's own `KnowledgeContextProvider` and `MemoryContextProvider` are `AIContextProvider`s, and are attached to an agent directly with `AddContextProvider`. They get the journal, the budget and the audit of section 4 like any provider. This is a Could, and needs nothing from this package.

### 6.11 What is in scope

Retrieval and memory are in scope, as open question 2 of the requirements assumes. Attachments and prompt variables stay in Prism-RAG: they belong to its assistants, and an agent defined in code has its own instructions and its own files.

## 7. Deletion and isolation

| Requirement | Design |
|---|---|
| MEM-6: deleting a session | [02](02-domain-and-data-design.md), section 10: messages, state, runs with their journals and context items, files, and the run host's records. Audit records remain |
| MEM-6: deleting a user's memory | Every registered `IUserDataEraser` is called. `ITenantAdministration.DeleteUserMemoryAsync` runs it as an operation that survives a restart, and audits it |
| MEM-7: one tenant cannot read another's data | Every store call names the tenant, and the database enforces it ([09](09-tenancy-security-and-audit.md), section 4). A context provider is given its scope from the run and has no way to ask for another. Clients and caches are keyed by tenant |

## 8. What is extracted

| Part | In Prism-RAG | In Prism-Agents |
|---|---|---|
| History provider | `ConversationHistoryProvider`, over the Conversations tables | Replaced by `StoredChatHistoryProvider`, over the session store |
| Strategy selection | `CompactionSelector`, `ContextWindowGuard` | Move, behind `IChatReducer` |
| The check on a strategy's result | None | New (MEM-3) |
| Recording what a provider supplied | A run source collector, for citations | New, for every provider: `JournalledContextProvider` |
| Knowledge retrieval | `KnowledgeContextProvider`, in process, over the retrieval service | Stays in Prism-RAG. Prism-Agents reaches it over the API, or attaches it in process |
| Passage formatting | `KnowledgeFormatter`: source blocks after a line that calls them reference material | The pattern is reused for context blocks |
| Citation attribution | In Prism-RAG's Retrieval module | Stays. Prism-Agents checks markers only |
| Memory | `MemoryContextProvider`, in process | Stays. `PrismRagMemoryProvider` is its counterpart over the API |
