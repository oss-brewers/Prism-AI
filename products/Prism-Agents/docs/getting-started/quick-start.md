# Quick start

A working agent with one tool, in a console program, in memory, on one model from Prism Gateway: fewer than 20 lines of application code
(DX-3). It needs no database and no service other than the model provider (DX-1), and with no key it answers from a scripted model, so it
runs anywhere.

## What you need

- The .NET 11 SDK.
- For a real model: an Anthropic API key. Without one, the sample answers from a scripted model and calls no provider.

## Run the sample

```
dotnet run --project samples/QuickStart
```

It prints:

```
The weather in Pune: Sunny in Pune.
```

`dotnet run` takes the development environment from the sample's launch profile. The in-memory stores are refused in production, so that a
production host with no durable store fails before it loses a run (design 02, section 11): run the built program with
`DOTNET_ENVIRONMENT=Development`, or register durable stores (`AddPostgreSqlStores`).

To use the real model, put the key where Prism Gateway's secret provider reads it, then run again:

```
dotnet user-secrets --project samples/QuickStart set "Prism:Gateway:Secrets:anthropic" "<your key>"
```

or set the environment variable `Prism__Gateway__Secrets__anthropic`.

## The code

The whole program, `samples/QuickStart/Program.cs`. The documentation build compares this block with the sample's file, so it cannot drift
(`QuickStartSampleTests`).

<!-- sample: samples/QuickStart/Program.cs -->
```csharp
// The quick start (DX-3; design 01, section 6): an agent with one tool in a console program, in memory, on one model from Prism Gateway.
// With no key in configuration (Prism:Gateway:Secrets:anthropic) a scripted model answers in its place (OfflineScript.cs), so it runs anywhere.
using System.ComponentModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents;
using Prism.Agents.Tools;
using Prism.Gateway;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddPrismGateway(builder.Configuration).AddAnthropic().UseScriptedModelWhenNoKey(builder.Configuration);
builder.Services.AddPrismAgents(builder.Configuration, o => o.Tenancy.SingleTenant())
    .AddAgent("helper", agent => agent
        .UseModel("anthropic/claude-sonnet-5-5")
        .WithInstructions("You answer briefly.")
        .AddTool(AIFunctionFactory.Create(Weather, "weather"), ToolRisk.ReadOnly));

using var host = builder.Build();
await host.StartAsync();
var runner = host.Services.GetRequiredService<IAgentRunner>();
var result = await runner.RunAsync(new RunRequest { Agent = "helper", Input = [new(ChatRole.User, "What is the weather in Pune?")] }, default);
Console.WriteLine(result.Output);
await host.StopAsync();

[Description("Gets the weather for a city.")]
static string Weather([Description("The city.")] string city) => $"Sunny in {city}.";
```

Line by line:

- `AddPrismGateway(...).AddAnthropic()` registers Prism Gateway in the process with the Anthropic provider and its connection `anthropic`.
  Every model call of every agent goes through the gateway, which holds the keys, the prices, the quotas and the usage ledger (decision D14).
- `UseScriptedModelWhenNoKey` is the sample's own helper (`OfflineScript.cs` and `samples/Shared/Offline.cs`): with no key it puts a scripted
  model in the provider's place. In your own program leave it out: `AddPrismGateway(builder.Configuration).AddAnthropic();`.
- `AddPrismAgents` registers the runtime with its defaults: the in-process run host, the in-memory stores, the deny-all authorizer and
  the configuration's secret provider. `SingleTenant()` makes the process one tenant, `default`, created at start.
- `AddAgent` defines the agent: its model by connection and name, its instructions, and its tool. `ToolRisk.ReadOnly` tells the runtime the
  tool changes nothing, so it runs with no approval and may be retried.
- `RunAsync` starts a run, waits for its end and returns its result: the output, the status, the usage and cost, the steps.

## In your own project

```
dotnet new console -n MyAgent
cd MyAgent
dotnet add package PrismAI.Agents
dotnet add package PrismAI.Gateway
dotnet add package PrismAI.Gateway.Providers.Anthropic
dotnet add package Microsoft.Extensions.Hosting
```

Then the program above, without `UseScriptedModelWhenNoKey`, and the key in configuration. Run it with `DOTNET_ENVIRONMENT=Development`.

## Next

Each sample runs as it is, with the scripted model, and has a README with what it needs ([the samples](../../samples/README.md)):

| Sample | Shows |
|---|---|
| [QuickStart](../../samples/QuickStart) | This page |
| [Approvals](../../samples/Approvals) | A tool that waits for a person's decision, on the in-process host |
| [DurableApprovals](../../samples/DurableApprovals) | The same on Prism AI Workflow: the wait survives its process, and a second process decides from the queue (PostgreSQL) |
| [KnowledgeAgent](../../samples/KnowledgeAgent) | Retrieval from Prism-RAG as the user, with sources and citations |
| [CodeInterpreter](../../samples/CodeInterpreter) | The code tool in a container sandbox: a file in, a chart out |
| [MultiAgent](../../samples/MultiAgent) | Governed agents in the framework's workflows, under one budget |
| [ThirdPartyProvider](../../samples/ThirdPartyProvider) | A model provider of a third party, used with no change to the agent |
| [Server](../../samples/Server) | The runtime's HTTP interface in an ASP.NET Core application |
| [Evaluation](../../samples/Evaluation) | An evaluation set scored and compared with a baseline |
