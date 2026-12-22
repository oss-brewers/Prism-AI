# Phase 2 — Model Gateway

**Goal.** Any feature can obtain a ready-to-use, metered, rate-limited, resilient model client from a model reference, and a workspace admin can configure providers and default models.

**Milestone.** M2 — Models talk. **Release.** R1 (part). **Effort.** ≈ 11 engineer-weeks.

**Entry criteria.** Phase 1 work packages 1.1–1.6, 1.10, 1.11 complete. (Can start in parallel with 1.7–1.9, 1.12.)

**Exit criteria.**

1. A workspace admin adds a provider instance, checks the connection, sees models, and sets default chat and embedding models through the API, CLI and UI.
2. `IModelResolver` returns clients whose calls are metered, rate-limited, traced and resilient, proven with scripted HTTP providers.
3. `TCK-MODEL-CHAT` and `TCK-MODEL-EMBED` pass for the OpenAI, OpenAI-compatible and Ollama plugins.
4. No secret appears in any API response, log or trace during the phase's test suites.

| WP | Title | Size | Depends on |
|---|---|---|---|
| 2.1 | Provider catalogue, instances and models | L | 1.6, 1.10, 1.11 |
| 2.2 | Model resolver and client cache | M | 2.1 |
| 2.3 | Gateway pipeline | L | 2.2 |
| 2.4 | Tokenizers and token budgeting | M | 0.4 |
| 2.5 | Model conformance kits; OpenAI and OpenAI-compatible plugins | L | 2.3 |
| 2.6 | Ollama plugin | S | 2.5 |
| 2.7 | Usage metering and reporting | M | 2.3 |
| 2.8 | Provider resilience and error mapping | M | 2.5 |
| 2.9 | Settings UI and CLI for models | M | 2.1, 1.12 |

---

### WP-2.1 — Provider catalogue, instances and models

**Requirements:** FR-MOD-001…010 · **Depends on:** 1.6, 1.10, 1.11 · **Size:** L

**Code** — module `Models`

| Layer | Type | Responsibility |
|---|---|---|
| Contracts | `ModelRef` (with `Parse`/`ToString` for `model@instance@provider`), `ModelUse`, `ModelsErrorCodes`, DTOs | Public vocabulary |
| Domain | `ProviderInstance` (aggregate) → `InstanceModel` | Name unique per workspace and provider; settings validated against the plugin's schema; `SecretRef`; `CredentialVersion` incremented on every change a client is made from (credential, endpoint, region, settings); enable/disable model; add manual model |
| | `DefaultModels` (aggregate per workspace) | One reference per capability; must be enabled and capable |
| | `ModelCatalogMerger` (domain service) | Merge discovered models, plugin presets and stored overrides into the effective model list |
| Application | `ListProvidersQuery` | From `IModelProviderPlugin` descriptors (catalogue) |
| | `CreateInstanceCommand`, `UpdateInstanceCommand`, `DeleteInstanceCommand` | Stores credentials through `ISecretStore`; never returns them |
| | `CheckConnectionCommand` | Calls the plugin with a 7 s timeout; works on saved and unsaved configuration |
| | `ListInstanceModelsQuery` | Discovery (cached 10 min) merged with presets and overrides |
| | `SetModelEnabledCommand`, `AddManualModelCommand`, `RemoveManualModelCommand` | |
| | `GetDefaultModelsQuery`, `SetDefaultModelCommand`, `ResetDefaultModelCommand` | |
| | `ListUsableModelsQuery(capability)` | Enabled models across instances for selectors |
| Infrastructure | `ModelsDbContext`, configurations | Tables of design 02 §4.2 |
| | `PlatformDefaultModelsSeeder` | Applies operator-configured defaults to new workspaces (`WorkspaceCreated` handler) |
| Endpoints | `/model-providers`, `/provider-instances` (CRUD), `/provider-instances/{id}/check`, `/provider-instances/check` (unsaved), `/provider-instances/{id}/models` (GET, POST manual), `/provider-instances/{id}/models/{name}` (PATCH enable, DELETE manual; the name may hold slashes), `/default-models`, `/default-models/{capability}` (PUT, DELETE), `/models?capability=`, all in the workspace the request acts in | Owners and admins (`ManageIntegrations`) for instances, their models and writes; any member for the catalogue, the defaults and the usable models |

