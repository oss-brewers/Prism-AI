# Receiving: Prism.Studio.Apps.Contracts

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | the contracts project of what Prism.Studio.Apps receives |
| Moved by | Prism-RAG's work package C3.3 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T3.1 switches the project on as new code; T9.1, T9.4 and T9.5 adapt what waits in `Received/` (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, this project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (Prism-RAG C3.3, 2026-12-27)

Moved by `git mv` from `products/Prism-RAG/Prism-RAG`. `Received/PrismRag.Conversations.Contracts`: the Conversations module's contracts. Their project, lock and public-API files were not moved: a moved project file would fail this tree's rule that every project is in `Prism.Studio.slnx`, and the adapting package writes its own. Namespaces are as they were. Nothing here is compiled (`Received/**`).

## Adapted by T9.2 (2026-12-27)

The publishing contracts of `ConversationsContracts.cs` (`AssistantPublishSettingsDto`, `IssueAssistantEmbedTokenRequest`, `PublicAssistantDto`,
`PublicVisitors`) are deleted with the code that used them; the public routes' shapes are `Prism.Studio.Apps.Public`'s.
