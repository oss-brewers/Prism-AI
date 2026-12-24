// Knowledge from Prism-RAG (design 07, section 6): before each run the agent retrieves passages for the user's question from the tenant's
// Prism-RAG workspace, as that user (with the user's own Prism-RAG token, so the user sees only what Prism-RAG lets them see), and gives
// them to the model as one numbered block of data. The answer cites passages as [n]; the result resolves each to its source.
//
// The tenant's connection is a tenant setting, written by its administrator. Configure PrismRag:Endpoint, PrismRag:Workspace and
// PrismRag:UserToken to use a running Prism-RAG; with none, OfflinePrismRag answers Prism-RAG's retrieval route in process. With no key a
// scripted model answers (Offline.cs).
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents;
using Prism.Agents.PrismRag;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Gateway;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddPrismGateway(builder.Configuration).AddAnthropic().UseScriptedModelWhenNoKey(builder.Configuration, "claude-sonnet-5-5",
    Offline.Answer("Refunds are paid within 30 days of the return [1]. A gift is refunded as store credit [2]."));
builder.Services.AddSingleton<IPermissionAuthorizer, ClaimsAuthorizer>();
var prismRag = OfflinePrismRag.UseWhenNotConfigured(builder.Services, builder.Configuration);
builder.Services.AddPrismAgents(builder.Configuration, o => o.Tenancy.SingleTenant())
    .AddPrismRag(builder.Configuration)
    .AddAgent("policies", agent => agent
        .UseModel("anthropic/claude-sonnet-5-5")
        .WithInstructions("You answer questions about the company's policies from the passages you are given, and cite them.")
        .UsePrismRag(rag => rag.Retrieve(o => o with { Datasets = ["policies"], TopN = 4 })));

using var host = builder.Build();
await host.StartAsync();

// The tenant's administrator connects the tenant to its Prism-RAG workspace (a setting of the tenant, versioned).
var admin = ClaimsAuthorizer.Caller("admin", Permissions.SettingsRead, Permissions.SettingsWrite);
var tenants = host.Services.GetRequiredService<ITenantAdministration>();
var tenant = new TenantId("default");
var current = await tenants.ReadSettingsAsync(admin, tenant, null, default);
await tenants.UpdateSettingsAsync(admin, tenant, (current?.Settings ?? new TenantSettings()) with
{
    PrismRag = new PrismRagSettings { Endpoint = prismRag.Endpoint, Workspace = prismRag.Workspace },
}, current?.Version ?? 0, default);

// Ann asks; retrieval runs with her Prism-RAG token.
var runner = host.Services.GetRequiredService<IAgentRunner>();
var result = await runner.RunAsync(new RunRequest
{
    Agent = "policies",
    Input = [new(ChatRole.User, "How long do refunds take?")],
    User = new RunPrincipal(new UserId("ann")),
    UserTokens = new Dictionary<string, string> { [PrismRagConnection.Audience] = prismRag.UserToken },
}, default);

Console.WriteLine($"{result.Status}: {result.Output}");
foreach (var source in result.Sources)
{
    Console.WriteLine($"  source [{source.Number}] {source.DocumentName} (dataset {source.Dataset}, page {string.Join(", ", source.Pages)})");
}

foreach (var citation in result.Citations)
{
    Console.WriteLine($"  citation [{citation.Number}] -> {citation.Source.DocumentName}");
}

await host.StopAsync();
