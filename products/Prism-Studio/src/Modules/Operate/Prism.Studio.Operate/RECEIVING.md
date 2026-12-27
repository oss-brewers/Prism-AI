# Receiving: Prism.Studio.Operate

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | of `Modules/Platform`: the audit views and export, trace export, sandbox administration, the usage API, workspace export and deletion completeness |
| Moved by | Prism-RAG's work package C3.5 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T3.5 switches the project on as new code; T4.8, T8.5 and T11 adapt what waits in `Received/` (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, this project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (Prism-RAG C3.6, 2026-12-27)

`Received/PrismRag.Platform`: the sandbox administration of the Platform module (`Infrastructure/SandboxAdministration.cs`, with `SettingsSchemaCheck`, and `Endpoints/SandboxEndpoints.cs`), which went with the sandbox port when Prism-RAG deleted it (C3.6), ahead of the rest of this destination's code (C3.5). Moved by `git mv` from `products/Prism-RAG/Prism-RAG`, source files only; namespaces as they were; nothing here is compiled (`Received/**`).
