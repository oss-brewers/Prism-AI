# Models through Prism Gateway

**Level:** Beginner → Advanced · **Status:** Built (phase C2: every model call goes through Prism Gateway since C2.3)

## In short

Prism-RAG does not talk to model providers. Every chat, embedding and rerank model it uses comes from **Prism Gateway**, the suite's model gateway, which Prism-RAG runs in process. The gateway owns the connections to providers, the catalogue of what each model can do, routes and defaults, credentials, retries, rate limits, quotas and the ledger of usage and cost. Prism-RAG asks it for a model by **target** and **feature**, for the caller's **tenant**.

So there are no provider instances to add in Prism-RAG and no model management routes: you configure Prism Gateway, and Prism-RAG uses what it offers.

## Key ideas

| Idea | What it means |
|---|---|
| **Connection** | A provider with an endpoint, a credential and settings, named under `Prism:Gateway:Connections:<name>`. Its name is the first half of a model reference: `ollama/llama3.2` is model `llama3.2` on connection `ollama` |
| **Model target** | What a template or a request names: `connection/model`, `route:<name>` (an ordered list of models with fallback, defined in the gateway), or `default:<kind>` (the tenant's or deployment's default chat, embedding or rerank model) |
| **Feature** | What a call is for, such as `ingestion.extract.contract-terms`, `retrieval.strategy.corrective.grade`, `answers.generate`. It picks a target when the call names none, and it tags the usage the gateway records |
| **Lane** | `interactive` for a caller's question, `background` for ingestion and compilation, so that background work does not starve answers |
| **Catalogue** | What each model is: kind, capabilities (structured output, image input, tools…), context window, embedding dimensions. A model the gateway cannot describe is refused with `model.unknown` |

## Configuring the models

The connections, routes, defaults and catalogue corrections are Prism Gateway's settings. A deployment that uses a local Ollama server for everything:

```json
"Prism": {
  "Gateway": {
    "Connections": { "ollama": { "Endpoint": "http://ollama:11434/", "AllowInsecureTransport": true } },
    "Defaults": { "Chat": "ollama/llama3.2", "Embedding": "ollama/nomic-embed-text" }
  },
  "Rag": {
    "Http": { "Outbound": { "AllowedHosts": [ "ollama" ] } }
  }
}
```

One that uses a cloud provider for answers and grading, and an OpenAI-compatible endpoint for embeddings:

```json
"Prism": {
  "Gateway": {
    "Connections": {
      "openai": { "Credential": "openai-key" },
      "embed":  { "Provider": "openai-compatible", "Endpoint": "https://embed.internal.example/v1/", "Credential": "embed-key" }
    },
    "Routes":   { "answers": [ "openai/gpt-4.1", "openai/gpt-4.1-mini" ] },
    "Defaults": { "Chat": "answers", "Embedding": "embed/bge-m3" },
    "Catalogue": { "embed/bge-m3": { "Kind": "Embedding", "EmbeddingDimensions": 1024 } }
  },
  "Rag": {
    "Models": { "Features": { "retrieval.strategy.corrective.grade": "openai/gpt-4.1-mini", "ingestion.extract": "route:answers" } }
  }
}
```

| Setting | Meaning |
|---|---|
| `Prism:Gateway:Connections:<name>:Provider` | `openai`, `openai-compatible`, `ollama`, or another provider Prism Gateway has; by default the provider whose identifier is the connection's name |
| `…:Endpoint` | The base address; `https` unless `AllowInsecureTransport` is true |
| `…:Credential` | The **name** of a secret, never its value. Prism-RAG gives the gateway its own secret store to read it from: the deployment's secret store plugin (`Prism:Rag:Plugins:SecretStore`). A provider whose credential is optional, such as Ollama, needs none |
| `Prism:Gateway:Routes:<name>`, `Defaults:<Kind>` | Routes with fallback; the default model of each kind |
| `Prism:Gateway:Catalogue:<connection>/<model>` | Corrections for a model the provider does not describe, such as one on an OpenAI-compatible endpoint: its kind, capabilities, context window, embedding dimensions |
| `Prism:Gateway:Stores:PostgreSql:ConnectionString` | Where the gateway keeps its catalogue and ledger; Prism-RAG's database when not given |
| `Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport` | Whether the gateway's store accepts a connection without TLS verification of the server. On Prism-RAG's own database it follows Prism-RAG's connection unless set; a database given to the gateway alone needs TLS unless this is true. On Prism-RAG's database the gateway's sessions start in the role `prism_gateway_app`, which the migrator grants to the role it runs as |
| `Prism:Rag:Models:Features:<feature prefix>` | The target of a feature, or of every feature under a prefix, for calls that name none. The longest matching prefix wins; then the default of the kind |
| `Prism:Rag:Http:Outbound:AllowedHosts`, `AllowPrivateNetworks` | Prism-RAG's outbound guard also guards the gateway's endpoints: an endpoint on a loopback, private, link-local or metadata address is refused unless its host is allowed |

