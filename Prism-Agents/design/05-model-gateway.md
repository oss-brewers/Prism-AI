# 05 — Model Gateway

Every model call that an agent makes goes through the model gateway: a chain of `IChatClient` decorators between the framework's loop and a provider's client. Agent code depends on `IChatClient` and on nothing a provider defines (MDL-1). This document specifies the chain, how models and their capabilities are described, retry and fallback, usage and cost, credentials, and the three provider packages. It satisfies section 7.2 of the requirements.

Code blocks are **contract sketches**: normative for names, shapes and semantics, not implementations.

## 1. What is extracted, and what is new

The gateway starts from the one in Prism-RAG (PLT-11). Reading that code shows what moves as it is, what moves with a change, and what does not exist there.

| Part | In Prism-RAG | In Prism-Agents |
|---|---|---|
| Usage metering | `UsageMeteringChatClient`, internal | Moves. Its record gains the run, the step and the cost |
| Rate limiting | `RateLimitingChatClient`, `TokenBucket`, `RateLimiterRegistry`, internal | Moves, keyed by tenant and connection. Optional |
| Redaction of outbound text | `RedactionChatClient`, internal | Moves. Off by default |
| Provider and model on telemetry | `ModelMetadataChatClient`, internal | Moves |
| Failover | `ModelGroupFailoverChatClient`, over a workspace's model group | Becomes `FallbackChatClient`, over the agent's ordered list |
| Retry | A resilience pipeline on the provider's `HttpClient` | Rewritten as `RetryChatClient`. Section 5 gives the reason, as PLT-11 requires |
| Error mapping | A decorator in each provider plugin, and the `PortException` family | Moves, with the provider packages |
| Provider clients | Plugins for Anthropic, OpenAI, OpenAI-compatible endpoints and Ollama | Move, as three packages (section 9) |
| Resolving a model to a client | `ModelResolver`, bound to the Models database, the workspace scope and the plugin host | Rewritten against `IModelProvider` and tenant settings |
| Token counting | `ITokenCounter`, `ITokenCounterProvider` | Moves as a port. Exact tokenizers are an optional package |
| Prices and cost | None | New (section 6) |
| Budget | A node-level token limit in the canvas runtime | New: `BudgetChatClient`, over the whole tree of a run |
| Capability check when an agent is built | At resolution, per call | New, at build ([04](04-agent-runtime.md), section 2.4) |
| The conformance kit | `TCK-MODEL-CHAT`, 14 cases | Moves and grows (section 11) |

## 2. The pipeline

![The model gateway as a stack of chat-client decorators between the framework's loop and the provider's client: budget, fallback, usage and cost, retry, redaction, telemetry, model metadata, rate limiting](images/model-gateway-pipeline.svg)

*Figure 1. The gateway, outermost first.*

| # | Decorator | Does | Requirement |
|---|---|---|---|
| 1 | `BudgetChatClient` | Refuses a call that the run's budget cannot cover. Reserves the estimated prompt and the maximum output, and settles with the usage reported | AGT-3, ORC-4, TEN-6 |
| 2 | `FallbackChatClient` | Present only when the agent names fallback models. Tries them in order when the model before has failed for good | MDL-6 |
| 3 | `UsageMeteringChatClient` | Makes one usage record for each call that reached a provider: tokens, cost, outcome, attempts, duration | MDL-8 |
| 4 | `RetryChatClient` | Retries a transient failure with backoff | MDL-5 |
| 5 | `RedactionChatClient` | Optional. Rewrites outbound text through the registered redactor | SEC-8 |
| 6 | `OpenTelemetryChatClient` | The one from `Microsoft.Extensions.AI`: a span and metrics for each attempt, by the generative-AI conventions | OBS-1, OBS-2 |
| 7 | `ModelMetadataChatClient` | Names the provider and the model where a provider's client does not | OBS-2 |
| 8 | `RateLimitingChatClient` | Optional. Requests and tokens a minute, for one tenant on one connection | NFR-SCL-3 |
| 9 | The provider's client | The SDK's `IChatClient`, under the package's error-mapping decorator | MDL-2, EXT-6 |

Above the gateway sit the framework's `FunctionInvokingChatClient`, the step journal and the context strategy ([04](04-agent-runtime.md), section 5.2).