**Tests** — `PrismRag.Models.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ModelRefTests` | Unit | parse three-part reference · model names containing `@` or `/` handled by splitting from the right · invalid forms rejected · round-trip |
| `ProviderInstanceTests` | Unit | settings validated against schema · credential change bumps version · disable model · manual model requires capability and context size · duplicate manual model rejected |
| `DefaultModelsTests` | Unit | set requires enabled and capable model · reset clears · one per capability |
| `ModelCatalogMergerTests` | Unit | discovered + preset union · override changes capabilities · disabled flag applied · manual models included · removed upstream model with override is kept and flagged |
| `InstanceCommandsTests` | Component (fake provider plugin, in-memory secret store) | create stores secret and returns masked suffix · update without credential keeps old secret · delete removes secret · duplicate name rejected · only admin/owner allowed · instance of an unknown provider rejected |
| `CheckConnectionTests` | Component | success · invalid key maps to clear error without echoing the key · timeout after 7 s (fake time) · unsaved configuration path |
| `ListModelsTests` | Component | discovery cached · refresh bypasses cache · provider without listing uses presets |
| `DefaultModelsEndpointsTests` | Component | set, get, reset · new workspace receives platform defaults · feature without explicit model resolves default (via `ResolveDefaultAsync`) |
| `ModelsSecretLeakTests` | Component | no response body, log record or span attribute contains the fixture key |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component -Project PrismRag.Models.Tests`, `test-security`

**Done when:** exit criterion 1 holds through the API; isolation seeder registered for provider instances.

---

### WP-2.2 — Model resolver and client cache

**Requirements:** FR-MOD-009; design 04 §2 · **Depends on:** 2.1 · **Size:** M

**Code** — module `Models`

| Type | Responsibility |
|---|---|
| `IModelResolver`, `ModelResolutionException`, `ProviderInstanceChanged` (contracts) | As specified in design 04 §2; a failure carries its `Error` with a `model.` code; the event is published when an instance changes what its clients are made from, or is deleted |
| `ModelResolver` | Resolve reference → instance + effective `ModelDescriptor` → provider plugin factory → raw client → gateway pipeline (WP-2.3); capability check, including what `ModelUse.Requires` adds; owner-workspace resolution for shared resources (`InWorkspace(owningWorkspace)`, the explicit owning workspace argument of callers that act on shared resources) |
| `ModelClientCache` | Keyed by (workspace, instance id, model, credential version, kind of client); sliding expiry of 30 minutes; a newer credential version drops the older clients; disposes evicted clients; hands out clients whose disposal leaves the cached one open; invalidated by `ProviderInstanceChanged` (`ModelClientCacheInvalidator`, consumer `models.client_cache`) |
| `ModelSelectionRules` | Explicit → workspace default → platform default → error `model.not_configured` |

**Tests** — `PrismRag.Models.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ModelResolverTests` | Component | returns chat client for chat-capable model · embedding generator for embedding model · capability mismatch → `model.capability_missing` · disabled model rejected · unknown instance → not found · default used when reference absent · no default → `model.not_configured` |
| `ModelClientCacheTests` | Unit | same key returns same client · credential version change creates new client and disposes old · event invalidates · sliding expiry (fake time) · a handed-out client's disposal leaves the cached one open |
| `ModelSelectionRulesTests` | Unit | named first · workspace default · platform default · none → `model.not_configured` |
| `SharedResourceResolutionTests` | Component | resolution in the owning workspace succeeds for a member who has no instances of their own · never resolves across workspaces without the explicit owner argument |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`

**Done when:** every model client used anywhere in the solution is obtained from `IModelResolver` (architecture test `Model_clients__are_obtained_only_from_the_model_resolver`: no other project calls provider factories).

---

### WP-2.3 — Gateway pipeline

**Requirements:** FR-MOD-011, 012, 014; NFR-OBS-003; design 04 §2.1 · **Depends on:** 2.2 · **Size:** L

**Code** — module `Models` (`Gateway` namespace)

