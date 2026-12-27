# Receiving: Prism.Studio.Apps

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | `Modules/Conversations` with its contracts and tests; the session, schedule and webhook parts of `Modules/Agents`; `Hosts/PrismRag.Api/OpenAICompat/*`; `PrismRag.AI/Conversations` |
| Moved by | Prism-RAG's work package C3.3 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T3.1 switches the project on as new code; T9.1, T9.4 and T9.5 adapt what waits in `Received/` (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, this project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (Prism-RAG C3.3, 2026-12-27)

Moved by `git mv` from `products/Prism-RAG/Prism-RAG`. `Received/PrismRag.Conversations`: the Conversations module (with its system prompt); `Received/PrismRag.Agents`: the session, run, completion, schedule and webhook parts of the Agents module; `Received/OpenAICompat`: the API host's OpenAI-compatible routes for assistants and agents; `Received/PrismRag.AI/Conversations` and `Received/PrismRag.AI/Agents`: the conversation history and sessions, and the agent runtime of `PrismRag.AI` (agent factory, tools, agentic retrieval over Prism-RAG's toolset, the run's citation registry, compaction, MCP tools, structured output, sub-agents), which Studio's plan does not name a home for and Prism-Agents succeeds. Their project, lock and public-API files were not moved: a moved project file would fail this tree's rule that every project is in `Prism.Studio.slnx`, and the adapting package writes its own. Namespaces are as they were. Nothing here is compiled (`Received/**`).

## Adapted by T9.1 (2026-12-27)

The chat app's back end is written in Studio's patterns in `Chat/`, `Stores/ConversationStore.cs` and `Stores/AttachmentStore.cs`, not adapted
from the moved EF Core code. Deleted from `Received/`: the Conversations module's answer loop (`Completions/`: retrieval, the model call,
citation insertion, the completion runs and their projector), its conversations, attachments, assistants, avatars, agentic templates, data
lifecycle and user deletion, its endpoints for conversations and completions, its infrastructure and module registration, and its system prompt;
the session part of the Agents module (`PrismRag.Agents/Application/Sessions.cs`, `Domain/Sessions.cs`); and `PrismRag.AI/Conversations`. A turn
is `IAppRunner.StartAsync` and the answer is the run's. An assistant becomes an app of kind `chat` over an agent design:
`tools/prism-studio-assistants.py` maps exported assistants. What stays waits for its package: `Publishing` (the public assistant, T9.2), the
search app (T10.6), `OpenAICompat` (T9.5), the run, completion, schedule and webhook parts of the Agents module (T9.4, T9.5), and the agent
runtime of `PrismRag.AI/Agents`, which Prism-Agents succeeds.