| Why this order | |
|---|---|
| The budget is outermost | A step that is replayed from the journal never reaches the gateway, so it reserves nothing. A call that is refused makes no usage record |
| Fallback is above metering | Each model that was tried gets a record of its own. The one that was abandoned has the outcome `failed_over` |
| Metering is above retry | One record covers the attempts on one model, and states how many there were |
| Retry is above telemetry | Each attempt is a span of its own, with its own duration and error. A span that covered every attempt would hide the provider's latency behind the backoff |
| Redaction is above telemetry | A span that records content records what was sent, not what was meant to be sent. Prism-RAG's build found this the hard way |
| Rate limiting is innermost | Every attempt counts against the limit, a retry included |

Decorators 4 to 9 hold no state of a call. They are built once for a tenant, a connection, a model, a credential version and a content-capture choice, and cached (section 7). Decorators 1 to 3 carry the run and are made for each call.

Every decorator forwards a streamed update before it does anything else with it ([04](04-agent-runtime.md), section 7.2).

## 3. Models, connections and capabilities

```csharp
namespace Prism.Agents.Models;

public readonly record struct ModelRef(string Connection, string Model)         // text form "connection/model"
{
    public static ModelRef Parse(string text);
}

public interface IModelProvider                                                 // one per provider package (MDL-3)
{
    ModelProviderDescriptor Descriptor { get; }                                 // id, display name, the schema of its settings
    ValueTask<ModelDescriptor?> DescribeAsync(ProviderConnection connection, string model, CancellationToken ct);
    ValueTask<IReadOnlyList<ModelDescriptor>> ListModelsAsync(ProviderConnection connection, CancellationToken ct);
    IChatClient CreateChatClient(ProviderConnection connection, ModelDescriptor model);
    ValueTask<ConnectionCheck> CheckConnectionAsync(ProviderConnection connection, CancellationToken ct);
}

public sealed record ProviderConnection(string Name, string ProviderId, Uri? Endpoint,
    IReadOnlyDictionary<string, string> Settings, SecretValue? Credential);

[Flags] public enum ModelCapabilities
{
    None = 0, Streaming = 1, Tools = 2, ParallelToolCalls = 4, StructuredOutput = 8,
    ImageInput = 16, FileInput = 32, Reasoning = 64, PromptCaching = 128
}

public sealed record ModelDescriptor(string Name, ModelCapabilities Capabilities,
    int? ContextWindow = null, int? MaxOutputTokens = null, string? TokenizerId = null);
```

**Connections.** A model reference names a connection, not a vendor. A connection is a provider, an endpoint, settings and a reference to a credential.

| Where a connection is defined | Who can use it |
|---|---|
| `Prism:Agents:Models:Connections:<name>` | Every tenant that the deployment permits to use it |
| A tenant's settings | That tenant only, with its own credential (TEN-5) |

A tenant's settings may also replace the credential of a deployment connection with its own. The connection named `anthropic` then means the tenant's account for that tenant, and the deployment's for the others.

**Capabilities are declared per model (MDL-4).**

| Provider | Where the declaration comes from |
|---|---|
| Anthropic, OpenAI | A table of known models that ships with the package, which an operator can extend or correct under `Prism:Agents:Models:Catalogue:<connection>/<model>` |
| An OpenAI-compatible endpoint | Configuration only: the endpoint cannot be trusted to describe itself |
| Ollama | The model's own description from the Ollama server, read when the agent is built and cached, because models served by one Ollama differ in what they support |

A model with no declaration is unknown, and an agent that names it does not build. An agent that needs a capability its model does not declare does not build either. The same check runs for each fallback model.

## 4. Parameters

```csharp
public sealed record ModelParameters
{
    public float? Temperature { get; init; }
    public float? TopP { get; init; }
    public int? MaxOutputTokens { get; init; }
    public IReadOnlyList<string>? StopSequences { get; init; }
    public long? Seed { get; init; }
    public string? ReasoningEffort { get; init; }
    public IReadOnlyDictionary<string, JsonElement> Additional { get; init; } = new Dictionary<string, JsonElement>();
}
```

