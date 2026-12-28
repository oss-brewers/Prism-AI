# Receiving: Prism.Studio.Apps.Tests

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | the tests of what Prism.Studio.Apps receives |
| Moved by | Prism-RAG's work package C3.3 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T3.1 switches the project on as new code; T9.1, T9.4 and T9.5 adapt what waits in `Received/` (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, this project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (Prism-RAG C3.3, 2026-12-27)

Moved by `git mv` from `products/Prism-RAG/Prism-RAG`. `Received/PrismRag.Conversations.Tests`: the Conversations module's tests; `Received/OpenAICompat`: the API host's tests of the OpenAI-compatible routes; `Received/PrismRag.AI.Tests/Agents` and `/Conversations`: the agent runtime's and the conversation history's tests. Their project, lock and public-API files were not moved: a moved project file would fail this tree's rule that every project is in `Prism.Studio.slnx`, and the adapting package writes its own. Namespaces are as they were. Nothing here is compiled (`Received/**`).

## Adapted by T9.1 (2026-12-27)

The moved tests of the conversations, the transcript, feedback, attachments, titles and retention are rewritten against the new code
(`ChatTurnTests`, `AttachmentTests`, `AccessTests`, `SessionDeletionTests`, `TitleTests`, `ConversationStoreTests`, `ChatRouteTests` in the
server's tests); those of the deleted answer loop, the assistants and the conversation history are deleted. Left for their packages:
`PrismRag.Conversations.Tests/PublishingTests.cs` (T9.2), the search app's (T10.6), `OpenAICompat` (T9.5) and `PrismRag.AI.Tests/Agents`.

## Adapted by T9.2 (2026-12-27)

`PrismRag.Conversations.Tests/PublishingTests.cs` is deleted with the code it tested; its behaviours are tested now in the server's tests:
the public routes in `PublicRouteTests` (a visitor's turn streamed and answered, an attachment reaching the run, a visitor's sessions theirs
alone, the limits of each visitor, the launcher), what a token opens in `EmbedIsolationTests`, and the embedded page's frame ancestors in the
host's `EmbedPageTests`; an assistant's attachments in T9.1's `AttachmentTests` and `ChatRouteTests`; the feedback export is not kept. The
helper the search app's tests took from it (`Publishing.Seen`) moved into `SearchAppComponentTests.cs`.

## Adapted by T9.5 (2026-12-27)

`Received/OpenAICompat` is deleted. Rewritten against the new code: `MarkerRewriterTests` and `ResponsesWriterTests` (over Studio's events), and
`OpenAiRequestTests` (the request cases of `OpenAICompatTests` and the Responses input cases), with `ChatCompletionWriterTests` and
`StatelessRunTests` beside them; the HTTP cases of `OpenAICompatTests`, the official client's among them, are `OpenAiFormTests`,
`OpenAiPendingTests` and `OpenAiModelsTests` in the server's tests. Deleted with what they tested: the assistant cases of `OpenAICompatTests`
(citations from the assistant's retrieval, `reference`, `conversation_id`, variables and sampling reaching the answer, the scope `chat:use`), and
`RawModelTests` (the raw model target, its tool calls and `/embeddings`). Left for their packages: `PrismRag.Conversations.Tests/PublishingTests.cs`
(T9.2), the search app's (T10.6) and `PrismRag.AI.Tests/Agents`.
