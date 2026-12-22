# Model providers

**Level:** Beginner → Advanced · **Status:** Partly available — the catalogue, provider instances, connection checks, the models of an instance and the default models exist as API routes (WP-2.1); the OpenAI, OpenAI-compatible and Ollama provider plugins are available (WP-2.5, WP-2.6); the model resolver and the gateway that meters, traces, redacts and rate-limits every call exist inside the platform (WP-2.2, WP-2.3); usage reports are available (WP-2.7); resilience, the settings pages and the CLI arrive with WP-2.8 and WP-2.9 (release R1); the HTTP rerank provider (WP-5.10, R2); the Azure OpenAI, Anthropic, Google Gemini and Amazon Bedrock providers, model groups, balances and the rest of the playground (WP-9.5, R3)

## In short

Prism-RAG does not contain a language model of its own. It uses models from **providers** you connect, such as OpenAI, a model server on your own machine (Ollama), or any service that speaks the OpenAI protocol. A workspace admin connects a provider once, with its key and address, and then chooses which of its models the workspace uses by default for chat, for embeddings and for other jobs. Every call is metered, so you can see how many tokens each feature used.

## Key ideas

| Idea | What it means |
|---|---|
| **Large language model (LLM)** | A model that reads and writes text. Prism-RAG uses one to write answers, run agents, and enrich chunks. |
| **Embedding model** | A model that turns text into a list of numbers (a **vector**) so that texts with similar meaning have similar vectors. This is what makes "semantic" search work. See [Retrieval and search](retrieval-and-search.md). |
| **Rerank model** | A model that scores how well a passage answers a question, used to reorder search results. |
| **Provider** | A vendor or protocol, such as OpenAI or Ollama. Each provider comes from a [plugin](../extending/README.md). |
| **Instance** | One connection to a provider: its credentials, address, region and other settings. A workspace can have several instances of one provider, for example two OpenAI accounts. |
| **Model** | A model an instance offers. It is addressed as `model@instance@provider`: the model's name, the instance's name and the provider's id (the provider ids are set by the plugins). |
| **Capability** | What a model can do: chat, embedding, rerank, vision (image input), speech-to-text, text-to-speech, OCR / document parsing, video understanding, decision (classification scoring). |
| **Default model** | The model a workspace uses for a capability when a feature does not name one. |
| **Token** | The unit models count text in; roughly three-quarters of an English word. Providers charge and limit by tokens. |

```mermaid
flowchart LR
    P[Provider<br/>from a plugin] --> I1[Instance 'main'<br/>key, base URL]
    P --> I2[Instance 'eu'<br/>another key, region]
    I1 --> M1[a chat model<br/>chat, vision]
    I1 --> M2[an embedding model<br/>embedding]
    D[Workspace defaults] -. chat .-> M1
    D -. embedding .-> M2
```

## How it is designed to work

### Connecting a provider (available, WP-2.1 and WP-2.9)

A workspace Owner or Admin (role matrix: "Manage model providers, default models"):

1. Open **Settings → Model providers**. The catalogue shows one card per installed provider plugin; installing a plugin adds its provider without other changes (FR-MOD-001).
2. **Add an instance**: a name (unique per workspace and provider), and the settings the plugin's schema asks for — typically an API key, a base URL, a region and provider-specific extras. The form is drawn from that schema.
3. **Check connection** on the saved instance's card (the API also checks a configuration before it is saved: `POST /api/v1/provider-instances/check`). The plugin makes a minimal call with a **7-second** timeout; an invalid key returns a clear message that contains no secret (FR-MOD-005).
4. See the instance's **models**: discovered from the provider's listing API when it has one (cached for 10 minutes), otherwise from a preset catalogue shipped with the plugin. A locally hosted model can be added by hand with its type and context size (FR-MOD-006).
5. **Enable or disable** models per instance. A disabled model disappears from every selector and is rejected by the API (FR-MOD-008).
6. **Try** an enabled model in the playground dialog, which has a tab for each test the model can take: a prompt to a chat model (its answer appears as it is written, with the tokens it used), texts to an embedding model, documents to rank with a rerank model, a recording to transcribe, or a text to read aloud.
7. Where the provider says it, the instance's card shows the **balance** left on its account (FR-MOD-015, `GET /api/v1/provider-instances/{id}/balance`, which answers `{ supported, amount, currency }`); otherwise nothing is shown.

Platform administrators see the health of the providers' circuits under **System status** (`/admin/status`), a stub of the status page that Phase 9 completes.

