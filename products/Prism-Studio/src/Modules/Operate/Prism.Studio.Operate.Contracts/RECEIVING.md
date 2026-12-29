# Receiving: Prism.Studio.Operate.Contracts

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | the contracts project of what Prism.Studio.Operate receives |
| Moved by | Prism-RAG's work package C3.5 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T3.5 switches the project on as new code; T4.8, T8.5 and T11 adapt what waits in `Received/` (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, this project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (Prism-RAG C3.6, 2026-12-27)

`Received/PrismRag.Platform.Contracts/Sandbox.cs`: the sandbox administration's contracts. Moved by `git mv` from `products/Prism-RAG/Prism-RAG`, source files only; namespaces as they were; nothing here is compiled (`Received/**`).

## Received (Prism-RAG C3.5, 2026-12-27)

`Received/PrismRag.Platform.Contracts`: the contracts of the trace export (`TraceExport.cs`) and of the hash-chained audit log (`Audit.cs`: `AuditRecord`, `IAuditLog`, `AuditEventResponse`, `AuditVerification`). Moved by `git mv` from `products/Prism-RAG/Prism-RAG`; namespaces as they were; nothing here is compiled (`Received/**`).