Parameters are set on the agent and overridden for one run, field by field: a field that the request leaves null keeps the agent's value (MDL-7). They are written onto `ChatOptions`. `Additional` passes a provider-specific option through `ChatOptions.AdditionalProperties`, and the provider package states which names it reads. The parameters in effect are part of the step's request manifest, so a run can be reconstructed with them (OBS-6).

## 5. Retry and fallback

### 5.1 Errors

A provider package turns every failure into one of a small family of exceptions. The gateway and the run result see only these (EXT-6).

| Provider signal | Exception | Code | A retry can succeed |
|---|---|---|---|
| 401, 403 | `AuthenticationPortException` | `model.auth_failed` | no |
| 429 | `ThrottledPortException`, with the provider's retry-after | `model.rate_limited` | yes |
| 408, or no answer in time | `TimeoutPortException` | `model.timeout` | yes |
| 500 and above, or the connection failed | `TransientPortException` | `model.unavailable` | yes |
| Another 4xx | `PermanentPortException` | `model.bad_request` | no |
| A stream that cannot be read | `PermanentPortException` | `model.bad_response` | no |
| The model lacks what the request needs | `CapabilityNotSupportedException` | `model.capability_missing` | no |

### 5.2 Retry (MDL-5)

```csharp
public sealed record ModelRetryPolicy
{
    public int MaxAttempts { get; init; } = 4;                                  // the first call and three retries
    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan AttemptTimeout { get; init; } = TimeSpan.FromSeconds(120);
    public TimeSpan TotalTimeout { get; init; } = TimeSpan.FromSeconds(180);
}
```

| Rule | Detail |
|---|---|
| What is retried | The three transient exceptions of section 5.1, and nothing else |
| Delay | Exponential from `BaseDelay`, with full jitter, at most `MaxDelay` |
| Retry-after | A provider's value is honoured in place of the computed delay. If it is longer than the run has time left, the call fails at once instead of waiting to fail |
| Streams | A response is retried only before its first update. Once the caller has seen text, a retry would show it twice |
| The run's limits | A retry is a model call like any other: it is not made after cancellation, and the wait counts against the run's time |
| Every call has a timeout | `AttemptTimeout` for one attempt and `TotalTimeout` for all of them (NFR-REL-3) |
| Configuration | `Prism:Agents:Models:Retry`, and per connection |

**Why retry moved up from the HTTP layer.** Prism-RAG retries in a resilience handler on each provider's `HttpClient`. Prism-Agents retries in a chat-client decorator, for three reasons. The core package may not depend on an HTTP stack (EXT-2). A third party's provider need not use `HttpClient` at all, and must get the same policy (MDL-3). And a retry has to see the run: its cancellation, its remaining time and its budget. The policy itself — exponential backoff with jitter, retry-after, nothing after the first update — is the one Prism-RAG has.

A failure is retried at one level only (STA-15). Each provider package switches its SDK's own retries off, and the gateway is the one place that retries a model call.

### 5.3 Fallback (MDL-6)

| Rule | Detail |
|---|---|
| When | The model before has failed after its retries, with a transient failure, and no update has been delivered |
| When not | A refused credential or a bad request. Another model would hide a fault that someone has to fix |
| Order | The order of `AgentDefinition.FallbackModels` |
| What is recorded | The step names the model that answered. The abandoned model has a usage record with the outcome `failed_over`, and the event `model.completed` names both |
| When every model fails | The last failure ends the run |

## 6. Usage, prices and cost

**Usage (MDL-8).** The gateway reports what the provider returns: `ChatResponse.Usage`, or the sum of the `UsageContent` items of a stream. It keeps the input, output, cached-input and reasoning counts of `UsageDetails`, and the cache-write count where a provider reports one.

**The price table.**

```json
{
  "Prism": { "Agents": { "Models": {
    "Currency": "USD",
    "Prices": {
      "anthropic/claude-sonnet-5-5": { "InputPerMillion": 3.00, "OutputPerMillion": 15.00, "CachedInputPerMillion": 0.30 }
    }
  } } }
}
```

| Aspect | Design |
|---|---|
| Who edits it | The operator. It is configuration, read through `IOptionsMonitor`, so a change applies to the next call without a restart |
| The key | The model reference, `connection/model` |
| The formula | Uncached input, cached input, output and cache writes, each at its own price per million tokens. A price that is not given falls back to the input price for the two input kinds |
| The version | A hash of the table in effect is stored on every usage record, so a report can say which prices produced a number |
| No entry | The cost is null. Unknown is not the same as free: a null is shown as unknown everywhere, and is never added into a total as zero |
| A cost budget | Needs a price for the agent's model and for every fallback, or the agent does not build |
| The figures above | An example of the shape. The package ships no prices |

