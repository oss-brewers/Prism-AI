# Receiving: Prism.Studio.Channels.Tests

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | the tests of what Prism.Studio.Channels receives |
| Moved by | Prism-RAG's work package C3.3 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T9.6 (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, this project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (Prism-RAG C3.3, 2026-12-27)

Moved by `git mv` from `products/Prism-RAG/Prism-RAG`. `Received/PrismRag.Channels.Tests`: the Channels module's tests. Their project, lock and public-API files were not moved: a moved project file would fail this tree's rule that every project is in `Prism.Studio.slnx`, and the adapting package writes its own. Namespaces are as they were. Nothing here is compiled (`Received/**`).

## Adapted by T9.6 (2026-12-27)

Switched on. The moved module tests (`ChannelContractTests`: the EF Core model against its migration, the routes against the API description, the
audited routes, the runtime as a hosted service) are deleted: Studio's module has no EF Core model; its routes are in the API description
(`ApiDescriptionTests`, `openapi/v1.json`) and their audit in `AuditCoverageTests` and `ChannelRouteTests` (Server tests); the role's connections are
`ChannelConnectionTests`. The moved plugin tests are `ChannelPlatformTests`, `FakePlatforms` and the fixtures of `ChannelConformance` (TCK-CHANNEL).
