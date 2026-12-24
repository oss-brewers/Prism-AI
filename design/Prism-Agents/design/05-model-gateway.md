# 05 — Model Access

Prism-Agents builds no model gateway (decision D14). Every model call that an agent makes goes to Prism Gateway, the component of the Prism AI suite that owns providers, credentials for models, retry and fallback, usage, cost and quotas. Agent code depends on `IChatClient` and on nothing a provider defines (MDL-1). This document specifies what Prism-Agents puts around a model call, how it asks Prism Gateway for a client, what it does with the usage and the failures that come back, and where Prism Gateway specifies the rest. It satisfies section 7.2 of the requirements, and says how each condition of section 7.19 is used.

Code blocks are **contract sketches**: normative for names, shapes and semantics, not implementations.

Prism Gateway has its own [requirements](../../Prism-Gateway/product/requirements/system-requirements.md) and its own design. Its document [01](../../Prism-Gateway/design/01-solution-structure-and-contracts.md) holds the contracts that this document uses, and a link written "Prism Gateway 02" leads to a document of that design. An identifier that starts with `GW-` is a requirement of Prism Gateway. An identifier `GWY-n` is a condition that the requirements of Prism-Agents place on it.

## 1. What moved, and what stays

Earlier drafts of this design held a model gateway inside Prism-Agents, to be extracted from the one in Prism-RAG (PLT-11). The owner decided on 2026-12-22 that model access is a component of its own, which every Prism product uses. The extraction is now Prism Gateway's work ([Prism Gateway 08](../../Prism-Gateway/design/08-extraction-and-adoption.md)), and this document keeps what belongs to a run.

| Concern | Before decision D14 | Now |
|---|---|---|
| Provider packages, the provider interface, connections, credentials for models, the cache of provider clients | Prism-Agents | Prism Gateway |
| The model catalogue with `ModelRef`, `ModelDescriptor` and `ModelCapabilities`; token counting | Prism-Agents | Prism Gateway, in the namespace `Prism.Gateway`. Prism-Agents uses these types and declares none of them |
| Retry of a model call, fallback between models, timeouts, rate limiting | Prism-Agents | Prism Gateway. An agent still names its fallback models, and Prism-Agents passes them with each request |
| The usage record, the price table, cost | Prism-Agents | Prism Gateway derives them and returns a `ModelCallUsage` with each response. Prism-Agents commits it with the step and keeps the run's totals |
| The usage ledger, and a tenant's quotas for tokens and cost | Prism-Agents | Prism Gateway. Prism-Agents keeps the quota on concurrent runs and the budget of one run |
| Model telemetry: the span of each attempt, token and cost metrics, model errors, retries and fallbacks | Prism-Agents | Prism Gateway. Prism-Agents keeps the telemetry of runs, steps, tools, guardrails, approvals and the sandbox |
| The conformance suite for model providers | Prism-Agents | Prism Gateway |
| The scripted model and cassettes | `PrismAI.Agents.Testing` | `PrismAI.Gateway.Testing`, which `PrismAI.Agents.Testing` references |
| Redaction of what a model is sent; rate limits for a tenant on a connection | Prism-Agents | Prism Gateway |

| Stays in Prism-Agents | Specified in |
|---|---|
| The framework's `FunctionInvokingChatClient`, with the tool pipeline behind it | [04](04-agent-runtime.md), section 5.2; [06](06-tools-and-guardrails.md) |
| `StepJournalChatClient`: the durable record of each response, and replay | [04](04-agent-runtime.md), section 5 |
| `ContextStrategyChatClient`: history kept within the model's window | [07](07-context-memory-and-knowledge.md), section 3 |
| `BudgetChatClient`: the budget of one run, and of the tree of runs it starts | Section 2; [04](04-agent-runtime.md), section 6 |
| Model parameters, on an agent and for one run | Section 4 |
| The capability check when an agent is built | Section 3; [04](04-agent-runtime.md), section 2.4 |
| Structured output and its repair | [04](04-agent-runtime.md), section 9.1 |
| The policy on tools that a provider runs itself | Section 10 |
| What a failure of a model call means for a run | Section 5.1 |

Two of these have no counterpart in Prism-RAG's runtime and are new. Prism-RAG limits the tokens of one canvas node; the budget here covers a whole tree of runs. Prism-RAG checks a model's capabilities at resolution, for each call; the check here is made when an agent is built.

## 2. The pipeline

![Model access as a stack of chat-client decorators: the framework's function-invoking client and the step journal, the context strategy and the run budget of Prism-Agents, above one box for Prism Gateway that lists its own pipeline of quota, fallback, usage metering, retry, redaction, telemetry, model metadata and rate limiting, above the provider's client](images/model-gateway-pipeline.svg)

