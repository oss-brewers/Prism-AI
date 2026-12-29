# Receiving: Prism.Studio.Channels

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | `Modules/Channels` with its contracts and tests; the channel port of `PrismRag.Abstractions/Channels` |
| Moved by | Prism-RAG's work package C3.3 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T9.6 (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, this project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (Prism-RAG C3.3, 2026-12-27)

Moved by `git mv` from `products/Prism-RAG/Prism-RAG`. `Received/PrismRag.Channels`: the Channels module; `Received/Abstractions/Channels`: the channel port of `PrismRag.Abstractions`. Their project, lock and public-API files were not moved: a moved project file would fail this tree's rule that every project is in `Prism.Studio.slnx`, and the adapting package writes its own. Namespaces are as they were. Nothing here is compiled (`Received/**`).

## Adapted by T9.6 (2026-12-27)

Switched on and written in Studio's patterns, not adapted from the moved EF Core code: `ChannelStore` on the tables of migration `0027_channels`
(`channels`, `channel_conversations`, and two functions that find a channel's workspace and the enabled channels across workspaces),
`ChannelService` (made, changed, enabled once the platform accepts its settings, deleted; secret settings through `ISecretWriter`; audited),
`ChannelInbox` and `ChannelWebhookReceiver` (the inbound path of L07, section 10, with de-duplication on the platform's message through the inbox
table), `ChannelWork` and `ChannelWorker` (a message's run through the Apps module's `IChannelRuns`, and the run followed back), `ChannelReplier`
(the moved dispatcher's splitting, plain text, pacing and retries, with edits, buttons, citations and apologies) and `ChannelConnections` (the moved
runtime, for the role `channels`). The channel port moved from `PrismRag.Abstractions/Channels` is `Prism.Studio.Extensions.IChatChannel` in
Abstractions, registered through `StudioPluginBuilder.AddChannel`. Deleted from `Received/`: the whole moved module (its EF Core context and
entities, its endpoints, its job and dispatcher, its runtime and its answer through Prism-RAG's assistants and agents) and the moved port. A channel
answers with an app of kind `channel`, no longer with an assistant or an agent.
