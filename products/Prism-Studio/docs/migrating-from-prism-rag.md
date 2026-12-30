# Moving from Prism-RAG's pre-release

For anyone who ran Prism-RAG's pre-release with its canvas, its agents, its assistants and its channels. Those parts now live in Prism AI Studio; Prism-RAG keeps what it is for, the context layer: datasets, ingestion, retrieval and memories. This page says where each part went and what to do with what you built.

Nothing was released from that platform: the owner decided before any release that Prism-RAG is the suite's context layer and that its experience belongs to Studio. So there is no released installation to migrate, and this page is for those who ran the platform from its source, which is kept under the tag `prism-rag-platform-fixed-point`.

## Where each part went

| In Prism-RAG's pre-release | In Studio |
|---|---|
| The canvas (agent canvases, pipelines) | Designs of four kinds: **agent**, **team**, **flow** and **context**, in solutions. A pipeline is a context design |
| Agents and multi-agent nodes | Agent designs and team designs, run by Prism-Agents from a published version |
| Assistants and conversations | Apps of kind `chat`, each serving the live version of a design; conversations are the app's sessions |
| The OpenAI-compatible endpoint | `/openai/v1`, serving apps only: a model name is an app's slug |
| Channels (Slack, Teams, Telegram, Discord, WhatsApp) | Apps of kind `channel` |
| Tools, MCP servers, credentials | The workspace's catalogue, with credentials in the secret store |
| Model connections and usage | Prism Gateway, configured per workspace under **Models**; usage from its ledger |
| Accounts, sign-in, second factors | Studio's identity: the same kinds of account, under `Prism:Studio:Identity` |
| Personal workspaces | Not kept: a Studio workspace is made on purpose and has an owner |
| Knowledge bases, datasets, documents | Still Prism-RAG's. A Studio workspace binds to them through a context binding |

The full list of behaviours that changed on the way, with their reasons, is in [changes from the moved code](changes-from-moved-code.md).

## What to do

1. **Install Studio** beside Prism-RAG, in the profile that fits ([the operators' guide](operators/README.md#the-three-profiles)). With context layers, turn the context plane on and list Prism-RAG's address in `Prism:Studio:Planes:Context:AllowedEndpoints`.
2. **Make the workspaces** your teams need and invite their members ([the administrators' guide](administrators/README.md#members-and-roles)). Accounts are not copied: each person signs in to Studio, or arrives through your identity provider.
3. **Set up the catalogue**: model connections, tools and their credentials, MCP servers (accept their tools again), and a context binding to Prism-RAG for each workspace that uses its knowledge.
4. **Bring your designs.** Studio reads documents of schema 1.0, Prism-RAG's, and upgrades them to 2.0 when they are saved as a design's draft or imported in a package: kinds are renamed, a multi-agent node becomes a team design with an agent design for each member, a pipeline's nodes become a context design's stages, and a secret environment entry names a credential. What could not be carried over (an unbound dataset, a missing binding, an agent whose model must be chosen) is listed on the design's checklist. Validate each design and fix its findings ([validation codes](reference/validation.md)).
5. **Publish and serve.** Publish each design, make an app for what people or programs reach (a chat page where an assistant was, an API where a program called the agent), and make a version live ([the builders' guide](builders/README.md#publishing-and-apps)).
6. **Point clients at Studio.** A program that called the OpenAI-compatible endpoint calls `/openai/v1` on Studio, with an API key of the workspace and the app's slug as the model. An embedded chat uses an embed token and Studio's launcher script. A channel is made again as an app of kind `channel`, with the platform's token set again.

## What is not carried over

- Secrets and credentials: they are never exported. Set each again by name.
- Conversations' history: Studio's sessions start empty.
- The template tags `assign` and `capture`: a template that used them is refused (CNV-409); keep the value in a variable instead.
- Embeddings and raw model calls through the OpenAI-compatible endpoint: call Prism Gateway for those.
- Feedback exported as CSV: ratings are in the transcripts and the usage views.