Credentials are encrypted at rest through the secret store, never returned by any API after creation (only a masked suffix is shown), and never logged (FR-MOD-004). Changing the credential, the endpoint, the region or the settings gives the instance a new credential version, which retires every cached client built with the old one; the instance's models are listed again too.

### Choosing default models

The **Default models** panel has one selector per capability: chat, embedding, rerank, vision, speech-to-text, text-to-speech and OCR (FR-MOD-009). A default must be an enabled model with that capability.

Which model a feature uses:

1. The model named on the resource (an assistant, a node, a dataset, a memory).
2. Otherwise the workspace default for the capability.
3. Otherwise the **platform default** that the operator configured (FR-MOD-010); new workspaces start with the operator's defaults.
4. Otherwise the operation fails with `model.not_configured`.

A **shared** resource resolves its models in its owner's workspace, so members, viewers included, can use a shared agent without configuring providers themselves. Resources are shared within a workspace, never across workspaces. A model without the needed capability (for example a non-vision model for an image) is refused when you configure it and again at run time.

Example: creating a dataset without choosing an embedding model uses the workspace's default embedding model.

### Trying a model (available from the API and the CLI, WP-2.9)

The **playground** lets an owner or admin send a test prompt, an embedding, a rerank, a transcription or a synthesis request to any model of the workspace and see the output and its usage. A call is metered like any other, under the feature `playground`; the transcription and synthesis tabs use the speech routes with the model named.

```bash
prismrag model chat --model gpt-4o@main@openai What is retrieval-augmented generation?
prismrag model embed --model text-embedding-3-small@main@openai "first text" "second text"
```

Without `--model`, the workspace's default chat or embedding model is used. `model chat` prints the answer as it arrives, then the tokens it used on standard error; with `-o json` it prints one document with the text, the reasoning, the finish reason and the usage.

`POST /api/v1/models/chat` takes `{ model, prompt, system, maxOutputTokens, temperature }` and answers `text/event-stream` with the chat events `content.delta` and `reasoning.delta` (`{ text }`), `usage` (`{ usage: { inputTokens, outputTokens, durationMilliseconds } }`), `message.completed` (`{ finishReason }`) and, if the answer fails after it began, `error` (`{ code, detail }`). Every event has an `id` and `schemaVersion`. The answer is not resumed after a dropped connection: ask again. A failure before it begins is a problem document (`model.unavailable`, `model.reference_invalid`, …). `POST /api/v1/models/embed` takes `{ model, inputs, dimensions }`, one to sixteen texts, and answers `{ model, dimensions, vectors, usage }`. `POST /api/v1/models/rerank` takes `{ model, query, documents, topN }`, one to fifty documents, and answers `{ model, results, usage }`, the documents best first with their scores.

### Usage (available, WP-2.7)

Every model call records input, output, cached and reasoning tokens and a call count, per workspace, user, model and **feature** (`chat`, `ingestion.embed`, `enrichment.keywords`, …) (FR-MOD-014). Owners and Admins see a usage report by day, feature, model and user, with CSV export, at `GET /api/v1/workspaces/{id}/usage` and `/usage/export` (the last 30 days unless `from` and `to` say otherwise; a year at most; `feature` and `model` filter). Recording never slows the call down. The events are kept for 13 months (`PrismRag:Models:Usage:EventRetentionMonths`); a daily summary is kept beyond them, and the report reads it for older days. Documents, pages and storage join the report, with quotas, in WP-9.3; see [Administration](administration.md).

### Limits and resilience (available, WP-2.3, WP-2.8)

- **Retries**: transient and rate-limit errors are retried at most 3 times, with exponential backoff and jitter, honouring the provider's `Retry-After`. A streamed answer is never retried once it has begun.
- **Rate limits per instance**: request and token budgets from the model's metadata or settings. Interactive work (chat) fails fast beyond a short wait; background work (ingestion, compilation) waits in a lower-priority lane.
- **Circuit breaker**: each instance has its own. When half the calls of the last 30 seconds fail (10 calls at least), calls stop for 30 seconds and fail with `model.unavailable`; then one call probes the provider. Platform administrators see each instance's state at `GET /api/v1/system/providers` (`closed`, `open` or `half-open`), and the `model-providers` health check is degraded while a circuit is not closed, never failing readiness.
- **Timeouts**: 180 seconds for a call with its retries, 120 seconds for one attempt.
- **Concurrency**: 32 calls at a time to an instance from each host, 64 more waiting; beyond that a call fails with `model.rate_limited`.
- **Safety**: a provider is never reached at a loopback, private, link-local, cloud-metadata or multicast address, however its base URL writes it, and a redirect to one is refused too. A model server on your own network, or Ollama on the same machine, must be allowed by name in `PrismRag:Models:Http:AllowedHosts`, such as `PrismRag__Models__Http__AllowedHosts__0=ollama`. The Development settings allow `localhost`.

