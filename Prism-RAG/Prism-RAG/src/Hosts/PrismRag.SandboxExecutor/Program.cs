// The remote sandbox executor (WP-8.11): POST /execute runs a program of the remote sandbox protocol, GET /health says
// which languages it runs. A request carries the executor's bearer token when one is set.
using Microsoft.Extensions.Options;
using PrismRag.Plugins.Sandbox.Remote;
using PrismRag.SandboxExecutor;

var builder = WebApplication.CreateSlimBuilder(args);
builder.Services.AddOptions<ExecutorOptions>().Bind(builder.Configuration.GetSection(ExecutorOptions.Section)).ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddSingleton(provider => provider.GetRequiredService<IOptions<ExecutorOptions>>().Value);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ProgramRunner>();
builder.Services.ConfigureHttpJsonOptions(json => json.SerializerOptions.DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull);
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxRequestBodySize = 64L * 1024 * 1024);

var app = builder.Build();
var settings = app.Services.GetRequiredService<ExecutorOptions>();
var token = settings.TokenFile is { Length: > 0 } file ? (await File.ReadAllTextAsync(file).ConfigureAwait(false)).Trim() : settings.Token;

bool Authorized(HttpContext context) =>
    string.IsNullOrEmpty(token) || string.Equals(context.Request.Headers.Authorization.ToString(), "Bearer " + token, StringComparison.Ordinal);

app.MapGet("/health", (HttpContext context) => Authorized(context) ? Results.Ok(new { languages = ProgramRunner.Languages }) : Results.Unauthorized());
app.MapPost("/execute", async (RemoteExecuteRequest? request, ProgramRunner runner, HttpContext context) =>
{
    if (!Authorized(context))
    {
        return Results.Unauthorized();
    }

    if (request is null || string.IsNullOrEmpty(request.Code))
    {
        return Results.BadRequest(new { error = "Give the language and the code." });
    }

    if (request.AllowNetwork)
    {
        return Results.BadRequest(new { error = "This executor runs programs without a network." });
    }

    return ProgramRunner.Languages.Contains(request.Language, StringComparer.Ordinal)
        ? Results.Json(await runner.RunAsync(request, context.RequestAborted).ConfigureAwait(false))
        : Results.BadRequest(new { error = $"The executor does not run {request.Language}." });
});

await app.RunAsync().ConfigureAwait(false);

/// <summary>The entry point, for a test host.</summary>
public partial class Program;
