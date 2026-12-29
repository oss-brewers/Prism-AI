# Origin: Prism.Studio.Kernel

A fork, by copy, of Prism-RAG's `PrismRag.SharedKernel` (`products/Prism-RAG/Prism-RAG/src/BuildingBlocks/PrismRag.SharedKernel`) and its
tests (`tests/PrismRag.Kernel.Tests`), taken on 2026-12-24 at the monorepo's commit `401861c2` (the last commit that touched
`products/Prism-RAG`). Prism-RAG's fixed-point tag (its work package C0.2, `RAG-TAG` in Studio's plan), `prism-rag-platform-fixed-point` on 3c02b3e1,
has the same `products/Prism-RAG` tree as that commit, so there is no difference to carry. Prism-RAG keeps its own kernel: from here on each product owns
its copy, and a fix in one is carried to the other by hand (Studio's work package T0.6).

| Changed on arrival | Why |
|---|---|
| Namespaces `PrismRag.SharedKernel*` became `Prism.Studio.Kernel*` | The suite contract's names (STU-PLT-7) |
| `Ids/WorkspaceId.cs` removed | Studio's workspace is the suite's tenant, a slug: `Prism.Studio.WorkspaceId(string)` in the Abstractions (L01, section 1). The kernel references the Abstractions for it |
| `Ids/DatasetId.cs`, `Ids/DocumentId.cs` removed | Knowledge stays in Prism-RAG |
| `Ids/RunId.cs` removed | The run identifier is the suite's, opaque: `Prism.Studio.RunId(string)` in the Abstractions; Prism-RAG's run host, which minted GUID run ids, is deleted (Prism-RAG's C3.6) |
| The tests use `AgentId`, `ConversationId`, `AssistantId` and `UserId` where they used the removed identifiers | The same properties, on identifiers that Studio keeps |
| `WorkspaceRole.Editor` became `Builder`; its wire name is `builder`, and `editor` is still read | Studio's four roles (L02, section 3; T1.4) |