*Figure 1. Model access, outermost first: four decorators in Prism-Agents, over the client that Prism Gateway returns.*

| # | Decorator | Whose | Does | Requirement |
|---|---|---|---|---|
| 1 | `FunctionInvokingChatClient` | The framework's | Reads the tool calls out of a response and invokes each through the tool pipeline ([04](04-agent-runtime.md), section 5.2) | AGT-2 |
| 2 | `StepJournalChatClient` | Prism-Agents | Replays the recorded response of a step, or passes the request down and records the response before any tool runs | STA-13 |
| 3 | `ContextStrategyChatClient` | Prism-Agents | Keeps the history within the model's window, and checks what the strategy returned | MEM-2, MEM-3 |
| 4 | `BudgetChatClient` | Prism-Agents | Refuses a call that the run's budget cannot cover. Reserves the estimated prompt and the maximum output, asks Prism Gateway for the step's client, and settles with the usage that comes back | AGT-3, ORC-4 |
| 5 | The client that `IModelGateway.GetChatClientAsync` returned | Prism Gateway | Quota, fallback, usage metering, retry, redaction, telemetry, model metadata, rate limiting, and the provider's client ([Prism Gateway 02](../../Prism-Gateway/design/02-call-pipeline.md), section 1) | MDL-2, MDL-5, MDL-6, MDL-8; GWY-1, GWY-3, GWY-4 |

| Why this order | |
|---|---|
| The journal is above the budget | A step that is replayed from the journal reaches neither the budget nor the gateway: it reserves nothing, asks for no client and makes no usage record |
| The context strategy is above the budget | The budget reserves for the request that will be sent, after the strategy has shaped it |
| The budget is above the gateway | A call that the budget refuses reaches no provider, and makes no usage record in the ledger |
| Nothing of Prism-Agents is beneath the gateway's client | Retry, fallback and metering see the request as it is sent. Prism-Agents sees one response and one usage for the call, whatever happened beneath |

Decorators 2 to 4 are built once for a run. The client of row 5 is not kept: it is asked for when a step's request has passed the budget.

**How Prism-Agents asks for a client.** `BudgetChatClient` calls `IModelGateway.GetChatClientAsync` with a `ModelRequest` of Prism Gateway ([Prism Gateway 01](../../Prism-Gateway/design/01-solution-structure-and-contracts.md), section 4).

| Field of `ModelRequest` | Value |
|---|---|
| `Tenant` | The run's tenant, as text |
| `Target` | The agent's model: a model reference or a route (section 3) |
| `Fallbacks` | The agent's fallback models, in order (section 5.3) |
| `Requires` | What the step needs of the model: tools where the step has any, structured output where the output mode is native, image or file input where the request carries such parts |
| `Deadline` | The instant at which the run's remaining active time ends ([04](04-agent-runtime.md), section 6). No retry, no wait for a rate limit and no fallback goes beyond it |
| `Use` | `new ModelUse("agents.run")`, with `Lane = ModelLane.Interactive` |
| `Use.Tags` | The run, the session, the user the run acts for, the agent and the step index (GWY-7) |

| Rule | Detail |
|---|---|
| Once for each step | The tags and the deadline differ from step to step, so a client is asked for once for each step that reaches a model. Asking is cheap, because the gateway caches what is expensive to make (GW-API-4). A replayed step asks for none |
| The interactive lane | Every run uses it, a detached run included. A call that would wait for one of the gateway's rate limits longer than the gateway's bound for interactive calls fails with `model.rate_limited` and a time to retry. A run holds a segment and uses active time while it waits, so a long wait is better reported than sat through |
| Refused before any call | The gateway refuses a request that it cannot serve when the client is asked for, before a provider is called: an unknown model, a model that the tenant may not use, a missing capability (GW-CAT-4). Section 5.1 says what each means for the run |
| Other model calls of a run | A summary that a context strategy writes, and a guardrail that asks a model, obtain their client the same way and under the same budget, with the feature `agents.summary` or `agents.guardrail` in place of `agents.run` |
| Streaming | Each decorator forwards a streamed update before it does anything else with it, and so does every decorator of the gateway (GW-API-6; [04](04-agent-runtime.md), section 7.2). The usage arrives on the last update |

What the gateway does with the request is its own design. Three parts of it answer requirements of Prism-Agents. Outbound text is rewritten through the registered redactor where the operator turns that on (SEC-8; section 7). The span of each attempt and the token and cost metrics are emitted inside the gateway, with the tags of the request (OBS-1, OBS-2; [11](11-observability-hosting-and-operations.md), sections 2 and 3). Where the operator turns rate limiting on, requests and tokens a minute are limited for one tenant on one connection, so a tenant at its limits does not use up another tenant's share (NFR-SCL-3).