The cost is an estimate (AGT-10). It is computed from reported tokens and a table that the operator keeps, and a provider's invoice may differ.

**Where usage goes.**

| Destination | When | Guarantee |
|---|---|---|
| The step's row and `usage_records` | In the step commit | Exact: committed with the step or not at all |
| The tenant's quota counters | In the same transaction | Exact |
| The run's budget | When the call returns | In memory, checked before the next call |
| Each registered `IUsageSink` | After the commit, through a bounded channel | Best effort. A sink that is slow or down never delays a run; a record that cannot be queued is dropped and counted in `prism.agents.usage.dropped` (NFR-REL-2) |

`IUsageSink` is how a host receives usage in its own form. Prism-RAG registers one, so that an agent's tokens appear in a workspace's usage report as they do today.

**Estimating before a call.** The budget needs the size of a request before it is sent. `ITokenCounter` supplies it. The core ships an approximate counter, by characters, with a margin of 10%. The optional package `PrismAI.Agents.Tokenizers` supplies exact counters for the models that `Microsoft.ML.Tokenizers` knows. An approximate count only decides whether a call may be made; what is recorded and billed is what the provider reports.

## 7. Credentials and client lifetime

| Rule | Design |
|---|---|
| Where a credential comes from | The host's `ISecretProvider`, by the reference in the connection (SEC-4) |
| When it is fetched | When a client is built for a connection |
| How long it is kept | No longer than `Prism:Agents:Secrets:MaxAge`, five minutes by default. A cached client expires with its credential, so a rotated credential takes effect without a restart (SEC-12) |
| The cache key | Tenant, connection, model, credential version, content-capture choice. The tenant is always in the key, so a client that holds a tenant's credential is never handed to another tenant (TEN-7) |
| What is shared | The pooled connections beneath the clients. A connection to a provider carries no credential of its own: each request carries its key |
| Where it never appears | The model's context, logs, traces, checkpoints and the journal. `SecretValue` does not print its value, and every value it has held is masked in log and span output |
| Transport | TLS. A plain-text endpoint needs `AllowInsecureTransport` on the connection, written out. No package sets it by itself, not even for a local Ollama: the error for a plain-text endpoint names the setting (NFR-SEC-1) |
| An endpoint from tenant settings | Passes the outbound guard: a tenant cannot point a connection at the deployment's own network (SEC-11). An endpoint in the deployment's configuration is the operator's and is trusted |

## 8. Prompt caching

Where a model declares `PromptCaching`, the gateway keeps the request's stable prefix stable — instructions first, then tool declarations in a fixed order, then history — and the provider package marks that prefix as cacheable in the way its API asks. Cached and cache-write tokens are recorded and priced from version 1.0. Marking the prefix is a Could (MDL-9), planned after 1.0.

## 9. Provider packages

Version 1.0 supports three providers (decision D2, MDL-2). Each is a package that implements `IModelProvider`, so the core depends on no provider SDK (EXT-2).

| Package | SDK | How the chat client is made | Extracted from |
|---|---|---|---|
| `PrismAI.Agents.Models.Anthropic` | `Anthropic` | The SDK's own `AsIChatClient`, under an error-mapping decorator. SDK retries off. The key is set on each request | `PrismRag.Plugins.Models.Anthropic` |
| `PrismAI.Agents.Models.OpenAI` | `OpenAI`, `Microsoft.Extensions.AI.OpenAI` | `GetChatClient(model).AsIChatClient()`, under an error-mapping decorator. The same package serves an OpenAI-compatible endpoint, with declared quirks: tools, JSON schema, usage in streams, a reasoning tag | `PrismRag.Plugins.Models.OpenAI`, `.OpenAICompatible`, `.OpenAI.Common` |
| `PrismAI.Agents.Models.Ollama` | `OllamaSharp` | `OllamaApiClient` for the model, under an error-mapping decorator. The default endpoint is the local Ollama | `PrismRag.Plugins.Models.Ollama` |

