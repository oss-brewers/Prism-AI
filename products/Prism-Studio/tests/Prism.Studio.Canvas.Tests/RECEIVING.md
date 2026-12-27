# Receiving: Prism.Studio.Canvas.Tests

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | the tests of what Prism.Studio.Canvas receives |
| Moved by | Prism-RAG's work package C3.2 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T1.2 switches the project on for `Canonical`; T5.1 adapts the moved library, which waits in `Received/` until then (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. This test project is live since T1.2; the moved tests wait in `Received/` until T5.1. Until the adapting package switches it on, a wholly
moved project is out of the build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (Prism-RAG C3.2, 2026-12-27)

Moved by `git mv` from `products/Prism-RAG/Prism-RAG`. `Received/Canvas`: the canvas tests of `tests/PrismRag.AI.Tests/Canvas`, with their golden graphs, namespaces as they were. Their project, lock and public-API files were not moved: a moved project file would fail this tree's rule that every project is in `Prism.Studio.slnx`, and the adapting package writes its own. Nothing here is compiled (`Received/**`).
