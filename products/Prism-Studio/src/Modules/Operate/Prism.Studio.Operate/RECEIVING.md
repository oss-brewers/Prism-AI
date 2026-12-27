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

## Received (Prism-RAG C3.5, 2026-12-27)

`Received/PrismRag.Platform`: the workspaces' trace export (`Application/TraceExport.cs`, `Endpoints/TraceExportEndpoints.cs`, by `git mv`); the audit views and export, taken out of the Platform module's mixed files into `Endpoints/AuditEndpoints.cs` (from `Endpoints/PlatformEndpoints.cs`) and `Infrastructure/AuditLog.cs` (the hash-chained log's table, writer and reader, from `Infrastructure/PlatformInfrastructure.cs`); Prism-RAG deleted the writer and `audit_events`, as its audit records now go through its outbox to an audit sink, which Studio's audit store backs in the suite (L09, section 8). `Received/PrismRag.Infrastructure/Telemetry`: the forwarding of a workspace's model spans to its own endpoint (`WorkspaceTraceExport.cs` by `git mv`, and `WorkspaceTraceExportProcessor.cs`, taken out of `Telemetry/TelemetryProcessors.cs`). Workspace export and deletion completeness stayed in Prism-RAG, as tenant export and erasure under `admin/tenants/{tenant}` (its plan, C3.5); the usage API had already left with the models (C2.3). Namespaces as they were; nothing here is compiled (`Received/**`).
