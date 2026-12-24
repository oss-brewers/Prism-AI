# Knowledge with Prism-RAG

`PrismAI.Agents.PrismRag` connects agents to Prism-RAG, the suite's retrieval service: passages from a tenant's documents given to the model
before it answers, retrieval tools the model can use itself, long-term memory, and numbered sources with checked citations. Retrieval always
runs **as the user who asked**, with their own Prism-RAG token, so an agent never shows a user a document Prism-RAG would not show them.

## Setting it up

Add the connection and say, in the agent's definition, what it retrieves:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Knowledge.cs#register -->
```csharp
builder.Services.AddPrismAgents(builder.Configuration)
    .AddPrismRag(builder.Configuration)
    .AddAgent("policies", agent => agent
        .WithInstructions("You answer questions about the company's policies from the passages you are given, and cite them.")
        .UseModel("anthropic/claude-sonnet-5-5")
        .UsePrismRag(rag => rag.Retrieve(o => o with
        {
            Datasets = ["policies"],
            TopN = 6,
            PassageTokenBudget = 3_000,
            OnUnavailable = KnowledgeFailure.FailRun,
        })));
```

Each tenant is connected to its own Prism-RAG workspace by its settings. The credential is the name of a secret, which your secret provider
resolves in the tenant's scope; the key itself is never stored in the settings:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Knowledge.cs#connect-tenant -->
```csharp
// The tenant's administrator (settings.write) connects the tenant to its Prism-RAG workspace.
var tenant = new TenantId("acme");
var current = await tenants.ReadSettingsAsync(admin, tenant, null, ct);
await tenants.UpdateSettingsAsync(admin, tenant, (current?.Settings ?? new TenantSettings()) with
{
    PrismRag = new PrismRagSettings
    {
        Endpoint = new Uri("https://rag.acme.example"),
        Workspace = "acme",
        Credential = "acme-prism-rag-key",   // the name of a secret, never the key itself
    },
}, current?.Version ?? 0, ct);
```

A tenant's administrator can narrow an agent's datasets for the tenant, never widen them ([tenancy](../security/tenancy.md)). The
connection's own settings — retries, time limit, the longest passage — are under `Prism:Agents:PrismRag`
([the configuration reference](../operations/configuration.md)).

## Asking

The run carries the user's Prism-RAG token, under the audience `PrismRagConnection.Audience`. The answer comes with its sources and
citations:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Knowledge.cs#ask -->
```csharp
var result = await runner.RunAsync(new RunRequest
{
    Agent = "policies",
    Input = [new(ChatRole.User, "How long do refunds take?")],
    User = new RunPrincipal(new UserId("ann")),
    // Retrieval runs as Ann, with her own Prism-RAG token: she sees only what Prism-RAG lets her see.
    UserTokens = new Dictionary<string, string> { [PrismRagConnection.Audience] = userToken },
}, ct);

Console.WriteLine(result.Output);
foreach (var citation in result.Citations)
{
    Console.WriteLine($"[{citation.Number}] {citation.Source.DocumentName}");
}
```

- `RunResult.Sources` are the passages the model was given, numbered.
- `RunResult.Citations` are the markers in the answer, such as `[2]`, each resolved to its passage and the part of the answer it supports.
- A marker that names no passage the run was given is not a citation: it is removed from the output and listed in
  `RunResult.InvalidCitations`.

Retrieval runs as the run's user, with that user's Prism-RAG token: the one the run's request carried, or else the one your host's
`IUserTokenProvider` gives. A run with a user and no token is refused; it never falls back to the tenant's key, which could see more than the
user may. A run with no user is refused too, unless the agent's options set `AllowServiceIdentity`, the tenant's settings allow it, and the
tenant names a credential; then it retrieves under the tenant's key. A refused retrieval is a failure like an unreachable Prism-RAG:
`OnUnavailable` decides whether the run ends with `knowledge.unavailable` or goes on without the passages.

## Retrieval options

| Option | Default |
|---|---|
| `Datasets` | Required: the datasets the agent may search, and no others |
| `TopN`, `SimilarityThreshold`, `KeywordWeight`, `RerankModel`, `MetadataCondition`, `CrossLanguages` | Prism-RAG's own defaults |
| `PassageTokenBudget` | 4,000 tokens of passages; those that do not fit are dropped, in Prism-RAG's order |
| `Cite`, `CitationInstruction` | The model is asked to cite passages by number, with an instruction placed beside the passages |
| `OnUnavailable` | `KnowledgeFailure.FailRun`: the run ends with `knowledge.unavailable`. `Continue`: it goes on without the passages, and the step's record says so |
| `Timeout` | 10 seconds |
| `AllowServiceIdentity` | `false` |

## Retrieval tools and memory

Instead of, or as well as, retrieving before the model is called, the model can be given tools to search itself — `retrieve`, `read_chunks`,
`list_datasets`, `list_documents` and `search_metadata`, confined to the agent's datasets — and a long-term memory over one of Prism-RAG's
memories:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Knowledge.cs#tools-and-memory -->
```csharp
agents.AddAgent("researcher", agent => agent
    .WithInstructions("You search the policies yourself when you need to, and remember what each user prefers.")
    .UseModel("anthropic/claude-sonnet-5-5")
    .UsePrismRag(rag => rag
        .WithRetrievalTools(o => o with { Datasets = ["policies", "handbook"] })
        .WithMemory("preferences")));
```

The memory behaves like any [memory provider](context-and-memory.md#memory): what it supplies is journalled, and deleting a user's data
reaches it.

## What is recorded

Every retrieval is a span (`prism.agents.retrieval`), metrics (`prism.agents.retrieval.calls`, `.passages`, `.duration`) and a record in the
tenant's audit trail (`knowledge.retrieve`) with the identity used (`user`, `tenant_key` or `none`), the datasets, the number of passages,
the outcome and a SHA-256 hash of the query, never the query or a passage's text
([telemetry](../operations/telemetry.md), [the audit trail](../security/audit-trail.md)). The passages a model was given are in the step's
journal, so a step replayed after a crash uses the same passages.

The [KnowledgeAgent sample](../../samples/KnowledgeAgent) runs all of this against a stand-in of Prism-RAG.
