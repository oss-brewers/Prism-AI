// The server package (design 11, section 9): MapPrismAgents maps the runtime's routes (start a run, read it and its events, decide approvals,
// manage the tenant) into the application, where the application's own authentication and authorization guard them. Every route checks
// its permission with the registered IPermissionAuthorizer and serves the caller's tenant only.
//
//   dotnet run                    listens on http://localhost:5080 (Development: the sample's header scheme stands for a real one)
//   dotnet run -- --self-test     on the in-process test server: starts a run over HTTP, reads its result, and exits; no port is opened
//
// With no key a scripted model answers (Offline.cs): the first run gets an answer, the second calls refund_order, which waits for a lead's
// approval, and the third asks the user a question (ask_user) whose answer must match a schema.
//
// The operator console (src/Prism.Agents.WebUI.Operator, WP-8.11): once it is built (build.ps1 webui), the sample serves it under /console,
// and /sample/sign-in?user=<name>&permissions=<p1,p2> signs a development caller in with a cookie that the console then uses.
using System.ComponentModel;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Prism.Agents;
using Prism.Agents.Security;
using Prism.Agents.Server;
using Prism.Agents.Tools;
using Prism.Gateway;

var selfTest = args.Contains("--self-test");
var builder = WebApplication.CreateBuilder(args);
if (selfTest)
{
    builder.WebHost.UseTestServer();
}

builder.Services.AddPrismGateway(builder.Configuration).AddAnthropic().UseScriptedModelWhenNoKey(builder.Configuration, "claude-sonnet-5-5",
    Offline.Answer("Order 42 left the warehouse on Monday."),
    Offline.Call("refund_order", new { order = "42", amount = 25.00 }), Offline.Answer($"Order 42: {Offline.ToolResult}"),
    Offline.Call("ask_user", new
    {
        question = "Which address should the replacement go to?",
        answer_schema = new { type = "object", properties = new { postcode = new { type = "string", pattern = "^[A-Z0-9 ]{3,10}$" } }, required = new List<string> { "postcode" } },
    }),
    Offline.Answer("Thank you: the replacement goes to that address."));
builder.Services.AddPrismAgents(builder.Configuration, o => o.Tenancy.SingleTenant())
    .AddAgent("support", agent => agent.UseModel("anthropic/claude-sonnet-5-5").WithInstructions("You answer questions about orders.")
        .AddTool(AIFunctionFactory.Create(Refund, "refund_order"), ToolRisk.StateChanging).AddTool(RuntimeTools.AskUser())
        .RequireApproval(rule => rule.ForTool("refund_order").AssignTo("user:lead").AllowEdit().WithReason("A refund moves money.")));
builder.Services.AddSingleton<IPermissionAuthorizer, ClaimsAuthorizer>();
builder.Services.AddPrismAgentsServer();

// Authentication is the application's. The sample's header scheme is for development only; a real host uses its identity provider
// (JWT bearer, cookies) and maps its roles or scopes to Prism-Agents' permissions in its IPermissionAuthorizer.
if (!builder.Environment.IsDevelopment())
{
    throw new InvalidOperationException("The sample's header authentication is for development only: set ASPNETCORE_ENVIRONMENT=Development, or replace it.");
}

// The headers when a request carries them; otherwise the development cookie of /sample/sign-in, which the operator console sends.
builder.Services.AddAuthentication("Sample")
    .AddPolicyScheme("Sample", null, o => o.ForwardDefaultSelector = c =>
        c.Request.Headers.ContainsKey(SampleHeaderAuthentication.UserHeader) ? SampleHeaderAuthentication.SchemeName : CookieAuthenticationDefaults.AuthenticationScheme)
    .AddScheme<AuthenticationSchemeOptions, SampleHeaderAuthentication>(SampleHeaderAuthentication.SchemeName, null)
    .AddCookie(o =>
    {
        o.Cookie.Name = "prism-agents-sample";
        o.Cookie.SameSite = SameSiteMode.Strict;
        // An API answers 401, never a redirect to a sign-in page.
        o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
    });
builder.Services.AddAuthorization();

var app = builder.Build();
app.UseAuthentication();
app.UseAuthorization();

// The operator console, when it is built: its static files under /console, calling the routes below with the caller's cookie.
var consoleRoot = app.Configuration["Sample:Console"] is { Length: > 0 } configured ? configured
    : Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, "..", "..", "src", "Prism.Agents.WebUI.Operator", "dist"));
if (File.Exists(Path.Combine(consoleRoot, "index.html")))
{
    app.MapPrismAgentsOperatorConsole(consoleRoot, "/agents-api");
}

// FOR DEVELOPMENT ONLY, as the header scheme is: signs in the caller named, with the permissions listed, by a cookie, and opens the console.
app.MapGet("/sample/sign-in", async (HttpContext http, string user, string? permissions) =>
{
    var caller = ClaimsAuthorizer.Caller(user, (permissions ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
        new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(caller.Claims, CookieAuthenticationDefaults.AuthenticationScheme)));
    return Results.Redirect(PrismAgentsOperatorConsole.DefaultPath + "/");
});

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

[Description("Refunds an order.")]
static string Refund([Description("The order's number.")] string order, [Description("The amount to refund.")] decimal amount) =>
    $"refunded {amount:0.00} for order {order}";