```csharp
builder.Services.AddPrismAgents(builder.Configuration)
    .AddAnthropic()                          // reads Prism:Agents:Models:Connections:anthropic
    .AddOpenAI("openai")
    .AddOllama("local", ollama =>
    {
        ollama.Endpoint = new Uri("http://localhost:11434");
        ollama.AllowInsecureTransport = true;      // plain text, said out loud
    });
```

| Other ways to supply a model | For |
|---|---|
| `AddModelProvider<T>()` | A third party's provider package (MDL-3) |
| `agent.UseModel(IChatClient client, ModelDescriptor descriptor)` | A host that resolves models itself. Prism-RAG resolves a workspace's model and hands the client over; the gateway still wraps it with decorators 1 to 8 |

Neither framework bridge package, `Microsoft.Agents.AI.OpenAI` or `Microsoft.Agents.AI.Anthropic`, is referenced. The provider SDKs make an `IChatClient` themselves, and the gateway needs nothing else.

## 10. Tools that a provider runs itself

A provider can run a tool on its own side: a code interpreter, a web search, an MCP server it connects to. `Microsoft.Extensions.AI` represents these as `HostedCodeInterpreterTool`, `HostedWebSearchTool` and `HostedMcpServerTool`. Such a call never reaches the tool pipeline, because the provider has made it before the response arrives.

| Rule (SBX-15) | Design |
|---|---|
| Permission | A tenant's settings permit or forbid each kind. The default forbids all three: a provider's tool runs outside the sandbox policy, the outbound guard and approval |
| Enforcement | A hosted tool that is not permitted is removed from the request, and an agent that names one for every tenant does not build |
| Audit | The journal client reads the provider's tool-call items out of the response and records each as a tool call with the origin `provider`, with an audit record, like any tool call |
| What cannot be done | Approval before the call, and a guard on its destination. That is why the default is to forbid |

## 11. Conformance

Each supported provider passes one suite, `TCK-MODEL` (MDL-10, EXT-7). It grows from Prism-RAG's kit of 14 cases, which the three extracted providers already pass (PLT-12).

| Group | Cases |
|---|---|
| Carried over | Text with usage; a stream with usage; history order; sampling parameters; a tool-call round trip; structured output; an image; reasoning kept apart from the answer; cancellation; a refused credential is permanent; a rate limit is throttled, with its delay; a server error is transient; a timeout is transient; a malformed stream is permanent |
| Added | Cached-input tokens are reported where the provider sends them. Several tool calls in one response keep their call ids. A history that holds a call which was already invoked, marked `InformationalOnly`, and its result, is accepted and sent as a tool call and its result. Cancellation in the middle of a stream stops reading at once. Every capability that a model declares is true: a model that declares tools passes the tool case, and one that declares image input passes the image case. The SDK makes no retry of its own |

| How it runs | |
|---|---|
| Scripted | Against a scripted HTTP fake of the provider's wire format, on every pull request. No network |
| Live | Against the real provider, on a schedule, with credentials. It never gates a merge; it detects drift |
| Ollama | Against a named reference model, on a local Ollama in a container. The name is in the conformance configuration, and is one that declares tool calling |

## 12. Configuration

| Key under `Prism:Agents:Models` | Meaning | Default |
|---|---|---|
| `Connections:<name>:Provider`, `:Endpoint`, `:Credential`, `:Settings` | A connection. `Credential` is a reference for the secret provider | none |
| `Catalogue:<connection>/<model>:Capabilities`, `:ContextWindow`, `:MaxOutputTokens` | Declares or corrects a model | the package's table |
| `Prices:<connection>/<model>` | Section 6 | none |
| `Currency` | The currency of every price and cost | `USD` |
| `Retry:*` | Section 5.2 | as shown there |
| `RateLimits:<connection>:RequestsPerMinute`, `:TokensPerMinute` | Turns rate limiting on for a connection | off |
| `Redaction:Outbound` | Turns decorator 5 on | false |

Whether prompt and response content may enter telemetry is not a key of this section: it is `Prism:Agents:Telemetry:CaptureContent` ([11](11-observability-hosting-and-operations.md), section 5).

Every key is validated when the host starts, and an error names the key and the fix ([01](01-solution-structure-and-conventions.md), section 7).
