# Receiving: Prism.Studio.Apps

| | |
|---|---|
| Receives, from `products/Prism-RAG/Prism-RAG` | `Modules/Conversations` with its contracts and tests; the session, schedule and webhook parts of `Modules/Agents`; `Hosts/PrismRag.Api/OpenAICompat/*`; `PrismRag.AI/Conversations` |
| Moved by | Prism-RAG's work package C3.3 (`design/Prism-RAG/implementation`), by `git mv` in a commit that changes nothing else |
| Adapted by | Studio's work package T3.1 switches the project on as new code; T9.1, T9.2, T9.4 and T9.5 adapt what waits in `Received/` (`design/Prism-Studio/implementation`) |

How a move is received: document 00, section 6, of Studio's plan. Until the adapting package switches it on, this project is out of the
build: `<PrismStudioReceiving>true</PrismStudioReceiving>` compiles nothing in it, and the architecture rules and the gates skip it.
A project that is already live when code arrives takes the code into `Received/` beside its own, which is never compiled, and the
adapting package moves it into place.

## Received (Prism-RAG C3.3, 2026-12-27)

Moved by `git mv` from `products/Prism-RAG/Prism-RAG`. `Received/PrismRag.Conversations`: the Conversations module (with its system prompt); `Received/PrismRag.Agents`: the session, run, completion, schedule and webhook parts of the Agents module; `Received/OpenAICompat`: the API host's OpenAI-compatible routes for assistants and agents; `Received/PrismRag.AI/Conversations` and `Received/PrismRag.AI/Agents`: the conversation history and sessions, and the agent runtime of `PrismRag.AI` (agent factory, tools, agentic retrieval over Prism-RAG's toolset, the run's citation registry, compaction, MCP tools, structured output, sub-agents), which Studio's plan does not name a home for and Prism-Agents succeeds. Their project, lock and public-API files were not moved: a moved project file would fail this tree's rule that every project is in `Prism.Studio.slnx`, and the adapting package writes its own. Namespaces are as they were. Nothing here is compiled (`Received/**`).

## Adapted by T9.1 (2026-12-27)

The chat app's back end is written in Studio's patterns in `Chat/`, `Stores/ConversationStore.cs` and `Stores/AttachmentStore.cs`, not adapted
from the moved EF Core code. Deleted from `Received/`: the Conversations module's answer loop (`Completions/`: retrieval, the model call,
citation insertion, the completion runs and their projector), its conversations, attachments, assistants, avatars, agentic templates, data
lifecycle and user deletion, its endpoints for conversations and completions, its infrastructure and module registration, and its system prompt;
the session part of the Agents module (`PrismRag.Agents/Application/Sessions.cs`, `Domain/Sessions.cs`); and `PrismRag.AI/Conversations`. A turn
is `IAppRunner.StartAsync` and the answer is the run's. An assistant becomes an app of kind `chat` over an agent design:
`tools/prism-studio-assistants.py` maps exported assistants. What stays waits for its package: `Publishing` (the public assistant, T9.2), the
search app (T10.6), `OpenAICompat` (T9.5), the run, completion, schedule and webhook parts of the Agents module (T9.4, T9.5), and the agent
runtime of `PrismRag.AI/Agents`, which Prism-Agents succeeds.

## Adapted by T9.2 (2026-12-27)

The public routes of shared and embedded apps are written in Studio's patterns in `Public/` (`/api/v1/public/apps/{token}/…` and the launcher
script), with the token's resolution and origin check in the Workspaces module's `PublicAppMiddleware`, not adapted from the moved EF Core
code. Deleted from `Received/`: `PrismRag.Conversations/Application/Publishing.cs` (an assistant's public flag, its embed tokens issued through
the Identity module, the visitor named by a header of their own choosing, and the export of an assistant's feedback as CSV) and
`PrismRag.Conversations/Endpoints/PublishingEndpoints.cs` (the assistant's attachments, publishing and embed-token routes, and its public
routes). An app is open to visitors by its access `link` and Studio's embed tokens of T4.7 (`POST /embed-tokens`); a visitor is a cookie that
Studio makes, scoped to the token's routes; a turn is `IAppRunner.StartAsync` through the chat back end of T9.1. The feedback export is not a
route of design 08 and is not kept. What stays waits for its package: the search app (T10.6), `OpenAICompat` (T9.5), the run, completion,
schedule and webhook parts of the Agents module (T9.4, T9.5), and the agent runtime of `PrismRag.AI/Agents`, which Prism-Agents succeeds.

## Adapted by T9.4 (2026-12-27)

Schedules, webhooks and events are written in Studio's patterns in `Triggers/`, not adapted from the moved EF Core code: the schedules of an app
of kind `schedule` (`ScheduleService`, `ScheduleDispatcher` under the lease `schedule-dispatch`, `ScheduleRuns`), the webhook of an app of kind
`webhook` (`WebhookService`, `WebhookCalls` for `POST /api/v1/hooks/apps/{token}`, `WebhookSecurity`, whose kinds, constant-time comparisons and
address allow-list are the moved validator's), the event triggers (`EventTriggers`), and the outbound webhooks of a workspace
(`WebhookSubscriptionService`, `OutboundWebhookHandler`, `OutboundWebhookDelivery`). A trigger's run is `IAppRunner.StartAsync` as the app's own
principal. Deleted from `Received/`: `PrismRag.Agents/Application/Schedules.cs` and `Webhooks.cs`, `PrismRag.Agents/Domain/Schedules.cs` and
`Webhooks.cs`. The moved replay cache in memory is replaced by the unique index of `webhook_calls`; the moved body schema check and the trusted
proxies are not kept (the host's forwarded headers give the address). What stays waits for T9.5: the run and completion parts of the Agents module.

## Adapted by T9.5 (2026-12-27)

The OpenAI form is written in Studio's patterns in `OpenAi/` (`OpenAiRequests`, `OpenAiForm`, `OpenAiAnswer`, `ChatCompletionWriter`,
`ResponsesWriter`, `MarkerRewriter`, `OpenAiEndpoints`), with the key's workspace found by the workspace middleware and the errors in OpenAI's
object by `Prism.Studio.Infrastructure.Api.OpenAiErrors`. A completion and a response are a run of the app named `app/<slug>` through
`IAppRunner`, answered from the run's Studio events, streamed and not. Adapted from `Received/OpenAICompat`: the chunk writer, the Responses
writer, the marker rewriter and the request's reading. Deleted from `Received/`: `OpenAICompat` whole (the assistant and agent targets
`assistant/{id}` and `agent/{id}` and their answer paths, `AgentCompletions`, the raw model target `model@instance@provider` and its tool-call
pass-through, and `/embeddings`: models themselves are served by Prism Gateway's host, so a model that is not an app is `model_not_found`), and
the completion part of the Agents module (`PrismRag.Agents/Application/Completions.cs`). What stays waits for its package: `Publishing` (T9.2),
the search app (T10.6), the run, schedule and webhook parts of the Agents module (`Runs.cs`, `Schedules.cs`, `Webhooks.cs`, `Domain/`,
`Endpoints/RunEndpoints.cs`; T9.4), and the agent runtime of `PrismRag.AI/Agents`, which Prism-Agents succeeds.
