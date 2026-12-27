# Receiving: Prism.Studio.Canvas

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | `BuildingBlocks/PrismRag.AI/Canvas/*` (19 files, 5,050 lines) and the canvas tests of `tests/PrismRag.AI.Tests` |
| Moved by | Prism-RAG's work package C3.2 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T1.2 switches the project on for `Canonical`; T5.1 adapts the moved library, which waits in `Received/` until then (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. This project is live since T1.2 (for `Canonical`), so the moved library is taken into `Received/` and is never compiled until T5.1 moves it
into place. Until the adapting package switches it on, a wholly moved project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (Prism-RAG C3.2, 2026-12-27)

Moved by `git mv` from `products/Prism-RAG/Prism-RAG`. `Received/Canvas`: the canvas library of `PrismRag.AI/Canvas` (19 source files: model, serializer, validator, compiler, references, node catalogue, executor base, condition evaluator, templates, variables), with its namespaces as they were (`PrismRag.AI.Canvas`). Its thirteen built-in pipeline documents stayed in Prism-RAG as test fixtures (`tests/fixtures/pipelines`). Their project, lock and public-API files were not moved: a moved project file would fail this tree's rule that every project is in `Prism.Studio.slnx`, and the adapting package writes its own. Nothing here is compiled (`Received/**`).
