# Knowledge from Prism-RAG

Before the run, the agent retrieves passages for the user's question from the tenant's Prism-RAG workspace, as that user, and gives them to
the model as one numbered block of data ([design 07, section 6](../../../../design/Prism-Agents/design/07-context-memory-and-knowledge.md);
CTX-2, CTX-3). The answer cites passages as `[n]`; the run's result resolves each citation to its source (`RunResult.Sources`,
`RunResult.Citations`). The tenant's connection is a tenant setting that its administrator writes (`ITenantAdministration`).

- **Needs:** nothing for the default run: `OfflinePrismRag.cs` answers Prism-RAG's retrieval route in process, from two passages, in the
  shape of Prism-RAG's recorded contract. It is a stand-in, used only when no endpoint is configured.
- **Run:** `dotnet run --project samples/KnowledgeAgent`
- **A running Prism-RAG:** set `PrismRag:Endpoint`, `PrismRag:Workspace` and `PrismRag:UserToken` (a token Prism-RAG issued to the user),
  with a dataset named `policies`; and `Prism:Gateway:Secrets:anthropic` for a real model. The outbound guard then applies to every call.
