# Receiving: src/Plugins/Channels

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | `Plugins/Channels/*`: Slack, Microsoft Teams, Telegram, Discord and WhatsApp, each with its tests; each becomes `Prism.Studio.Plugins.Channels.<Platform>` |
| Moved by | Prism-RAG's work package C3.3 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T9.6 (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, each moved project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

This folder holds no project yet: each moved plugin keeps its own project, renamed on arrival.

## Received (Prism-RAG C3.3, 2026-12-27)

Moved by `git mv` from `products/Prism-RAG/Prism-RAG`. `Received/PrismRag.Plugins.Channels`: the channel plugin (Slack, Microsoft Teams, Telegram, Discord and WhatsApp, in one project as it was), and `Received/PrismRag.Plugins.Channels.Tests`, its tests. Their project, lock and public-API files were not moved: a moved project file would fail this tree's rule that every project is in `Prism.Studio.slnx`, and the adapting package writes its own. Namespaces are as they were. Nothing here is compiled (`Received/**`).

## Adapted by T9.6 (2026-12-27)

Re-seated on Studio's channel port as one project, `Prism.Studio.Plugins.Channels`, as they were moved (they share their support code), each
platform with its own `IStudioPlugin`: Slack (Events API and Socket Mode), Microsoft Teams, Telegram (webhook and long polling), Discord and
WhatsApp. A platform is given its secret settings in `ChannelConfig.Secrets` instead of reading a secret store; every HTTP call and socket goes through
the guarded client; failures are `ChannelFailureException`. New: a sent message is named so that it can be edited (Slack, Teams, Telegram, Discord),
a request's buttons are links (Slack, Teams, Telegram, Discord; WhatsApp writes them into the text), and Slack gives a sender's address for a
workspace that links its directory. Their tests, adapted, are in `tests/Prism.Studio.Channels.Tests`, with TCK-CHANNEL over every platform. Deleted
from `Received/`: the moved plugin and its tests.