| Setting under `PrismRag:Models:Http` | Default | Meaning |
|---|---|---|
| `TotalTimeout`, `AttemptTimeout` | `00:03:00`, `00:02:00` | A call with its retries; one attempt |
| `MaxRetries`, `RetryDelay` | `3`, `00:00:01` | Retries of a transient failure, and the first delay, doubled each time with jitter |
| `FailureRatio`, `MinimumThroughput`, `SamplingDuration`, `BreakDuration` | `0.5`, `10`, `00:00:30`, `00:00:30` | When an instance's circuit opens, and for how long |
| `MaxConcurrency`, `QueueLimit` | `32`, `64` | Calls at a time to an instance, and calls waiting |
| `AllowedHosts`, `AllowPrivateNetworks` | empty, `false` | Hosts that may resolve to a private address; whether every host may |

Errors you may see when a call fails:

| Error code | Status | When |
|---|---|---|
| `model.rate_limited` | 429 | The provider or the instance's limits refused the call; `Retry-After` says when to try again, where known |
| `model.timeout` | 504 | The provider did not answer in time |
| `model.unavailable` | 503 | The provider failed, could not be reached, or its circuit is open |
| `model.auth_failed` | 503 | The provider refused the instance's credentials: check its key |
| `model.bad_request` | 422 | The provider refused the request itself, or the base URL resolves to a private address that is not allowed |
| `model.not_configured` | 422 | No model is chosen for what was asked |

### Model groups (available, WP-9.5)

A **model group** is an ordered list of chat models used as a failover chain (FR-MOD-013). A call goes to the first member; if it is unavailable, rate-limited or times out before its answer begins, the next is tried, and so on; when every member fails, the last failure is returned. A refused request or key is not failed over, as the next member would be refused the same, and a streamed answer is never moved to another member once it has begun. The member that failed over is recorded in the usage report with the outcome `failover`, the member that answered as any call.

A group is named `name@workspace@group` and can be used wherever a model reference is accepted: on an assistant, a node, as the workspace's default chat or vision model, or in the playground. It answers chats only. Its members are one to ten enabled chat models of the workspace's instances; a group is never a member of another. Renaming a group renames the defaults that name it; deleting it resets them.

| Route | What it does |
|---|---|
| `GET /api/v1/model-groups`, `GET …/{id}` | The workspace's groups, for every member |
| `POST /api/v1/model-groups` | `{ name, members, description }`, the members in the order they are tried |
| `PATCH …/{id}` | A new name or description, or the members in a new order |
| `POST …/{id}/members` | `{ model, position }`: adds a member, at the end unless a position is given |
| `DELETE …/{id}/members/{model}` | Removes a member; the last one stays |
| `DELETE …/{id}` | Deletes the group |

## Providers

| Provider plugin | Capabilities | Arrives with |
|---|---|---|
| OpenAI | Chat, embedding, speech-to-text, text-to-speech; settings `organisation`, `project`, `timeoutSeconds`, `requestsPerMinute`, `tokensPerMinute`; a catalogue of known models with their capabilities and context sizes | Available (WP-2.5) |
| OpenAI-compatible (vLLM, LM Studio, LocalAI, gateways and routers) | Chat, embedding; requires a base URL, key optional; per-instance switches `supportsTools`, `supportsJsonSchema`, `streamUsage` (when off, usage is estimated and marked approximate), `reasoningTagStyle` (`none`, `think` or `reasoning`); an endpoint without a model listing gets its models added by hand | Available (WP-2.5) |
| Ollama | Chat, embedding; base URL `http://localhost:11434` unless set, no key unless a proxy asks for one; models listed from the local server with what each can do, context size and width from model info; settings `timeoutSeconds` (300 by default), `requestsPerMinute`, `tokensPerMinute` | Available (WP-2.6) |
| Generic HTTP rerank (Cohere-, Jina-, Voyage-style and text-embeddings-inference) | Rerank; provider `rerank-http`; requires a base URL (the request goes to `<base URL>/rerank`), key optional; setting `dialect` (`cohere`, the default, `jina`, `voyage` or `tei`) and `timeoutSeconds`; models are added by hand; scores outside 0–1 are mapped into it, keeping their order | Available (WP-5.10) |
| Azure OpenAI / Azure AI Foundry | Chat, embedding, speech-to-text, text-to-speech; provider `azure-openai`; requires the resource's endpoint (the plugin calls its v1 API at `<endpoint>/openai/v1`); setting `authentication` (`key`, the default, sent in the `api-key` header, or `managedIdentity`, with `managedIdentityClientId` for a user-assigned identity); each **deployment** is added by hand as a model, named after the deployment, as the resource does not list its deployments | Available (WP-9.5) |
| Anthropic | Chat with tools, vision and reasoning; provider `anthropic`; key required; the models, their context sizes and what each can do come from the provider's listing; setting `thinking` (`adaptive`, the default, for current models, or `extended` for older ones). The API takes no temperature or nucleus sampling value | Available (WP-9.5) |
| Google Gemini | Chat, embedding, vision; provider `google`; key required (Gemini API); models from the provider's listing, with the widths of `gemini-embedding-001` and `text-embedding-004` from a catalogue; the API reports no tokens for embeddings | Available (WP-9.5) |
| Amazon Bedrock | Chat (the Converse API, with tools, vision and structured output) and embedding; provider `bedrock`; a region; setting `accessKeyId` with the access key's secret as the instance's key, or no key to sign with the host's own AWS credentials (an instance role, a workload identity); the provider's own models are offered, and any other model or inference profile the account may call is added by hand | Available (WP-9.5) |

