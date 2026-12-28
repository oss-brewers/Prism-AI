# Receiving: Prism.Studio.Channels.Contracts

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | the contracts project of what Prism.Studio.Channels receives |
| Moved by | Prism-RAG's work package C3.3 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T9.6 (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, this project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (Prism-RAG C3.3, 2026-12-27)

Moved by `git mv` from `products/Prism-RAG/Prism-RAG`. `Received/PrismRag.Channels.Contracts`: the Channels module's contracts. Their project, lock and public-API files were not moved: a moved project file would fail this tree's rule that every project is in `Prism.Studio.slnx`, and the adapting package writes its own. Namespaces are as they were. Nothing here is compiled (`Received/**`).

## Adapted by T9.6 (2026-12-27)

Switched on with the shapes of the module's routes (`ChannelViews.cs`): a channel names an app of kind `channel` and a platform, not an assistant or
an agent; its secret settings are listed by name and never shown. The moved contracts (`Received/`) are deleted.
