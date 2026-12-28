# Host interfaces

**Level:** Advanced · **Status:** Available now — the five interfaces and their defaults (C2, C3.4, C5.7, C6.2, C6.3), and the `PrismRagBuilder` methods that replace them (C6.6)

## In short

A plugin fills a port of Prism-RAG with infrastructure: a search store, a queue, a parser. A **host interface** is different: it is filled by the application Prism-RAG runs in, because the answer belongs to that application. Who may do what, how a source's user names map to the organisation's identities, where audit records go, which agent does agentic retrieval and which sandbox runs a skill's script are questions for the host. Each interface has a default, so Prism-RAG runs alone; a host that has a better answer gives its own implementation through `PrismRagBuilder` when it calls `AddPrismRag`.

| Interface | Asked | Default | Replace with |
|---|---|---|---|
| `IKnowledgeAuthorizer` | May this caller do this to this resource? Which rows of a list may it read? | The Access module's grants (`GrantsAuthorizer`) | `UseAuthorizer<T>()` |
| `IPrincipalDirectory` | Which of the tenant's subjects and groups are the principals a source reported on a document? | The source's names, passed through unchanged (`IdentityDirectory`) | `UsePrincipalDirectory<T>()` |
| `IKnowledgeAuditSink` | Where does an audit record go? | The log (`LoggingAuditSink`) | `UseAuditSink<T>()` |
| `IAgenticRetriever` | Which agent searches, reads and navigates the datasets for the strategy `agentic`? | None: the strategy is unavailable | `UseAgenticRetriever<T>()` |
| `ISkillScriptRunner` | Which sandbox runs a skill's script that a template uses as a step? | None: such a template is refused | `UseSkillScriptRunner<T>()` |

The interfaces are in `PrismRag.Abstractions.Hosting` ([`Hosting.cs`](../../src/BuildingBlocks/PrismRag.Abstractions/Hosting/Hosting.cs)); the builder is in [`PrismRagServer.cs`](../../src/Server/PrismRag.Server/PrismRagServer.cs).

## Supplying one

```csharp
builder.AddPrismRag(rag => rag
    .UsePlugins()
    .UseAuthorizer<MyAuthorizer>()
    .UsePrincipalDirectory<MyDirectory>()
    .UseAuditSink<MyAuditSink>()
    .UseAgenticRetriever<MyAgenticRetriever>()
    .UseSkillScriptRunner<MySandboxRunner>());
```

Each `Use…<T>()` removes every registration of the interface that Prism-RAG made and registers `T` in its place, with the lifetime the default had (scoped for the authoriser, singleton for the directory and the audit sink; scoped when there was no default). The replacements are applied at the end of `AddPrismRag`, after the modules registered their defaults. [Embedding Prism-RAG in a host](../guide/embedding-in-a-host.md) shows the whole composition.

In the suite's host, `AddPrismRag` is called once beside the other components: Prism-Agents' Prism-RAG connection supplies `UseAgenticRetriever` and `UseSkillScriptRunner`, an adapter over Prism-Agents' audit writer supplies `UseAuditSink`, and Prism AI Studio supplies `UsePrincipalDirectory`. Those adapters belong to the other components, and are not part of this repository.

## `IKnowledgeAuthorizer`

Decides what the caller may do on the knowledge side.

| Member | Purpose |
|---|---|
| `DecideAsync(Permission, ResourceRef, string? scope, …)` | The decision, telling *forbidden* from *not found* (a caller who may not read a resource does not learn it exists), with the key scope the endpoint requires |
| `CanAsync(Permission, ResourceRef, …)`, `EnsureAsync(…)` | A yes or no; success or the error to answer with |
| `FilterReadable<T>(IQueryable<T>)`, `FilterReadableAsync<T>(…)` | The rows of a list query the caller may read: their own, those shared with the tenant, and those granted to the caller or a group of theirs |

**Default.** `GrantsAuthorizer` decides by the caller's permissions (`rag.<resource>.<action>`, from the token's claims or the role map, or from the API key) and the grants on datasets, memories and templates (`PUT /rag/v1/grants`). See [Access and API keys](../guide/access-and-api-keys.md).

**Replace it** when the host already has a policy engine and Prism-RAG's resources should be decided by it. The document access lists are not the authoriser's: they are applied inside the retrieval pipeline, on every path, whatever authoriser decides the resource.

## `IPrincipalDirectory`

`ResolveAsync(TenantId tenant, IReadOnlyCollection<string> sourcePrincipals, …)` returns the tenant's access principals for the principals a connector reported on an item: an e-mail address, a group of the source.