| Type | Responsibility |
|---|---|
| `UsageMeteringChatClient : DelegatingChatClient` | Captures `UsageDetails` (non-streaming and aggregated from streaming updates), latency, outcome (`UsageRecord.Outcome`: succeeded, failed, cancelled); writes a `UsageRecord` to `UsageChannel`; tags with `ModelUse` (feature and resource), workspace and user; made for each call, over the cached pipelines |
| `RateLimitingChatClient` | Per-instance request and token budgets (token bucket from the instance's `requestsPerMinute` and `tokensPerMinute` settings or the model's metadata); two lanes, chosen by `ModelUse.Lane`: interactive (fail fast with `ThrottledPortException` beyond a short wait) and background (waits); reserves estimated tokens, reconciles with actual usage |
| `RedactionChatClient` | Applies `IRedactor` to outbound text content when configured |
| `ChatClientPipelineBuilder` | Composes: metering (per call) → redaction → OpenTelemetry (framework, content capture per policy) → rate limiting → function invocation (when tools are present; iteration cap) → provider client; `ChatPipelines` keeps the built pipelines with the cached provider client |
| `UsageMeteringEmbeddingGenerator`, `RateLimitingEmbeddingGenerator`, `BatchingEmbeddingGenerator` | Embedding equivalents; batching splits inputs by the model's max inputs and max tokens per request, preserves order, runs batches with bounded concurrency |
| `EmbeddingPipelineBuilder` | Composition for embeddings |
| `UsageChannel` + `UsageFlushService` | Bounded channel; batch flush to `IUsageSink`; drop-oldest with a counter under sustained backpressure; `DiscardingUsageSink` stands in until the usage store of WP-2.7 |
| `ReasoningNormalizer` (in `PrismRag.Plugins.Sdk`) | Helper for plugins: turns inline reasoning tags into `TextReasoningContent` |
| `TelemetryContentPolicy` | Resolves capture on/off per deployment (`PrismRag:Models:Gateway:CaptureContent`) and workspace (setting `telemetry.capture_model_content`) |
| `GatewayOptions` | `PrismRag:Models:Gateway`: content capture, tool iterations, the interactive wait, the usage queue and batches, embedding concurrency |

**Tests** — `PrismRag.Models.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `UsageMeteringChatClientTests` | Unit | non-streaming usage recorded · streaming usage aggregated from final update · failure recorded with outcome and no tokens · cancellation recorded as cancelled · `ModelUse` and workspace tags present |
| `RateLimitingChatClientTests` | Unit (fake time) | within budget passes · exceeding request rate waits (background) · interactive lane fails fast after max wait with retry-after · token reservation reconciled downward and upward · two instances have independent budgets |
| `ChatClientPipelineOrderTests` | Unit | decorators applied in documented order (probe decorators record entry order) · tools present → function invocation included with iteration cap · no tools → not included |
| `BatchingEmbeddingGeneratorTests` | Unit | splits by max inputs · splits by token budget · preserves order across batches · single oversize input passed alone and flagged · bounded concurrency respected · empty input returns empty |
| `UsageFlushServiceTests` | Unit | flushes on size and on interval · sink failure retried · overflow increments drop counter and never blocks callers |
| `ReasoningNormalizerTests` | Unit | inline tags split into reasoning and text across chunk boundaries · no tags unchanged · unclosed tag at end handled |
| `TelemetryShapeTests` | Component | a call produces a span with generative-AI attributes (operation, model, token usage) · content absent by default · content present when both switches are on, after redaction |
| `GatewayThroughResolverTests` | Component | a scripted call through the resolver writes one usage record and one span per call and keeps to the instance's limit · an embedding call is batched and metered |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`

**Done when:** a scripted provider call through the resolver yields exactly one usage record, one span with the expected attributes and respects configured limits.

---

### WP-2.4 — Tokenizers and token budgeting

**Requirements:** FR-MOD-016; FR-CHAT-009 · **Depends on:** 0.4 · **Size:** M

**Code** — `PrismRag.Infrastructure/Text` (shared service, contract in `PrismRag.Models.Contracts`)