## 3. Models, connections and capabilities

An agent names its model with types that Prism Gateway declares, in the namespace `Prism.Gateway`. Prism-Agents declares none of them.

| Type of Prism Gateway | Used in Prism-Agents for |
|---|---|
| `ModelRef` | A model reference in its text form `connection/model`, which `UseModel("anthropic/claude-sonnet-5-5")` parses; and each entry of `AgentDefinition.FallbackModels` |
| `ModelTarget` | `AgentDefinition.Model`: a model reference, or the name of a route that the operator or a tenant has defined in the gateway. The third form of a target, the default model of a kind, is resolved the same way |
| `ModelDescriptor`, `ModelCapabilities` | What the catalogue says of a model: its capabilities, its context window, its output limit and its tokenizer |
| `IModelCatalogue` | The questions of this section, asked when an agent is built and when a run is admitted |
| `ITokenCounter` | The estimate of a request before it is sent (section 6; [07](07-context-memory-and-knowledge.md), section 3) |
| `ModelCallUsage` | The usage and cost of one model call (section 6) |

**Connections are Prism Gateway's.** A model reference names a connection, not a vendor. A connection is defined in the deployment's configuration, under `Prism:Gateway:Connections`, or for one tenant in that tenant's model settings, and a tenant can use a deployment's connection with a credential of its own (TEN-5; GWY-5). Where a descriptor comes from is the gateway's concern as well: a table that ships with a provider package, the operator's corrections, or the provider's own description of the model, as for the models of an Ollama server ([Prism Gateway 03](../../Prism-Gateway/design/03-providers-and-catalogue.md)).

**The check when an agent is built (MDL-4).** The gateway declares what each model can do, for each model and readable before any call (GWY-2). Prism-Agents rejects an agent that needs what its model lacks.

| Check | Asked of the catalogue | A failure |
|---|---|---|
| The model, every model of its route and every fallback is known | `IModelCatalogue.ResolveAsync`, which returns a descriptor for each | `agent.model_unknown` |
| Each of them declares what the definition needs: tools where the agent has any, structured output where the output mode is native, image input where the agent declares it | The `Capabilities` of each descriptor | `model.capability_missing` |
| Each of them has a price, where the agent sets a cost budget | `IModelCatalogue.EstimateCost`, which answers null for a model without a price | `limits.cost_unpriced` |

A model with no descriptor is unknown, and an agent that names it does not build. The check covers every model that the gateway could answer from, because a fallback that lacked tools would fail in the middle of a run.

**For which tenant.** The catalogue answers for a tenant, because a tenant can have connections, permitted models and corrections of its own.

| When | The catalogue is asked for |
|---|---|
| An agent that is registered in code is built, at start-up | In a single-tenant host, its one tenant. Otherwise the reserved tenant `$system`, which has no settings of its own, so the catalogue answers from the deployment's configuration alone |
| An agent that a definition source supplies is built, on first use | The tenant that the source was asked for |
| A run is admitted | The run's tenant ([04](04-agent-runtime.md), section 4). A model that this tenant does not have, or may not use, refuses the run |

## 4. Parameters

