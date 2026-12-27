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
