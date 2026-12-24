// The server package (design 11, section 9): MapPrismAgents maps the runtime's routes (start a run, read it and its events, decide approvals,
// manage the tenant) into the application, where the application's own authentication and authorization guard them. Every route checks
// its permission with the registered IPermissionAuthorizer and serves the caller's tenant only.
//
//   dotnet run                    listens on http://localhost:5080 (Development: the sample's header scheme stands for a real one)
//   dotnet run -- --self-test     on the in-process test server: starts a run over HTTP, reads its result, and exits; no port is opened
//
// With no key a scripted model answers (Offline.cs).
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.TestHost;
using Prism.Agents;
using Prism.Agents.Security;
using Prism.Agents.Server;
using Prism.Gateway;

var selfTest = args.Contains("--self-test");
var builder = WebApplication.CreateBuilder(args);
if (selfTest)
{
    builder.WebHost.UseTestServer();
}

builder.Services.AddPrismGateway(builder.Configuration).AddAnthropic().UseScriptedModelWhenNoKey(builder.Configuration, "claude-sonnet-5-5",
    Offline.Answer("Order 42 left the warehouse on Monday."));
builder.Services.AddPrismAgents(builder.Configuration, o => o.Tenancy.SingleTenant())
    .AddAgent("support", agent => agent.UseModel("anthropic/claude-sonnet-5-5").WithInstructions("You answer questions about orders."));
builder.Services.AddSingleton<IPermissionAuthorizer, ClaimsAuthorizer>();
builder.Services.AddPrismAgentsServer();

// Authentication is the application's. The sample's header scheme is for development only; a real host uses its identity provider
// (JWT bearer, cookies) and maps its roles or scopes to Prism-Agents' permissions in its IPermissionAuthorizer.
if (!builder.Environment.IsDevelopment())
{
    throw new InvalidOperationException("The sample's header authentication is for development only: set ASPNETCORE_ENVIRONMENT=Development, or replace it.");
}

builder.Services.AddAuthentication(SampleHeaderAuthentication.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, SampleHeaderAuthentication>(SampleHeaderAuthentication.SchemeName, null);
builder.Services.AddAuthorization();

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();
app.MapPrismAgents("/agents-api").RequireAuthorization();

if (!selfTest)
{
    await app.RunAsync();
    return 0;
}

// The self-test: a client of the application, as a caller who may start runs and read them.
await app.StartAsync();
using var client = app.GetTestClient();
client.DefaultRequestHeaders.Add(SampleHeaderAuthentication.UserHeader, "ana");
client.DefaultRequestHeaders.Add(SampleHeaderAuthentication.PermissionsHeader, $"{Permissions.RunsStart},{Permissions.RunsRead},{Permissions.RunsReadContent}");

using var started = await client.PostAsJsonAsync("/agents-api/agents/support/runs", new { input = "Where is order 42?" });
var run = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("run").GetString();
Console.WriteLine($"POST /agents-api/agents/support/runs -> {(int)started.StatusCode} {started.StatusCode}, run {run}");

// The result is a conflict (409) until the run has ended.
HttpResponseMessage reply;
while ((reply = await client.GetAsync($"/agents-api/runs/{run}/result")).StatusCode == System.Net.HttpStatusCode.Conflict)
{
    reply.Dispose();
    await Task.Delay(50);
}

var result = await reply.Content.ReadFromJsonAsync<JsonElement>();
reply.Dispose();
Console.WriteLine($"GET /agents-api/runs/{run}/result -> {result.GetProperty("status").GetString()}: {result.GetProperty("output").GetString()}");

using var anonymous = app.GetTestClient();
using var refused = await anonymous.GetAsync($"/agents-api/runs/{run}/result");
Console.WriteLine($"Without credentials -> {(int)refused.StatusCode} {refused.StatusCode}");
using var health = await anonymous.GetAsync(PrismAgentsEndpoints.ReadyPath);
Console.WriteLine($"GET {PrismAgentsEndpoints.ReadyPath} -> {(int)health.StatusCode} {health.StatusCode}");
await app.StopAsync();
return 0;