**Default.** The names are passed through unchanged. Access lists then work where the source's names equal the identity provider's subjects and groups, as they often do for a directory both share. A principal that grants nobody is counted as `unmapped` on the sync run.

**Replace it** when the source's names differ from the subjects and groups in callers' tokens, so that a document shared with `jane@example.org` in SharePoint is readable by the caller whose subject is Jane's.

## `IKnowledgeAuditSink`

`WriteAsync(KnowledgeAuditRecord record, …)`. A record in the suite's shape: tenant, actor kind and subject, action (such as `dataset.sharing_change`), target, outcome, time, trace, run and source address, and a flat map of details. A record carries no content and no secret.

Code that audits calls `IAuditRecorder`, never the sink: the record goes to the outbox as a message of kind `audit`, and the dispatcher delivers it to the sink in order for a tenant, retrying until the sink accepts. A sink therefore sees each record at least once and should be idempotent.

**Default.** `LoggingAuditSink` writes each record to the log. **Replace it** to send records to the host's audit store.

## `IAgenticRetriever`

`RetrieveAsync(AgenticRequest request, …)` returns an `AgenticResult`: the passages read and relied on, best first; an answer with markers that cite them, when one was wanted; whether limits or the deadline ended it early; and a trace.

| `AgenticRequest` | Meaning |
|---|---|
| `Question`, `History` | What was asked, and the conversation before it |
| `Principal` | The caller, under whom every tool runs: access is applied by each tool, not by the retriever |
| `Datasets` | The datasets in scope, after the read rule |
| `Effort` | `low`, `medium`, `high` or `ultra`: the limits of the run on model calls, tool calls, tokens and time, which the retriever enforces |
| `WantAnswer`, `AllowWebSearch`, `Deadline`, `RunId`, `SessionId` | Whether to answer; whether the web may be searched; when it must end; the trace |

Prism-RAG builds no agent. The retriever is expected to use the retrieval toolset (the `/rag/v1/tools/…` routes, the MCP server or the same services in process), so that its passages carry handles that `POST /rag/v1/citations:attribute` accepts. An answer it returns is kept by the answer service without another model call, and only its markers are attributed.

**Default.** None. The strategy `agentic` is then unavailable: a request answers `409 strategy.unavailable` with the reason, `GET /rag/v1/catalog/strategies` lists it as unavailable, and `GET /rag/v1/catalog/capabilities` reports `host.agenticRetriever: false`. The toolset itself is always there. `ScriptedAgenticRetriever` in `tests/PrismRag.Conformance` stands in for a host's retriever in tests. See [Retrieval strategies](../guide/retrieval-strategies.md).

## `ISkillScriptRunner`

`RunAsync(SkillScriptRequest request, …)`: runs the script at `Path` (under `scripts/`) of a skill version, giving it `Input` as one JSON value on standard input and answering the JSON value it writes on standard output; a non-zero exit is a failure. `OpenFile` opens the version's files read-only; `Timeout` is 30 seconds by default.

A runner is expected to run the script in a sandbox: no network, the skill's files mounted read-only, the host's limits. A step that uses a script is cached by its input, the skill version and the script's content hash.

**Default.** None: Prism-RAG ships no runner and runs no user- or model-written code. A template that uses a script as a step is refused at validation (`TPL-405`), and `GET /rag/v1/catalog/capabilities` reports `host.skillScripts: false`. Skills without scripts, and the instructions and resources of any skill, work without a runner. See [Templates and skills](../guide/templates-and-skills.md).

## The caller in process

A host that calls Prism-RAG's services directly, rather than over HTTP, opens a scope for the caller first: `using var scope = KnowledgeScope.Begin(principal);`. Every service reads the innermost scope before the request's caller, so a retrieval, an answer or a memory write made this way applies the same access as the routes. A principal that carries only permissions takes its role from them. Background jobs open a system scope in their tenant (`KnowledgeScope.BeginSystem`), with a reason that is audited.

## Related

- [Embedding Prism-RAG in a host](../guide/embedding-in-a-host.md), [Access and API keys](../guide/access-and-api-keys.md), [Retrieval strategies](../guide/retrieval-strategies.md), [Templates and skills](../guide/templates-and-skills.md)
- [The plugin model](README.md), [Port reference](port-reference.md)
- Specification: [L01 — Contracts](../../../design/low-level-design/L01-contracts.md), section 6; [L09 — Access and security](../../../design/low-level-design/L09-access-and-security.md); [L11 — Hosting and operations](../../../design/low-level-design/L11-hosting-and-operations.md), section 2
