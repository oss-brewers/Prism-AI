# Receiving: Prism.Studio.Catalogue

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | the tool, MCP server and credential parts of `Modules/Agents`; what remains of `Modules/Models` (instances, defaults, groups, the playground, speech synthesis); `PrismRag.AI/Skills` |
| Moved by | Prism-RAG's work package C3.3 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T2.3 switches the project on as new code; T8.1 to T8.4 adapt what waits in `Received/` (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, this project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.