With the Ollama plugin a developer can run the whole first journey without any cloud credential. To add a provider of your own, see [Writing a plugin](../extending/writing-a-plugin.md); a model behind any OpenAI-compatible endpoint needs no plugin at all.

## Reference

### Model metadata

Each model carries (FR-MOD-007): capabilities, context window, maximum output tokens, embedding dimensions (and selectable dimensions), reasoning support, tool-calling support, structured-output support. The metadata filters the selectors and drives token budgeting.

### Chat features

Chat supports streaming and tool calling (P0), and structured (JSON-schema) output, image input, and reasoning content kept separate from the answer (P1) (FR-MOD-011). Reasoning text never appears inside the answer field. Structured output is re-prompted once when the model returns invalid JSON.

### Token counting

Prism-RAG counts tokens with the model's own tokenizer when it is known (OpenAI encodings `cl100k` and `o200k` through `Microsoft.ML.Tokenizers`). Otherwise a fallback estimates conservatively — a token for every three letters or digits of a word or number, one for each other letter, symbol and unabsorbed space, two for each CJK character — and is flagged as approximate; it never counts fewer tokens than the OpenAI encodings. Budgets keep a safety margin of 5 % with an exact tokenizer and 10 % with the fallback (FR-MOD-016; WP-2.4).

### The API (available now, WP-2.1)

Every route acts in the workspace the request acts in (the `X-Workspace-Id` header, or the personal workspace). Owners and Admins (`ManageIntegrations`) manage instances and their models and set defaults; every member reads the catalogue, the defaults and the models a feature may choose.

| Route | Who | Purpose |
|---|---|---|
| `GET /api/v1/model-providers` | Every member | The catalogue: id, name, capabilities, settings schema and regions of each installed provider |
| `GET`, `POST /api/v1/provider-instances` | Owner, Admin | List the workspace's instances; create one (`providerId`, `name`, `baseUrl`, `region`, `settings`, `apiKey`). The key is kept in the secret store and answered only as `credentialHint`, such as `••••3f9a` |
| `GET`, `PATCH`, `DELETE /api/v1/provider-instances/{instanceId}` | Owner, Admin | Read, change (a field left out is kept; a key left out keeps the stored one) or delete an instance. A new key, base URL or region raises `credentialVersion` |
| `POST /api/v1/provider-instances/{instanceId}/check`, `POST /api/v1/provider-instances/check` | Owner, Admin | Check a saved instance, or an unsaved configuration whose key is kept for the check only; 7-second timeout |
| `GET /api/v1/provider-instances/{instanceId}/models[?refresh=true]` | Owner, Admin | The merged models: `discovered`, `preset` or `manual`, enabled or not, `stale` when the provider no longer lists one the workspace kept settings for |
| `POST /api/v1/provider-instances/{instanceId}/models` | Owner, Admin | Add a model by hand (`name`, `capabilities`, `contextWindow`, optional `maxOutputTokens`, `embeddingDimensions`) |
| `PATCH`, `DELETE /api/v1/provider-instances/{instanceId}/models/{name}` | Owner, Admin | Enable or disable a model (`{ "enabled": false }`); remove a manual one. The name may hold slashes |
| `GET /api/v1/default-models` | Every member | The default of each capability: `chat`, `embedding`, `rerank`, `vision`, `speech-to-text`, `text-to-speech`, `document-ocr` |
| `PUT`, `DELETE /api/v1/default-models/{capability}` | Owner, Admin | Set a default (`{ "model": "model@instance@provider" }`), or reset it |
| `GET /api/v1/models[?capability=]` | Every member | The enabled models of every instance that can do what is asked, for the features' selectors |
| `POST /api/v1/models/chat`, `POST /api/v1/models/embed` | Owner, Admin | The playground: a test prompt, its answer streamed; a test embedding |
| `GET /workspaces/{id}/usage`, `/usage/export`; `/model-groups` | | Usage available (WP-2.7); model groups designed, with WP-9.5 |