```csharp
namespace Prism.Agents;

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

*Revised 2026-12-23 (WP-1.4):* what a model does not support follows its descriptor. A reasoning effort, where a model of the route does not declare `Reasoning`, and the prompt-caching hint of section 8, where a model of the route does not declare `PromptCaching`, are dropped with a warning: neither changes what the answer says, and the gateway drops the first and would refuse the second. An effort that names no effort of `ReasoningEffort` is refused, when the agent is built and for a run's override. A parameter that is set replaces the option's value; one that is not leaves it, so that the gateway's default applies.

Parameters are set on the agent and overridden for one run, field by field: a field that the request leaves null keeps the agent's value (MDL-7). `ModelParameters` is Prism-Agents' record. It is written onto `ChatOptions`, which Prism Gateway passes to the provider. `Additional` passes a provider-specific option through `ChatOptions.AdditionalProperties`, and the gateway's provider package states which names it reads. The gateway can hold a default for a connection or a model; a value that Prism-Agents sets wins over it (GW-API-5). The parameters in effect are part of the step's request manifest, so a run can be reconstructed with them (OBS-6).

## 5. Retry and fallback

Prism Gateway retries a model call and falls back between models (GWY-3). Prism-Agents adds no retry and no fallback above it: a failure is retried at one level only (STA-15). What Prism-Agents contributes is the deadline, the list of fallback models, and the decision of what a failure means for the run.

### 5.1 Errors

A failure of a model call is one of Prism Gateway's exceptions. Each derives from `ModelException`, with a stable code and a flag that says whether a retry can succeed ([Prism Gateway 01](../../Prism-Gateway/design/01-solution-structure-and-contracts.md), section 7). A provider is a package of the gateway and throws the gateway's exceptions. It no longer throws the port exceptions of Prism-Agents, which remain for Prism-Agents' own ports ([01](01-solution-structure-and-conventions.md), section 8).

The engine catches the exception at the step and makes an `AgentError` of it, with the gateway's code unchanged, its retry flag and its retry time (EXT-6). The end reason of the run is `ModelFailed`, except in the two rows that say otherwise.

| Exception of Prism Gateway | Code | Reaches a step when | The run |
|---|---|---|---|
| `ModelAuthenticationException` | `model.auth_failed` | The provider refused the credential. The gateway neither retries nor falls back | Ends failed |
| `ModelThrottledException` | `model.rate_limited` | The provider still refused for load after the gateway's retries and fallbacks, or one of the gateway's own rate limits would have made the call wait too long | Ends failed. The error says that a retry can succeed, and when |
| `ModelTimeoutException` | `model.timeout` | No answer in time, after retries and fallbacks | Ends failed |
| `ModelUnavailableException` | `model.unavailable` | A server error or a failed connection, after retries and fallbacks | Ends failed |
| `ModelRequestException` | `model.bad_request` | The provider refused the request as invalid | Ends failed |
| `ModelResponseException` | `model.bad_response` | A response that cannot be read, or a stream that was cut off | Ends failed. Nothing is recorded as the step's response |
| `ModelCapabilityException` | `model.capability_missing` | The step needs what the model does not declare. The check of section 3 makes this rare: it takes a catalogue that changed after the run was admitted | Ends failed |
| `ModelUnknownException` | `model.unknown`, `connection.unknown`, `route.unknown` | The reference names nothing that the tenant has, which also takes a change after admission. The same finding when an agent is built or a run is admitted is `agent.model_unknown` | Ends failed |
| `ModelNotPermittedException` | `model.not_permitted` | The tenant may no longer use the model or the connection. The same finding at admission is `policy.not_permitted` | Ends failed |
| `QuotaExceededException` | `quota.exceeded` | The tenant's quota for tokens or cost is used up | Ends failed with the code `quota.exhausted` and the end reason `QuotaExhausted`. The error carries what the gateway said: the quota, the limit, the use and the start of the next period |
| `EndpointBlockedException` | `endpoint.blocked` | An endpoint that the tenant supplied did not pass the outbound guard | Ends failed |
| `GatewayUnavailableException` | `gateway.unavailable` | The gateway could not evaluate a check: the tenant's settings, a quota or its store | Does not end. The call is refused (SEC-9), the step fails as a failure of the host, and the run host repeats it ([08](08-run-hosting-and-human-in-the-loop.md), section 3.7) |

`GatewayForbiddenException` and `GatewayConfigurationException` are not raised by a model call. The first belongs to the gateway's management operations, and the second to start-up and to the writing of settings.

One failure is not the gateway's to name. When the run's active time ends during a model call, the run ends with `run.time_limit`, whatever exception the call ended with ([04](04-agent-runtime.md), section 6).

*Revised 2026-12-24 (runtime fixes after wave 3; STATUS.md, section 4):* an exception that is not the gateway's, thrown by a decorator of `IModelGateway` above the gateway's pipeline or by the client it returns, is a failed model call too: `BudgetChatClient` wraps it (`ModelCallFaultException`) and the run ends failed with `model.failed`'s reason and `unexpected`, with the default message and the exception's type in the error's metadata. It is never taken for a failure of the host, which would repeat the call.

### 5.2 Retry (MDL-5)

The gateway's `RetryChatClient` retries the transient failures of a provider, which are a rate limit, a timeout, a server error and a failed connection. It uses exponential backoff with jitter and honours a provider's retry-after value. The policy is the gateway's configuration, `Prism:Gateway:Retry` ([Prism Gateway 02](../../Prism-Gateway/design/02-call-pipeline.md), section 5; GW-RES-1).

| What holds for a run | Detail |
|---|---|
| The deadline | Each request carries the instant at which the run's active time ends. No retry is started, and no retry-after is waited for, beyond it (GW-API-8) |
| The run's limits | The time a call spends in retries counts against the run's active time, because the segment's clock runs while the gateway waits |
| Cancellation | The segment's cancellation token is passed with every call. A cancelled run makes no further attempt |
| Streams | A response is retried only before its first update: once the caller has seen text, a retry would show it twice. The journal therefore records one response for a step |
| Every call has a timeout | The gateway gives each call a timeout for one attempt and one for all attempts, 120 and 180 seconds unless the operator changes them (NFR-REL-3; GW-RES-2) |
| No second level | Prism-Agents retries nothing above the gateway, and each provider package of the gateway switches its SDK's own retries off (GW-RES-6). The run host repeats a step only after a failure of its own |

Why the retry is a chat-client decorator and not a handler in the HTTP layer, as it is in Prism-RAG, is recorded with Prism Gateway's decisions ([Prism Gateway 09](../../Prism-Gateway/design/09-architecture-decision-records.md)). One of the reasons is Prism-Agents': a retry has to see the deadline of the run that waits for it.

### 5.3 Fallback (MDL-6)

| Aspect | Whose | Detail |
|---|---|---|
| The list | Prism-Agents | `AgentDefinition.FallbackModels`, in order. It is part of the agent's configuration hash, it is checked when the agent is built (section 3), and it is passed as `ModelRequest.Fallbacks` with every request. For an agent that names a route, the gateway tries the models of the route first and this list after them |
| The mechanism | Prism Gateway | The next model is tried when the one before has failed after its retries, with a failure that may pass. It is never tried after the first update of a streamed response has been delivered, and never after a refused credential or an invalid request: another model would hide a fault that someone has to fix (GW-RES-3) |
| What the step records | Prism-Agents | `ModelCallUsage.Model` is the model that answered, and `FailedOver` lists the models that were tried before it. The step's row names the model that answered, and the event `model.completed` names both |
| What the ledger records | Prism Gateway | One usage record for each model that was tried |
| When every model fails | Prism-Agents | The last failure ends the run (section 5.1) |

## 6. Usage, prices and cost

**What comes back (MDL-8).** With each response Prism Gateway returns the usage and cost that it recorded for the call (GWY-4). The `ModelCallUsage` is in `ChatResponse.AdditionalProperties` under the key `GatewayKeys.Usage`, and `response.GetGatewayUsage()` reads it. In a stream it arrives on the last update.

| Field of `ModelCallUsage` | Prism-Agents uses it for |
|---|---|
| `Model`, `FailedOver`, `Attempts` | The step's row, and the event `model.completed` |
| `InputTokens`, `OutputTokens`, `CachedInputTokens`, `CacheWriteTokens`, `ReasoningTokens` | The step's usage, the run's totals, and the settlement of the budget's reservation |
| `Cost`, `Currency`, `PriceVersion` | The step's cost and the run's estimated cost. `Cost` is null when the model has no price |
| `Duration` | The latency in `model.completed` |

**The price table is Prism Gateway's.** The operator keeps it under `Prism:Gateway:Prices`, a change applies to the next call, and every usage states the version of the table that its cost was derived from ([Prism Gateway 04](../../Prism-Gateway/design/04-usage-cost-and-quotas.md); GW-USE-2, GW-USE-3). Prism-Agents holds no prices and derives no cost.

| Rule | Detail |
|---|---|
| Unknown is not free | A null cost is shown as unknown everywhere, and is never added into a total as zero. A run with one unpriced call has a null estimated cost |
| A cost budget needs prices | An agent that sets `MaxCost` builds only when its model and every fallback has a price (section 3) |
| An estimate | The cost is an estimate (AGT-10). It is derived from reported tokens and a table that the operator keeps, and a provider's invoice may differ |
| The currency | One for the deployment, `Prism:Gateway:Currency`. The run record stores the currency that came with its usage |

**Where usage goes.**

| Destination | Written by | When | Guarantee |
|---|---|---|---|
| The step's row, `run_steps` | Prism-Agents | With the response, and committed with the step ([02](02-domain-and-data-design.md), section 6) | Exact: what the gateway returned, with the step or not at all |
| The run's totals, `runs` | Prism-Agents | In the step commit | Exact |
| The run's budget | `BudgetChatClient` | When the call returns | In memory, checked before the next call. It is restored from the run's totals when a run resumes. *Revised 2026-12-23 (WP-1.4): a call whose tokens were not reported keeps its reservation charged, and a failed call releases it* |
| The ledger of the deployment and the tenant's quota counters, in the schema `prism_gateway` | Prism Gateway | By its recorder, in the background | The gateway's own. A record can trail its call by the recorder's flush interval, and a process that stops without warning can lose that much (GW-USE-5, GW-NFR-REL-3). The step's row does not depend on it |
| A usage sink that the host registered | Prism Gateway | After the ledger | Best effort. A sink that is slow or down delays no run (NFR-REL-2) |

The two records answer different questions. The step's row says what this run used, exactly, and is what the run result reports. The ledger says what the tenant used across every product, and is what quotas and reports are made from. `IUsageSink` is the gateway's interface: a host that wants usage in a form of its own registers a sink on the gateway's builder.

**The ledger forgets with the session.** When a session or a user's data is deleted, Prism-Agents calls `IUsageLedger.RemoveTagsAsync`, so that the ledger's records lose the user, the session and the run while the tenant's accounts stay whole (GWY-9; [02](02-domain-and-data-design.md), section 10).

**Estimating before a call.** The budget needs the size of a request before it is sent. It asks the token counter of the step's model, which `IModelCatalogue.GetTokenCounter` returns (GWY-10). The gateway's core counts approximately, and says so. Exact counters are its optional package `PrismAI.Gateway.Tokenizers`. An estimate only decides whether a call may be made: what is recorded is what the provider reported.

**The budget and the quota are two things.**

| | The budget | The quota |
|---|---|---|
| Whose | Prism-Agents | Prism Gateway (GWY-6) |
| Bounds | One run and the tree of runs it starts: steps, tokens, cost and active time | One tenant in a day or a month: tokens and cost, over the calls of every product (GW-QTA-4) |
| Checked | Before each model call, from the run's own counters | Before each model call, from shared counters that can be a few seconds old (GW-QTA-2) |
| When it is used up | The run ends with `run.token_budget` or `run.cost_budget` | The call is refused, and the run ends with `quota.exhausted` (section 5.1) |

## 7. Credentials and client lifetime

Model credentials, the provider clients that hold them and the cache of those clients are Prism Gateway's ([Prism Gateway 03](../../Prism-Gateway/design/03-providers-and-catalogue.md); [Prism Gateway 06](../../Prism-Gateway/design/06-tenancy-and-security.md)). What the requirements of Prism-Agents ask of a model credential holds there.

| Rule of Prism-Agents | Met in Prism Gateway by |
|---|---|
| Credentials come from the host's secret provider, and never reach a model's context, a log, a trace or a checkpoint (SEC-4) | GW-SEC-1. A credential is fetched by the reference in the connection |
| A rotated credential takes effect without a restart (SEC-12) | GW-SEC-2. A fetched credential, and a client that was built with it, is kept no longer than a period the operator sets |
| A provider client that holds a tenant's credential is never shared between tenants (TEN-7) | GW-TEN-3. The tenant is part of every cache key |
| A tenant's own credentials and permitted models (TEN-5) | GW-TEN-2, with the rule that a tenant's setting can only narrow what the deployment allows |
| Connections use TLS by default (NFR-SEC-1) | GW-SEC-4. A plain-text endpoint needs an explicit setting on that connection |
| An endpoint from a tenant's settings passes the outbound guard (SEC-11) | GW-SEC-3. The gateway asks the guard that the host registered, and refuses a tenant's endpoint where none is registered |

**What Prism-Agents registers.** *Revised 2026-12-23 (WP-1.4): the host calls `AddPrismGateway`, as the example of section 9 does. The core references Prism Gateway's abstractions and not its core package ([01](01-solution-structure-and-conventions.md), section 3), so it cannot register the gateway; a host that has agents and no `IModelGateway` fails to start with a `ConfigurationError` that names `AddPrismGateway`, and a host with no agent starts without it. The sentence that follows is kept for the adapters, which join with the work packages of the host interfaces.* `AddPrismAgents` calls `AddPrismGateway` if the host has not, so a process has one registration of the gateway whichever product asked first. It then registers adapters behind the gateway's host interfaces, so that one implementation of the host serves both products. Each is registered only where the host has registered none of its own.

| Host interface of Prism Gateway | Prism-Agents registers | Effect |
|---|---|---|
| `ISecretProvider` | An adapter over its own `ISecretProvider` ([09](09-tenancy-security-and-audit.md), section 7) | One secret provider holds model credentials and every other secret |
| `IEndpointGuard` | An adapter over the outbound guard ([06](06-tools-and-guardrails.md), section 8) | A tenant's model endpoint is judged by the rules and the vectors of every other destination |
| `IRedactor` | An adapter over its own `IRedactor`, with the purpose `ModelCall` ([09](09-tenancy-security-and-audit.md), section 9) | Redaction of what a model is sent, where the operator turns it on, uses the host's redactor |
| `IGatewayAuditSink` | An adapter over the audit store ([09](09-tenancy-security-and-audit.md), section 8.4) | A change of model settings or of prices, and a refused authorisation, are records of the one audit trail |

The gateway's `IGatewayAuthorizer` is not among them. The gateway's management operations check permissions of their own, and the host implements that interface as it implements `IPermissionAuthorizer` ([09](09-tenancy-security-and-audit.md), section 6).

`Prism:Agents:Secrets:MaxAge` remains the bound for the secrets that Prism-Agents fetches itself: MCP headers, a tenant's Prism-RAG key and tool credentials. The bound for a model credential is the gateway's setting.

## 8. Prompt caching

Where a model declares `PromptCaching`, a provider's cache can serve the part of a request that does not change between calls. Prism-Agents' contribution is to keep that part stable: instructions first, then tool declarations in a fixed order, then history, then context ([07](07-context-memory-and-knowledge.md), section 1). The mechanism is Prism Gateway's. Its provider package marks the prefix as cacheable in the way the provider's API asks, and reports the tokens that were read from and written to the cache (GW-RES-8). Those counts arrive in `ModelCallUsage`, and are recorded and priced from version 1.0. Marking the prefix is a Could in both products (MDL-9), planned after 1.0. *Revised 2026-12-23 (WP-1.4):* an agent asks for it with the gateway's hint among its additional parameters, `Parameters.Additional[GatewayKeys.PromptCacheHint]`, which reaches `ChatOptions.AdditionalProperties` and adds `PromptCaching` to the request's `Requires`; the step records the cached and cache-written tokens apart (`StepUsage.CachedTokens`, `CacheWriteTokens`).

## 9. Provider packages

Version 1.0 supports three providers (decision D2, MDL-2). Each is a package of Prism Gateway, so neither product's core depends on a provider SDK (EXT-2). Prism-Agents ships no provider package and no tokenizer package.

| Provider | Package that a host references |
|---|---|
| Anthropic | `PrismAI.Gateway.Providers.Anthropic` |
| OpenAI, and endpoints that speak its protocol | `PrismAI.Gateway.Providers.OpenAI` |
| Ollama, for models that run locally | `PrismAI.Gateway.Providers.Ollama` |
| Exact token counters, optional | `PrismAI.Gateway.Tokenizers` |

Providers are added on the gateway's builder, and agents on Prism-Agents':

```csharp
builder.Services.AddPrismGateway(builder.Configuration)
    .AddAnthropic()                          // reads Prism:Gateway:Connections:anthropic
    .AddOpenAI("openai")
    .AddOllama("local");

