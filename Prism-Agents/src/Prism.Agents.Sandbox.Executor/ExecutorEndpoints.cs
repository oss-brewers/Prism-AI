using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Prism.Agents.Sandbox.Executor;

/// <summary>The routes of the executor (protocol, sections 3 to 6): health and capabilities, execute, sessions and their files, each behind the
/// bearer token, compared in constant time and checked before anything is read or created; and liveness and readiness, without a token, for
/// the platform that runs it.</summary>
internal static class ExecutorEndpoints
{
    /// <summary>The caller of a request in the Development environment when no caller is configured.</summary>
    public const string DevelopmentCaller = "development";

    public static void Map(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            context.Response.Headers[ExecutorProtocol.VersionHeader] = ExecutorProtocol.Version;
            await next(context);
        });

        app.MapGet("/healthz/live", () => Results.Json(new { live = true }, ExecutorProtocol.Json));
        app.MapGet("/healthz/ready", async (ExecutorService executor, CancellationToken ct) =>
        {
            var health = await executor.HealthAsync(ct);
            return Results.Json(new { ready = health.Healthy, reason = health.Healthy ? null : health.Description }, ExecutorProtocol.Json,
                statusCode: health.Healthy ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
        });

        app.MapGet("/health", (HttpContext context, ExecutorService executor) => GuardedAsync(context, async (_, ct) =>
        {
            var health = await executor.HealthAsync(ct);
            return health.Healthy
                ? Results.Json(new WireHealth(executor.Languages), ExecutorProtocol.Json)
                : Error(HttpStatusCode.ServiceUnavailable, "unavailable", "The executor cannot run code now.");
        }));
        app.MapGet("/capabilities", (HttpContext context, ExecutorService executor) =>
            GuardedAsync(context, async (_, ct) => Results.Json(await executor.CapabilitiesAsync(ct), ExecutorProtocol.Json)));
        app.MapPost("/execute", (HttpContext context, ExecutorService executor) => GuardedAsync(context, async (caller, ct) =>
        {
            var message = await ReadAsync<WireExecute>(context, ct);
            return Results.Json(await executor.ExecuteAsync(caller, message, ct), ExecutorProtocol.Json);
        }));
        app.MapPost("/sessions/{id}", (HttpContext context, string id, ExecutorService executor) => GuardedAsync(context, async (caller, ct) =>
        {
            var message = await ReadAsync<WireOpen>(context, ct);
            return Results.Json(await executor.OpenAsync(caller, id, message, ct), ExecutorProtocol.Json);
        }));
        app.MapDelete("/sessions/{id}", (HttpContext context, string id, ExecutorService executor) =>
            GuardedAsync(context, async (caller, ct) => Results.Json(new WireEnded(await executor.EndAsync(caller, id, ct)), ExecutorProtocol.Json)));
        app.MapGet("/sessions/{id}/files", (HttpContext context, string id, ExecutorService executor) =>
            GuardedAsync(context, async (caller, ct) => Results.Json(await executor.ListFilesAsync(caller, id, ct), ExecutorProtocol.Json)));
        app.MapPut("/sessions/{id}/files/{**name}", (HttpContext context, string id, string name, ExecutorService executor) => GuardedAsync(context, async (caller, ct) =>
        {
            await executor.PutFileAsync(caller, id, Decoded(name), context.Request.Body, context.Request.ContentLength, ct);
            return Results.NoContent();
        }));
        app.MapGet("/sessions/{id}/files/{**name}", (HttpContext context, string id, string name, ExecutorService executor) => GuardedAsync(context, async (caller, ct) =>
            Results.Bytes(await executor.GetFileAsync(caller, id, Decoded(name), ct), "application/octet-stream")));
    }

    /// <summary>The caller whose token a request carries, compared in constant time with every caller's; null when it carries none that is
    /// known. In Development with no caller configured, every request is the development caller's.</summary>
    public static string? Authenticate(HttpContext context, ExecutorOptions options, IHostEnvironment environment)
    {
        if (options.Callers.Count == 0)
        {
            return environment.IsDevelopment() ? DevelopmentCaller : null;
        }

        var header = context.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.Ordinal) ? header["Bearer ".Length..].Trim() : string.Empty;
        var presented = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        string? found = null;
        foreach (var caller in options.Callers)
        {
            // Every caller is compared, so that the time taken says nothing of which token matched or how far.
            if (CryptographicOperations.FixedTimeEquals(presented, SHA256.HashData(Encoding.UTF8.GetBytes(caller.Token))) && token.Length > 0)
            {
                found = caller.Name;
            }
        }

        return found;
    }

    private static async Task<IResult> GuardedAsync(HttpContext context, Func<string, CancellationToken, Task<IResult>> handle)
    {
        var services = context.RequestServices;
        var caller = Authenticate(context, services.GetRequiredService<IOptions<ExecutorOptions>>().Value, services.GetRequiredService<IHostEnvironment>());
        if (caller is null)
        {
            return Error(HttpStatusCode.Unauthorized, "unauthenticated", "The request carries no token the executor knows.");
        }

        try
        {
            return await handle(caller, context.RequestAborted);
        }
        catch (ExecutorRefusal refusal)
        {
            if (refusal.RetryAfter is { } wait)
            {
                context.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            }

            return Error(refusal.Status, refusal.Code, refusal.Message, refusal.Control);
        }
    }

    // The server decodes a path but for its escaped slashes, which a catch-all route value keeps: they are slashes of the name, and the name's
    // segments are checked as such.
    private static string Decoded(string name) => name.Replace("%2F", "/", StringComparison.OrdinalIgnoreCase);

    private static async Task<T> ReadAsync<T>(HttpContext context, CancellationToken ct)
    {
        try
        {
            return await JsonSerializer.DeserializeAsync<T>(context.Request.Body, ExecutorProtocol.Json, ct)
                ?? throw new ExecutorRefusal(HttpStatusCode.BadRequest, "invalid_request", "The body is empty.");
        }
        catch (JsonException exception)
        {
            throw new ExecutorRefusal(HttpStatusCode.BadRequest, "invalid_request", $"The body is not the route's JSON: {exception.Message}");
        }
    }

    private static IResult Error(HttpStatusCode status, string code, string message, string? control = null) =>
        Results.Json(new WireError(message, code, control), ExecutorProtocol.Json, statusCode: (int)status);
}