| Type | Responsibility |
|---|---|
| `ITokenCounter` | `string Name`, `bool IsApproximate`, `int Count(string text)`, `int Count(IEnumerable<ChatMessage>)` (each message's text and four tokens of framing, and three for the reply's priming), `string Truncate(string text, int maxTokens)`, `IReadOnlyList<Range> Split(string text, int maxTokens)` |
| `ITokenCounterProvider` | `ITokenCounter For(ModelDescriptor model)` selecting by `TokenizerId`, with a fallback counter; `TokenCounterProvider` registered by the Models module |
| `TiktokenTokenCounter` | Over `Microsoft.ML.Tokenizers` encodings (cl100k, o200k) |
| `FallbackTokenCounter` | Conservative estimate flagged as approximate: ASCII letters and digits ÷ 3 per word or number, a token for each ASCII symbol and for each space a following letter does not absorb, one for each other letter of the alphabetic scripts, two for each character of CJK, of other scripts and of other symbols (per-character, as cl100k takes up to two), three outside the basic plane |
| `TokenBudget` | Value type: window, reserved output, safety margin (5 % exact, 10 % approximate); `Allocate(prompt, history, question)` implementing design 06 §12 step 4, failing with `TokenBudgetErrorCodes.ContextTooSmall` (`context.too_small`) |
| `MessageFitter` | Fits history (whole turns, most recent first; a turn is a user's message and what answers it) and passages (rank order, stopping at the first that does not fit) into allocations; returns what was dropped (`FittedHistory`, `FittedPassages<T>`) |

**Tests** — `PrismRag.Infrastructure.Tests/Text`

| Test class | Tier | Cases |
|---|---|---|
| `TiktokenTokenCounterTests` | Unit | known strings match reference counts · truncate never exceeds limit and never splits a surrogate pair · split ranges cover the text exactly |
| `FallbackTokenCounterTests` | Unit | never under-counts against the exact counter on a fixture set (property test) · CJK counted per character |
| `TokenBudgetTests` | Unit | allocation formula · margin differs for approximate counters · negative knowledge budget → error `context.too_small` · history capped at 30 % |
| `MessageFitterTests` | Unit | keeps most recent whole turns · drops oldest first · passages added in rank order until budget · reports truncation counts |
| `TokenCounterProviderTests` | Unit | selects by tokenizer id · unknown id → fallback flagged approximate |

**Coverage:** core thresholds · **Verify:** `test-unit`

**Done when:** budgeting never produces a request above the window in a property test over random prompts, histories and passages.

---

### WP-2.5 — Model conformance kits; OpenAI and OpenAI-compatible plugins

**Requirements:** FR-MOD-011, 017; FR-EXT-006 · **Depends on:** 2.3 · **Size:** L

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Conformance` | `ChatModelConformanceTests<TFixture>` (`TCK-MODEL-CHAT`) | Cases below; the fixture (`ChatModelFixture`) supplies a factory, an instance on a scripted HTTP server and an `IChatWire` that scripts the server in the provider's wire protocol |
| | `EmbeddingModelConformanceTests<TFixture>` (`TCK-MODEL-EMBED`) | Cases below; `EmbeddingModelFixture` with an `IEmbeddingWire` |
| | `ProviderHttpScript` | WireMock (`WireMock.Net.Minimal`) helpers: scripted responses per path, streaming bodies, error statuses, delays that hold no server thread, recorded requests |
| `PrismRag.Plugins.Models.OpenAI` | `OpenAIProviderPlugin : IModelProviderPlugin, IModelPresets, IChatModelFactory, IEmbeddingModelFactory, ISpeechToTextModelFactory, ITextToSpeechModelFactory` | Descriptor with settings schema (organisation, project, timeout, rate limits; the key is the instance's credential and a base URL override its endpoint); model listing; preset catalogue with capabilities and context sizes (embedded resource `presets.json`); chat through the official SDK and the `Microsoft.Extensions.AI.OpenAI` adapter |
| | `OpenAIErrorMapper`, `ErrorMappingChatClient` | SDK and HTTP errors → `PortException` subclasses with retry-after |
| `PrismRag.Plugins.Models.OpenAICompatible` | `OpenAICompatibleProviderPlugin`, `CompatibleQuirks`, `QuirksChatClient` | Requires base URL; optional key; per-instance quirks (`supportsTools`, `supportsJsonSchema`, `streamUsage`, `reasoningTagStyle`: `none`, `think`, `reasoning`); model listing via `/models` with manual fallback |
| | Shared base in `…Models.OpenAI.Common` | `OpenAIConnection` (client construction; the key from the secret store once per client; the SDK's retries off), `OpenAIEmbeddingGenerator` (vectors in the order of the inputs by index), `OpenAIModels` (listing, check, capabilities from names, presets), the speech adapters, and the mapping, reused by both |

**Tests**

Kit cases:

| Kit | Cases |
|---|---|
| `TCK-MODEL-CHAT` | non-streaming response text · streaming yields ordered deltas and a final usage update · system + user + assistant history sent in order · temperature, top-p, max tokens mapped · tool call round trip (model requests tool → result returned → final answer) when capability declared · structured output returns schema-valid JSON when declared · image input sent when vision declared · reasoning content separated when declared · cancellation stops the HTTP request · 401 → `PermanentPortException` (auth) · 429 with `Retry-After` → `ThrottledPortException` carrying the delay · 500/503 → `TransientPortException` · timeout → `TransientPortException` · malformed stream → `PermanentPortException` without crash |
| `TCK-MODEL-EMBED` | one vector per input in input order · dimensions equal descriptor · requested dimensions honoured when selectable · usage reported · empty input rejected locally · error mapping as above |

| Project | Test class | Tier | Cases |
|---|---|---|---|
| `PrismRag.Plugins.Models.OpenAI.Tests` | `OpenAIChatConformance`, `OpenAIEmbeddingConformance` | Conformance | derive the kits |
| | `OpenAIProviderPluginTests` | Unit | descriptor schema valid · preset catalogue loads · list models merges API and presets · check connection success and failure |
| | `OpenAIErrorMapperTests` | Unit | retry-after in milliseconds, seconds and dates · each kind of failure · the instance's timeout |
| `PrismRag.Plugins.Models.OpenAICompatible.Tests` | `CompatibleChatConformance`, `CompatibleQuirkyChatConformance`, `CompatibleEmbeddingConformance` | Conformance | derive the kits with quirks off and on |
| | `QuirksTests` | Unit | `supportsTools=false` hides tool capability · `streamUsage=false` sends no `stream_options`, estimates usage and flags it approximate · reasoning tag style normalised across chunks · no listing → models by hand · no base URL → told to enter one |
| Both | `LiveSmokeTests` | Live | one chat and one embedding call against a real endpoint when credentials are present (`PRISMRAG_LIVE_OPENAI_API_KEY`; `PRISMRAG_LIVE_COMPATIBLE_BASE_URL` with its models and key) |

**Coverage:** plugins ≥ 80 % line · **Verify:** `test-conformance`

**Done when:** exit criterion 3 holds for both plugins; cassettes for the Live tier are recorded and scrubbed.

---

### WP-2.6 — Ollama plugin

**Requirements:** FR-MOD-006, 017 · **Depends on:** 2.5 · **Size:** S

**Code** — `PrismRag.Plugins.Models.Ollama`: `OllamaProviderPlugin` (descriptor: base URL, default `http://localhost:11434`; settings `timeoutSeconds` (300 by default, as a model may first load), `requestsPerMinute`, `tokensPerMinute`; listing from the local tag list with capabilities from each model's description at `/api/show`, or its name when it has none; chat and embedding factories over the Ollama client's `IChatClient` / `IEmbeddingGenerator`; context size and embedding width from model info; an HTTP handler that adds an optional key and maps error statuses with their retry-after, and an error mapper).

**Tests** — `PrismRag.Plugins.Models.Ollama.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `OllamaChatConformance`, `OllamaEmbeddingConformance` | Conformance | derive the kits against a scripted server |
| `OllamaProviderPluginTests` | Unit | lists local models with inferred capabilities · unreachable server → clear connection error · manual model addition path |
| `OllamaContainerSmokeTests` | Integration (opt-in, nightly: `PRISMRAG_OLLAMA_SMOKE_URL`) | a small model pulled into a container answers a prompt and embeds text |

**Coverage:** ≥ 80 % line · **Verify:** `test-conformance`

**Done when:** a developer with a local model server can complete exit criterion 1 without any cloud credential.

---

### WP-2.7 — Usage metering and reporting

**Requirements:** FR-MOD-014; FR-ADM-006 (part) · **Depends on:** 2.3 · **Size:** M

**Code** — module `Models` and `Platform`

| Type | Responsibility |
|---|---|
| `DatabaseUsageSink : IUsageSink` (default, in `Models`) | Bulk insert into partitioned `usage_events`, each workspace's records in its scope, in chunks of 500 |
| `UsageRollup` + `UsageRollupService` | Scheduler-role job, hourly: aggregate yesterday and today into `usage_daily`; idempotent upsert in a system scope |
| `PartitionMaintenance` (Infrastructure) + `PartitionMaintenanceJob` (Platform) | Daily on the scheduler role: creates the coming months' partitions and drops expired ones for all partitioned tables (`AddPartitionedTable`), with the login that owns them; never the current or the default partition |
| `UsageReportQuery` | Group by day × feature × model × user with totals, from the events for the kept months and from `usage_daily` before them; a year at most (`usage.range_invalid`); CSV export (`UsageCsv`) |
| Endpoints | `/workspaces/{workspaceId}/usage`, `/workspaces/{workspaceId}/usage/export` (`Permission.ViewUsage`: owners and admins) |

**Tests** — `PrismRag.Models.Tests`, `PrismRag.Platform.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `DatabaseUsageSinkTests` | Component | batch inserted · workspace scope enforced · large batch chunked |
| `UsageRollupJobTests` | Component (fake time) | aggregates correctly · re-run does not double count · late events for a closed day are included on the next run |
| `UsageReportTests` | Component | totals equal the sum of recorded scripted calls · filters by date, feature, model · CSV shape · only admin/owner |
| `PartitionMaintenanceTests` (`PrismRag.Infrastructure.Tests`) | Integration | creates future partitions · drops partitions beyond retention · never drops the current partition |

**Coverage:** core thresholds · **Verify:** `test-component`, `test-integration`

**Done when:** a controlled run of N scripted calls yields a usage report whose totals match exactly.

---

### WP-2.8 — Provider resilience and error mapping

**Requirements:** FR-MOD-012; NFR-AVAIL-006; design 07 §9 · **Depends on:** 2.5 · **Size:** M

**Code**

| Project | Type | Responsibility |
|---|---|---|
| `PrismRag.Abstractions` | `IProviderHttpClientFactory`; `AuthenticationPortException`, `TimeoutPortException` | The port through which a model plugin gets the HTTP client of an instance, with an optional handler of its own outermost; the two failures the error mapping tells apart |
| `PrismRag.Infrastructure/Resilience` | `ProviderHttpClients`, `AddProviderResilience`, `ProviderHttpOptions` | One named client whose resilience pipeline is selected per provider instance: concurrency limiter, total timeout, retry (exponential + jitter, honours `Retry-After`, max 3, only for failures before the response, so never a stream once begun), circuit breaker (failure ratio over a sampling window), attempt timeout; options under `PrismRag:Models:Http`, validated at start-up. The pipeline's failures become port exceptions |
| | `SsrfGuard` | The primary handler: resolves the host once, refuses private addresses unless the host is allowed, checks every connection (redirects included) and connects to the address it checked; used here for user-supplied base URLs (full tool use in Phase 6) |
| | `ProviderHealthTracker`, `ProviderHealthCheck` | Tracks breaker state per instance; exposes status to the UI (`GET /api/v1/system/providers`, platform administrators) and health checks (degraded, never failing readiness) |
| `PrismRag.Models.Contracts` | `ModelErrors` mapping | `PortException` → `Error` codes `model.unavailable`, `model.rate_limited`, `model.timeout`, `model.auth_failed`, `model.bad_request` |
| `PrismRag.Plugins.Models.*` | the OpenAI, OpenAI-compatible and Ollama plugins | Take the instance's client from `IProviderHttpClientFactory` when the host gives one; map 401/403 and 408 to the new failures |

**Tests** — `PrismRag.Infrastructure.Tests`, `PrismRag.Models.Tests`

| Test class | Tier | Cases |
|---|---|---|
| `ProviderResilienceTests` | Component (WireMock, fake time) | 503 then 200 succeeds after retry · 429 with `Retry-After: 2` waits 2 s · no retry after the first streamed chunk · breaker opens after threshold and short-circuits · breaker half-open probe closes on success · concurrency limiter queues beyond the limit · total timeout enforced |
| `SsrfGuardHandlerTests` | Unit | loopback, private ranges, link-local, metadata address, IPv6 equivalents and encoded forms rejected · public address allowed · allow-list permits a configured private host · redirect to a private address rejected · resolved address pinned for the connection |
| `ProviderHealthTrackerTests` | Unit | state transitions surface · readiness not failed by a degraded provider |
| `ModelErrorMappingTests` | Unit | each port exception → error code and HTTP status |

**Coverage:** core thresholds · **Verify:** `test-unit`, `test-component`

**Done when:** the fault-injection cases in the gateway component suite pass and provider health is visible at `GET /api/v1/system/providers`; the stubbed `/admin/status` page that shows it until Phase 9 comes with WP-2.9.

---

### WP-2.9 — Settings UI and CLI for models

**Requirements:** FR-MOD-003…009, 018 (basic) · **Depends on:** 2.1, 1.12 · **Size:** M

**Code**

| Project | Item | Responsibility |
|---|---|---|
| `prismrag-web/src/components` | `SchemaForm` | Moves onto the JSON-Schema form library (`@rjsf/core`, `@rjsf/utils`) with a Fluent theme of its own (inputs, checkboxes and choices in Fluent fields, nested objects as groups, the format `secret` a write-only password field) and a validator that interprets the schema, as the content security policy forbids generated code, behind the props WP-1.12 gave it; imported from `@/components/SchemaForm`, so that the library stays out of the shell's scripts, for nested objects, conditional fields and the UI hints of the provider schemas; WP-1.12 built only the flat subset |
| `prismrag-web/src/features/settings` | `ModelProvidersPage` | Catalogue cards; instance list per provider; add/edit instance dialog rendered by `SchemaForm` from the provider's schema; check-connection button with result; model list with capability badges and enable toggles; add manual model dialog |
| | `DefaultModelsPanel` | One selector per capability, over the enabled models of `/models`, which the selector filters by capability |
| | `ModelPlaygroundDialog` | Send a prompt (streaming) or an embedding request to a chosen model; show output and usage, through the playground's API |
| `prismrag-web/src/components` | `ModelSelector` | Reusable, grouped by provider and instance, filtered by capability |
| `prismrag-web/src/features/admin` | `ProviderHealthPanel` | The stubbed `/admin/status` page until Phase 9: each provider instance with the state of its circuit, from `GET /api/v1/system/providers` |
| `PrismRag.Models` | `ModelPlayground`; `POST /api/v1/models/chat`, `POST /api/v1/models/embed` | The playground's API, for owners and admins (`ManageIntegrations`): a test prompt whose answer is streamed as the chat events `content.delta`, `reasoning.delta`, `usage`, `message.completed` and `error`, and a test embedding of one to sixteen texts; metered under the feature `playground`. A failure before the answer begins is a problem document |
| `PrismRag.Client` | `PrismRagClient.PostEventsAsync` | Posts a request whose answer is an event stream, without retrying it, and throws the problem of a refusal |
| `PrismRag.Cli` | `provider catalog`, `provider instance list|add|check|remove`, `provider models list|enable|disable|add|remove`, `provider default get|set|reset`, `model chat|embed` | `model chat` prints the answer as it arrives and its usage to standard error; without `--model` it uses the workspace's default |

**Tests**

| Project | Test class | Tier | Cases |
|---|---|---|---|
| `prismrag-web` (Vitest) | `ModelProvidersPageTests` | Unit (Vitest) | renders catalogue · add instance validates schema-required fields · secret field never pre-filled on edit · check connection shows success and error states · toggle model calls API |
| `prismrag-web` (Vitest) | `SchemaValidatorTests` | Unit | data that meets the schema passes · each rule names its field · bounds and items · an unknown reference allows anything · custom validation |
| | `ModelSelectorTests` | Unit | filters by capability · groups correctly · shows default marker · empty state guides to settings |
| | `DefaultModelsPanelTests` | Unit | set and reset per capability |
| | `ProviderHealthPanelTests` | Unit | lists each instance with its state · empty state when every provider is healthy |
| | `ModelPlaygroundDialogTests` | Unit | streams the answer with its reasoning and usage · a failure before and after the answer began · embeds the texts and shows the vectors |
| `PrismRag.Models.Tests` | `PlaygroundTests` | Component | the answer streams, then its usage, metered as the playground · an embedding gives a vector per input · wrong fields refused · an unknown model or a provider that is down is a problem before any event · a viewer is refused |
| | `PlaygroundStreamTests` | Unit | reasoning kept apart · a failure after the answer began is an `error` event · failures before it are problems |
| `PrismRag.Cli.Tests` | `ProviderCommandsTests` | Component | add instance → check → list models → set default → `model chat` streams output (scripted provider) · a failing provider reports its code · nothing is removed without `--yes` |
| `PrismRag.UI.E2E` | `ModelSetupJourneyTests` | UI | step 3 of journey J1 end to end; accessibility audit |

**Coverage:** web group thresholds · **Verify:** `ci-pr`, `test-ui`

**Done when:** exit criterion 1 holds through UI and CLI.