A default names its instance: renaming the instance renames the default, and deleting the instance removes it. A default must be enabled and able to do its capability (`vision` needs chat and vision).

| Error code | Status | When |
|---|---|---|
| `model.provider_unknown` | 400 | No installed plugin provides models under the id given |
| `model.invalid` | 400 | The settings do not meet the provider's schema, or another field is wrong; `errors` names each field, such as `settings.retries` |
| `model.reference_invalid` | 400 | Not a `model@instance@provider` reference, or a capability without a default |
| `model.instance_not_found`, `model.not_found` | 404 | No such instance in the workspace; no such model on the instance |
| `model.instance_name_taken`, `model.exists` | 409 | An instance of the provider with that name exists; a manual model of that name exists |
| `model.disabled`, `model.capability_missing` | 422 | The model chosen as a default is disabled, or cannot do the capability |
| `model.unavailable` | 503 | The provider could not be asked for its models and its plugin ships no presets |

**Platform defaults (FR-MOD-010).** An operator sets `PrismRag:Models:PlatformDefaults:<capability>` to a model reference, such as `PrismRag:Models:PlatformDefaults:chat = gpt-4o@main@openai` (environment variable `PrismRag__Models__PlatformDefaults__chat`). Every workspace created afterwards starts with these defaults; a host refuses to start when a key is not a capability with a default or a value is not a reference. The default names an instance by its name, so it applies once the workspace has an instance of that name.

### The CLI (available, WP-2.9)

| Command | Does |
|---|---|
| `prismrag provider catalog` | The providers this deployment can connect to |
| `prismrag provider instance list` | The workspace's instances, with the hint of each key |
| `prismrag provider instance add <provider> --name <n> [--base-url <url>] [--region <r>] [--setting name=value…] [--api-key-stdin]` | Add an instance; the key is read from standard input and never shown again |
| `prismrag provider instance check <id-or-name>` | Check that the deployment reaches the provider; exit code 1 when it does not |
| `prismrag provider instance remove <id-or-name> [--yes]` | Remove an instance |
| `prismrag provider models list <instance> [--refresh]` | The instance's models: source, enabled, capabilities, context window |
| `prismrag provider models enable|disable <instance> <model>` | Let features choose a model, or stop them |
| `prismrag provider models add <instance> <model> --capability <c>… --context-window <n> [--max-output-tokens <n>] [--dimensions <n>]` | Add a model by hand |
| `prismrag provider models remove <instance> <model> [--yes]` | Remove a model added by hand |
| `prismrag provider default get` | The default model of each capability |
| `prismrag provider default set <capability> <model@instance@provider>`, `reset <capability>` | Choose or reset a default |
| `prismrag model chat [--model <ref>] [--system <s>] [--max-output-tokens <n>] [prompt…]` | The playground: a prompt from the arguments or standard input |
| `prismrag model embed [--model <ref>] [--dimensions <n>] [text…]` | The playground: texts from the arguments or the lines of standard input |

An instance is named by its id or its name; when two instances share a name, give the id.

### Open points

- Showing an instance's account balance (FR-MOD-015, P3) is planned for WP-9.5 for providers that expose it.

## Related

- [Datasets and documents](datasets-and-documents.md) (embedding model per dataset) · [Chat assistants](chat-assistants.md) · [AI runtime](../architecture/ai-runtime.md) · [Port reference](../extending/port-reference.md)
- Requirements: [FR-MOD](../../../product/02-functional-requirements.md#2-model-providers-fr-mod)
- Design: [model gateway](../../../design/04-ai-runtime-agent-framework.md#2-model-gateway), [model selection rules](../../../design/04-ai-runtime-agent-framework.md#22-model-selection-rules)
- Work packages: [Phase 2](../../../implementation/03-phase-2-model-gateway.md); WP-9.5 in [Phase 9](../../../implementation/10-phase-9-general-availability.md); [status](../../../implementation/STATUS.md)
