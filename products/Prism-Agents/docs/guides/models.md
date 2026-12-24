# Models

Prism-Agents calls no model provider itself. Every model call of every agent goes through Prism Gateway, in the same process: the gateway
holds the provider keys, the catalogue of models and what each can do, the prices, the retries and rate limits, the tenants' quotas and the
usage ledger. An agent names a model; the gateway does the rest.

## Wiring the gateway

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Models.cs#gateway -->
```csharp
// Prism Gateway in the same process, with the Anthropic provider and its connection "anthropic".
builder.Services.AddPrismGateway(builder.Configuration).AddAnthropic();
builder.Services.AddPrismAgents(builder.Configuration)
    .AddAgent("support", agent => agent
        .WithInstructions("You help customers with their orders.")
        .UseModel("anthropic/claude-sonnet-5-5")
        .WithFallback("anthropic/claude-haiku-5-5"));
```

`anthropic/claude-sonnet-5-5` is a **connection** of the gateway (`anthropic`, made by `AddAnthropic`) and a **model** of that connection.
The provider's key is read by Prism Gateway's secret provider, for example from `Prism:Gateway:Secrets:anthropic` in user secrets or the
environment variable `Prism__Gateway__Secrets__anthropic`. Connections, the model catalogue, prices, retries and rate limits are Prism
Gateway's configuration, under `Prism:Gateway`; see Prism Gateway's own documentation.

`WithFallback` names models the gateway tries in order when the first fails with an error that another model could avoid, such as an outage
or a rate limit. A [third party's provider](../../samples/ThirdPartyProvider) is registered with the gateway the same way, and the agent does
not change.

## Routes

A **route** is a choice of model that the operator, or a tenant, defines in Prism Gateway, so that the model can change without changing
the agent:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Models.cs#route -->
```csharp
// A route that the operator, or a tenant, defines in Prism Gateway: the gateway picks the model.
agents.AddAgent("summariser", agent => agent
    .WithInstructions("You summarise documents.")
    .UseRoute("summaries"));
```

## What the runtime checks

When the application starts, every agent's model, route and fallbacks must be known to the gateway (`agent.model_unknown` otherwise). When a
run starts, the model must be able to do what the agent needs, such as calling tools, reading images or giving structured output
(`model.capability_missing`), and the tenant must be allowed to use it (`model.not_permitted`). With a cost limit, the model must have a
price (`limits.cost_unpriced`). Errors of the provider reach the run as the gateway's codes, such as `model.rate_limited` or `model.timeout`;
[the error codes](../reference/error-codes.md) say which can succeed on a retry.

## Usage and cost

Every run counts its tokens and its estimated cost from the gateway's prices, and lists its model calls:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Models.cs#usage -->
```csharp
Console.WriteLine($"{result.Usage.InputTokens} in, {result.Usage.OutputTokens} out, {result.EstimatedCost} {result.Currency}");
foreach (var call in result.ModelCalls)
{
    Console.WriteLine($"step {call.Step}: {call.Model}, {call.Attempts} attempt(s)");
}
```

The gateway's usage ledger holds the same calls, per tenant, for billing and quotas.

## Without a key

For development, tests and continuous integration, Prism Gateway's scripted models answer under the same connection and model names, with
no key and no network:

<!-- sample: tests/Prism.Agents.DocumentationTests/Snippets/Guides/Models.cs#scripted -->
```csharp
// A scripted model under the same connection and model names: no key, no network.
var script = new ScriptedChatClient();
script.Enqueue(ScriptedResponse.WithText("Order 42 is on its way."));
var provider = new ScriptedModelProvider("anthropic");
provider.SetChatClient("claude-sonnet-5-5", script);

builder.Services.AddPrismGateway(builder.Configuration).AddModelProvider(provider);
```

The testing package builds this for you, and can record a real model's answers and replay them
([testing and evaluation](testing-and-evaluation.md)). Every [sample](../../samples/README.md) runs on a scripted model when no key is set.
