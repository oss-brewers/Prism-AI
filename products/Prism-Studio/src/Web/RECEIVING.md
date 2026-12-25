# Receiving: src/Web

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | `Web/prismrag-web` (202 source files) and `Clients/prismrag-client-ts`, with their tests, bundle budget and browser journeys |
| Moved by | Prism-RAG's work package C3.1 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T5.7 (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, each moved project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

This folder holds no project yet: each moved plugin keeps its own project, renamed on arrival.
