# Model providers

**Level:** Beginner → Advanced · **Status:** Designed — arrives with Phase 2, WP-2.1 to WP-2.9 (release R1); rerank with WP-5.10 (R2); more providers, model groups and balances with WP-9.5 (R3). Nothing on this page can be used yet.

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

### Connecting a provider (designed, WP-2.1 and WP-2.9)

A workspace Owner or Admin (role matrix: "Manage model providers, default models") will:

1. Open **Settings → Model providers**. The catalogue shows one card per installed provider plugin; installing a plugin adds its provider without other changes (FR-MOD-001).
2. **Add an instance**: a name (unique per workspace and provider), and the settings the plugin's schema asks for — typically an API key, a base URL, a region and provider-specific extras. The form is drawn from that schema.
3. **Check connection**, before or after saving. The plugin makes a minimal call with a **7-second** timeout; an invalid key returns a clear message that contains no secret (FR-MOD-005).
4. See the instance's **models**: discovered from the provider's listing API when it has one (cached for 10 minutes), otherwise from a preset catalogue shipped with the plugin. A locally hosted model can be added by hand with its type and context size (FR-MOD-006).
5. **Enable or disable** models per instance. A disabled model disappears from every selector and is rejected by the API (FR-MOD-008).

Credentials are encrypted at rest through the secret store, never returned by any API after creation (only a masked suffix is shown), and never logged (FR-MOD-004). Changing a credential or the endpoint gives the instance a new credential version, which retires every cached client built with the old one.

### Choosing default models (designed, WP-2.1, WP-2.2)

The **Default models** panel has one selector per capability: chat, embedding, rerank, vision, speech-to-text, text-to-speech and OCR (FR-MOD-009). A default must be an enabled model with that capability.

Which model a feature uses:

1. The model named on the resource (an assistant, a node, a dataset, a memory).
2. Otherwise the workspace default for the capability.
3. Otherwise the **platform default** that the operator configured (FR-MOD-010); new workspaces start with the operator's defaults.
4. Otherwise the operation fails with `model.not_configured`.

A **shared** resource resolves its models in its owner's workspace, so members can use a shared agent without configuring providers themselves. A model without the needed capability (for example a non-vision model for an image) is refused when you configure it and again at run time.

Example: creating a dataset without choosing an embedding model uses the workspace's default embedding model.

### Trying a model (designed)

A **playground** lets an admin send a test prompt (streaming) or an embedding request to any configured model and see the output and token usage (WP-2.9, R1). Rerank, transcription and synthesis tabs follow (WP-9.5, R3). From the terminal: `prismrag model chat` and `prismrag model embed`.

### Usage (designed, WP-2.7)

Every model call records input, output, cached and reasoning tokens and a call count, per workspace, user, model and **feature** (`chat`, `ingestion.embed`, `enrichment.keywords`, …) (FR-MOD-014). Owners and Admins see a usage report by day, feature, model and user, with CSV export. Recording never slows the call down. Documents, pages and storage join the report, with quotas, in WP-9.3; see [Administration](administration.md).

### Limits and resilience (designed, WP-2.3, WP-2.8)

- **Retries**: transient and rate-limit errors are retried at most 3 times, with exponential backoff and jitter, honouring the provider's `Retry-After`. A streamed answer is never retried once its first token has arrived.
- **Rate limits per instance**: request and token budgets from the model's metadata or settings. Interactive work (chat) fails fast beyond a short wait; background work (ingestion, compilation) waits in a lower-priority lane.
- **Circuit breaker**: an instance that keeps failing is marked unhealthy and calls stop for a while; its state is shown to admins as provider health (degraded, never failing readiness).
- **Timeouts**: a total and a per-attempt timeout on every call.
- **Safety**: user-supplied base URLs are checked against server-side request forgery.

Errors you may see: `model.unavailable`, `model.rate_limited`, `model.timeout`, `model.auth_failed`, `model.bad_request`, `model.not_configured`.

### Model groups (designed, WP-9.5, R3)

A **model group** is an ordered list of models used as a failover chain: if the first is unavailable, rate-limited or times out before its first token, the next is tried, and the failover is recorded in usage (FR-MOD-013). A group can be used wherever a model reference is accepted.

## Providers