builder.Services.AddPrismAgents(builder.Configuration)
    .AddAgent("support", agent => agent.UseModel("anthropic/claude-sonnet-5-5") …);
```

| Other ways to supply a model | For |
|---|---|
| `AddModelProvider<T>()`, on the gateway's builder | A third party's provider package (MDL-3). It implements the gateway's `IModelProvider` and passes the gateway's suite (GW-PRV-2) |
| `agent.UseModel(IChatClient client, ModelDescriptor descriptor)` | A host that brings its own client. The descriptor is the gateway's type, and in it the host states what the client can do |

**A client that the host brings.** Prism-Agents puts its four decorators above such a client, as above any other. None of the gateway's decorators applies, because the client did not come from the gateway.

| With a client from `UseModel(IChatClient, ModelDescriptor)` | |
|---|---|
| Applies | The tool pipeline; the journal and replay; the context strategy; the run's budget for steps, tokens and time; the capability check, against the descriptor that the host gave |
| Does not apply | Retry, fallback, rate limits, the tenant's quota for tokens and cost, the ledger, the price table, the gateway's telemetry, redaction of what the model is sent |
| Usage | Read from `ChatResponse.Usage`, or from the `UsageContent` items of a stream. The cost is unknown, so such an agent cannot set a cost budget |
| Fallback models | Have no effect. Building such an agent with a list of them logs a warning that says so |

A host that wants the gateway's pipeline names a model reference and lets Prism-Agents ask for the client.

Prism-Agents references neither framework bridge package, `Microsoft.Agents.AI.OpenAI` or `Microsoft.Agents.AI.Anthropic`. It makes no model client at all, and an architecture rule keeps it so ([01](01-solution-structure-and-conventions.md), section 3).

## 10. Tools that a provider runs itself

A provider can run a tool on its own side: a code interpreter, a web search, an MCP server it connects to. `Microsoft.Extensions.AI` represents these as `HostedCodeInterpreterTool`, `HostedWebSearchTool` and `HostedMcpServerTool`. Such a call never reaches the tool pipeline, because the provider has made it before the response arrives. Prism Gateway passes a hosted tool through as it passes any tool declaration, and applies no policy to it. The policy and the audit are Prism-Agents'.

| Rule (SBX-15) | Design |
|---|---|
| Permission | A tenant's settings permit or forbid each kind. The default forbids all three: a provider's tool runs outside the sandbox policy, the outbound guard and approval |
| Enforcement | A hosted tool that is not permitted is removed from the request before it reaches the gateway, and an agent that names one for every tenant does not build |
| Audit | The journal client reads the provider's tool-call items out of the response and records each as a tool call with the origin `provider`, with an audit record, like any tool call |
| What cannot be done | Approval before the call, and a guard on its destination. That is why the default is to forbid |

*Revised 2026-12-24 (WP-6.10; implementation/STATUS.md, sections 2 and 4):* as built. A definition enables each tool (`EnableHostedTool`), and a tenant permits each kind (`ToolPolicy.HostedTools`); the deployment's and the tenant's tool policy apply as well, to the tool `hosted_<kind>` of the destructive class. A tool not permitted for the run's tenant is removed from the request before it reaches the gateway; the build refuses an agent whose models do not offer a tool it enables, by `IHostedToolSupport` until the gateway's descriptor declares hosted tools. The calls a provider reports are recorded in the step's request manifest with the origin `provider` and audited as `tool.call`, rather than as call records of the step.

*Revised 2026-12-24 (WP-9.4, R-4):* the deployment has a switch of its own, `Prism:Agents:Tools:HostedTools`, the kinds it permits, none by default. A tenant's permission of a kind counts only where the deployment permits it too: a write that permits another kind is refused with `settings.exceeds_deployment` (`Tools:HostedTools:<kind>`), and a stored permission the deployment no longer allows is clamped on read (design 09, section 2: a switch that widens is on only when both are).

## 11. Conformance

The suites for model providers are Prism Gateway's: `TCK-MODEL-CHAT` and `TCK-MODEL-EMBED`, in the package `PrismAI.Gateway.Conformance` ([Prism Gateway 10](../../Prism-Gateway/design/10-test-strategy-and-conformance.md)). Each supported provider passes the chat suite there, Ollama against a named reference model (MDL-10, EXT-7; GW-PRV-10). Prism-Agents publishes no suite for models. Its release names the Prism Gateway release that it was tested on, whose providers passed.

Prism-Agents relies on three things that the chat suite has to prove for every provider, because an agent's loop needs them: several tool calls in one response keep their call ids; a history that holds a call which was already invoked, marked `InformationalOnly`, and its result, is accepted and sent as a tool call and its result; and cancellation in the middle of a stream stops reading at once.

**What Prism-Agents tests itself.** Its own tests run over the scripted model of `PrismAI.Gateway.Testing` (GWY-8), with no network, on every pull request.

| Area | What is proven |
|---|---|
| The order of the four decorators | A replayed step reaches neither the budget nor the gateway. The context strategy runs before the reservation |
| The request | Every field of the `ModelRequest` of a step: the tenant, the target, the fallbacks, the capabilities it requires, the deadline, the feature, the lane and the tags. One request for each step, and none for a replayed step |
| The budget | Reservation, and refusal before a call. Settlement from `ModelCallUsage`. One budget over a tree of runs. A null cost is never counted as zero |
| The usage | The step's row and the run's totals hold what the gateway returned, after a stop at every write |
| The errors | Each exception of section 5.1 ends the run, or does not, as its row says, and the gateway's code reaches the result unchanged |
| A client that the host brings | The four decorators apply, and usage is read from the response |

[13](13-test-strategy-and-quality-gates.md), sections 5 and 6 place these tests in the tiers and in the release matrix.

## 12. Configuration

No key for models is left under `Prism:Agents`. What an operator sets for model access is Prism Gateway's, under `Prism:Gateway` ([Prism Gateway 07](../../Prism-Gateway/design/07-hosting-observability-and-operations.md), section 5).

| What an operator sets | Where |
|---|---|
| Connections, corrections to the catalogue, routes and default models | `Prism:Gateway:Connections`, `:Catalogue`, `:Routes`, `:Defaults` |
| Prices and the currency | `Prism:Gateway:Prices`, `:Currency` |
| Retry and timeouts | `Prism:Gateway:Retry` |
| Rate limits; quotas for tokens and cost | `Prism:Gateway:RateLimits`, `:Quotas` |
| Redaction of what a model is sent | `Prism:Gateway:Redaction` |
| Content of model calls in telemetry | `Prism:Gateway:Telemetry:CaptureContent` |

| Key under `Prism:Agents` that bears on a model call | Meaning | Specified in |
|---|---|---|
| `Limits`, `Limits:Ceiling` | The budget of a run: steps, tokens, cost and active time | [04](04-agent-runtime.md), section 6 |
| `Quotas` | The default quota on concurrent runs | [09](09-tenancy-security-and-audit.md), section 3 |
| `Secrets:MaxAge` | The longest that a secret which Prism-Agents fetched is kept. It does not govern model credentials | [09](09-tenancy-security-and-audit.md), section 7 |
| `Telemetry:CaptureContent` | Content on the spans that Prism-Agents emits | [11](11-observability-hosting-and-operations.md), section 5 |
| `Agents:<name>` | What a declarative definition does not carry | [04](04-agent-runtime.md), section 2.3 |

Every key is validated when the host starts, and an error names the key and the fix ([01](01-solution-structure-and-conventions.md), section 7). Prism Gateway validates its own keys the same way (GW-EXT-5).
