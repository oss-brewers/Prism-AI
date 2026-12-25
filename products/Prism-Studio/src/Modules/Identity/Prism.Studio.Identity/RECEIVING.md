# Receiving: Prism.Studio.Identity

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | `Modules/Identity` (35 files, 10,300 lines) with its contracts and `PrismRag.Identity.Tests` |
| Moved by | Prism-RAG's work package C3.4 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T4.1; its workspace code goes on to `Prism.Studio.Workspaces` in T4.2 (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, this project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.