Tenants may have connections, routes and defaults of their own, within what the deployment permits, in their gateway settings. Prism Gateway's own documentation lists its full configuration: connections and credentials, the catalogue, routes, resilience, rate limits and quotas.

### Describing a model

The gateway describes a model from its provider's shipped table, then from the provider's own answer, then from the operator's corrections under `Prism:Gateway:Catalogue`. A model none of them describes is refused with `model.unknown`, and the gateway never assumes a capability: an extraction needs structured output, a vision parser image input. A dataset records its embedding model's dimensions when it is created, from the catalogue.

## Where Prism-RAG uses models

| Feature | Used by | Lane |
|---|---|---|
| `ingestion.embed` | The embed stage | Background |
| `ingestion.enrich.<enricher>` | Keywords, questions, summaries, tags, metadata | Background |
| `ingestion.extract.<template>` | Each extraction template, by its name | Background |
| `ingestion.vision`, `ingestion.ocr`, `ingestion.transcribe` | Describing images and pages, recognising scanned text, transcribing audio | Background |
| `compilation.<kind>`, `compilation.embed` | Each compiler (`tree`, `wiki`, `timeline`, `graph`, `communities`, …), and embedding what it compiled | Background |
| `retrieval.embed` | Embedding a question | Interactive |
| `retrieval.rewrite`, `retrieval.expand`, `retrieval.filter`, `retrieval.tags` | Optional steps of the pipeline: rewriting a follow-up question with its history, expanding a question, inferring a metadata filter, inferring tags | Interactive |
| `retrieval.rerank` | The reranker, when a dataset or request names a rerank model | Interactive |
| `retrieval.strategy.corrective.grade`, `retrieval.strategy.corrective.rewrite`, `retrieval.strategy.graph.map`, `retrieval.sql` | The strategies | Interactive |
| `answers.generate`, `answers.cite`, `answers.check` | Answers, citation attribution by similarity, and the answer check | Interactive |
| `memory.extract`, `memory.embed` | Memory extraction, and embedding memory items and queries | Background |
| `evaluation.grade` | Evaluation runs | Interactive |
| `knowledge.embedding_check` | Checking an embedding model against a dataset's vectors | Interactive |

A template names a model for its own stages (`models.chat`, an extraction's `model`, an answer's `model`) as a target; a route is deliberately not pinned when the template is published, so the operator can change what it points at. Template validation checks that each target parses and resolves in the tenant's settings (`TPL-501`, `TPL-502`), and that the model can do what the stage needs (`TPL-503`).

## What crosses to the gateway

Each call carries the tenant, the feature, the lane, the deadline, and, when the caller sent them in `X-Prism-Run-Id` and `X-Prism-Session-Id`, the caller's run and session, so that an agent's run shows the retrievals and model calls made for it. The gateway retries; Prism-RAG does not. A refusal passes through with the gateway's code and its `retryable`: `model.not_configured`, `model.unknown`, `model.capability_missing`, `quota.*`, `rate_limited`, `gateway.unavailable`. Prism-RAG keeps no usage or cost of its own: they are in the gateway's ledger, by tenant and feature.

Retrieval that needs no model step still works when every model is unreachable, except for embedding the question: keyword search, metadata search, reading chunks and navigation keep answering.

## Related

- [Quick start](../quickstart.md), step 3 · [Configuration](../operate/configuration.md) · [Templates and skills](templates-and-skills.md) · [Retrieval strategies](retrieval-strategies.md)
- Prism Gateway: [connections and credentials](../../../../Prism-Gateway/docs/guides/connections-and-credentials.md), [the catalogue](../../../../Prism-Gateway/docs/guides/catalogue.md)
- Low-level design: [L01, section 5, the model path](../../../design/low-level-design/L01-contracts.md)
