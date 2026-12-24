// A model provider of a third party (MDL-3; design 05): the provider is Prism Gateway's IChatModelProvider, registered on the gateway's
// builder with a connection; the agent names a model of that connection and nothing else. Prism-Agents does not know the provider exists:
// budgets, usage, retries and the step journal work as they do for a vendor's model.
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents;
using Prism.Gateway;
using ThirdPartyProvider;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddPrismGateway(builder.Configuration)
    .AddModelProvider(new ParrotModelProvider())
    .AddDefaultConnection(new DefaultConnectionRegistration("parrot", ParrotModelProvider.ProviderId, null));
builder.Services.AddPrismAgents(builder.Configuration, o => o.Tenancy.SingleTenant())
    .AddAgent("echo", agent => agent.UseModel("parrot/parrot-1").WithInstructions("Repeat what you are told."));

using var host = builder.Build();
await host.StartAsync();
var runner = host.Services.GetRequiredService<IAgentRunner>();
var result = await runner.RunAsync(new RunRequest { Agent = "echo", Input = [new(ChatRole.User, "Hello, parrot.")] }, default);
var call = result.ModelCalls.Single();
Console.WriteLine($"{result.Status}: {result.Output}");
Console.WriteLine($"Model {call.Model}: {call.Usage.InputTokens} tokens in, {call.Usage.OutputTokens} out, {call.Attempts} attempt(s).");
await host.StopAsync();
