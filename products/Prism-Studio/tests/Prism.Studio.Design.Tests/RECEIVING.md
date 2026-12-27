# Receiving: Prism.Studio.Design.Tests

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | the tests of what Prism.Studio.Design receives |
| Moved by | Prism-RAG's work package C3.3 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T5.6 (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, this project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (Prism-RAG C3.3, 2026-12-27)

Moved by `git mv` from `products/Prism-RAG/Prism-RAG`. `Received/PrismRag.Agents.Tests`: the Agents module's tests, all of them, since they share one harness; those of sessions, schedules, webhooks, tools, MCP servers and skill spaces concern what went to Apps and Catalogue. Their project, lock and public-API files were not moved: a moved project file would fail this tree's rule that every project is in `Prism.Studio.slnx`, and the adapting package writes its own. Namespaces are as they were. Nothing here is compiled (`Received/**`).

## Adapted elsewhere (T8.3, 2026-12-27)

`Received/PrismRag.Agents.Tests/McpServerTests.cs`, the MCP server registry's tests, are adapted into `Prism.Studio.Catalogue.Tests` (`McpRegistryTests`, `McpAcceptanceTests`, `McpGuardTests`, `McpProjectionTests`) and `Prism.Studio.Server.Tests` (`McpServerRoutesTests`), and deleted here.

## Adapted elsewhere (T9.4, 2026-12-27)

`Received/PrismRag.Agents.Tests/ScheduleRunnerTests.cs`, `WebhookTests.cs` and `WebhookSecurityEdgeTests.cs` are adapted to the app runner in
`Prism.Studio.Apps.Tests` (`ScheduleDispatchTests`: the zone's summer and winter, the daylight-saving gap and overlap, an unreadable expression or
zone, a missed time by each policy) and `Prism.Studio.Server.Tests` (`WebhookSecurityTests`: each kind, a replay, the address allow-list, a rotated
secret, the method and the body's limit; `TriggerRouteTests`: the settings checked and an editor only), and deleted here. The moved tests of the body
schema, the trusted proxies, the replay cache in memory and the signature-guessing limit are not adapted: those mechanisms are not kept.
