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