| Provider plugin | Capabilities | Arrives with |
|---|---|---|
| OpenAI | Chat, embedding, speech-to-text, text-to-speech | WP-2.5 (R1) |
| OpenAI-compatible (vLLM, LM Studio, LocalAI, gateways and routers) | Chat, embedding; requires a base URL, key optional; per-instance switches `supportsTools`, `supportsJsonSchema`, `streamUsage`, `reasoningTagStyle` | WP-2.5 (R1) |
| Ollama | Chat, embedding; models listed from the local server, context size from model info | WP-2.6 (R1) |
| Generic HTTP rerank (Cohere-, Jina-, Voyage-style and text-embeddings-inference) | Rerank | WP-5.10 (R2) |
| Azure OpenAI / Azure AI Foundry | Chat, embedding, speech; key or managed identity; deployments as models | WP-9.5 (R3) |
| Anthropic | Chat with tools, vision and reasoning | WP-9.5 (R3) |
| Google Gemini | Chat, embedding, vision | WP-9.5 (R3) |
| Amazon Bedrock | Chat, embedding | WP-9.5 (R3) |

With the Ollama plugin a developer can run the whole first journey without any cloud credential. To add a provider of your own, see [Writing a plugin](../extending/writing-a-plugin.md); a model behind any OpenAI-compatible endpoint needs no plugin at all.

## Reference

### Model metadata

Each model carries (FR-MOD-007): capabilities, context window, maximum output tokens, embedding dimensions (and selectable dimensions), reasoning support, tool-calling support, structured-output support. The metadata filters the selectors and drives token budgeting.

### Chat features

Chat supports streaming and tool calling (P0), and structured (JSON-schema) output, image input, and reasoning content kept separate from the answer (P1) (FR-MOD-011). Reasoning text never appears inside the answer field. Structured output is re-prompted once when the model returns invalid JSON.

### Token counting

Prism-RAG counts tokens with the model's own tokenizer when it is known (OpenAI encodings `cl100k` and `o200k` through `Microsoft.ML.Tokenizers`). Otherwise a fallback estimates conservatively — characters ÷ 3 for Latin scripts, one token per character for CJK — and is flagged as approximate. Budgets keep a safety margin of 5 % with an exact tokenizer and 10 % with the fallback (FR-MOD-016; WP-2.4).

### Designed API

Routes as listed in WP-2.1 and WP-2.7 (designed shape; writes need Owner or Admin, reads of usable models any member):

| Route | Purpose |
|---|---|
| `GET /model-providers` | The catalogue |
| `/provider-instances` | Create, list, read, update, delete instances |
| `POST /provider-instances/{id}/check`, `POST /provider-instances/check` | Check a saved or an unsaved configuration |
| `GET /provider-instances/{id}/models` | Effective model list |
| `PATCH`, `DELETE /provider-instances/{id}/models/{name}` | Enable or disable; remove a manual model |
| `/default-models` | Get, set, reset per capability |
| `GET /models?capability=` | Usable models for selectors |
| `GET /workspaces/{id}/usage`, `/usage/export` | Usage report, CSV |
| `/model-groups` | Model groups (WP-9.5) |

The product's resource table ([product 05 §2](../../../product/05-api-and-integration-surface.md#2-resource-model)) places instances and defaults under the workspace (`/workspaces/{id}/provider-instances`, `/workspaces/{id}/default-models`), while WP-2.1 lists them at the root, scoped by the request's workspace. The paths will be fixed by the committed API description when WP-2.1 is built.

### Designed CLI (WP-2.9)

`prismrag provider catalog`, `provider instance list|add|check|remove`, `provider models list|enable|disable|add|remove`, `provider default get|set|reset`, `model chat|embed`.

### Open points

- The configuration key through which an operator sets platform default models (FR-MOD-010) is not named in the design.
- Showing an instance's account balance (FR-MOD-015, P3) is planned for WP-9.5 for providers that expose it.

## Related

- [Datasets and documents](datasets-and-documents.md) (embedding model per dataset) · [Chat assistants](chat-assistants.md) · [AI runtime](../architecture/ai-runtime.md) · [Port reference](../extending/port-reference.md)
- Requirements: [FR-MOD](../../../product/02-functional-requirements.md#2-model-providers-fr-mod)
- Design: [model gateway](../../../design/04-ai-runtime-agent-framework.md#2-model-gateway), [model selection rules](../../../design/04-ai-runtime-agent-framework.md#22-model-selection-rules)
- Work packages: [Phase 2](../../../implementation/03-phase-2-model-gateway.md); WP-9.5 in [Phase 9](../../../implementation/10-phase-9-general-availability.md); [status](../../../implementation/STATUS.md)
