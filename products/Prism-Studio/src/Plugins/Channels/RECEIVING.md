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
