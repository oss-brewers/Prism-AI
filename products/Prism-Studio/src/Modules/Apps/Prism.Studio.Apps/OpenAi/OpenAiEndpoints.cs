using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Prism.Studio.Apps.Streams;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Planes;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.OpenAi;

/// <summary>The OpenAI form (T9.5; L07, section 9; design 08, section 2.4): <c>POST /openai/v1/chat/completions</c>, <c>POST /openai/v1/responses</c>
/// and <c>GET /openai/v1/models</c>, outside <c>/api/v1</c>, with a key. The routes follow OpenAI's interface, which OpenAI describes: they are left
/// out of Studio's own description. Every error is OpenAI's error object with Studio's code.</summary>
public sealed class OpenAiEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var form = endpoints.MapGroup(OpenAiErrors.BasePath).ExcludeFromDescription();
        form.MapPost("/chat/completions", (HttpContext http, OpenAiRoutes routes, CancellationToken ct) => routes.ChatAsync(http, ct)).WithName("OpenAiChatCompletions");
        form.MapPost("/responses", (HttpContext http, OpenAiRoutes routes, CancellationToken ct) => routes.ResponsesAsync(http, ct)).WithName("OpenAiResponses");
        form.MapGet("/models", (OpenAiRoutes routes, CancellationToken ct) => routes.ModelsAsync(ct)).WithName("OpenAiModels");
        form.MapGet("/models/{**model}", (string model, OpenAiRoutes routes, CancellationToken ct) => routes.ModelAsync(model, ct)).WithName("OpenAiModel");
    }
}

/// <summary>The handlers of the OpenAI form: read the request, start the app's run, and answer its events in OpenAI's shape, streamed or whole.</summary>
public sealed class OpenAiRoutes(IWorkspaceContext workspace, OpenAiForm form, RunStreams streams, StreamLimits limits, IHostApplicationLifetime lifetime, TimeProvider time)
{
    /// <summary>The response header that names the fields the app's design decides instead, which were ignored.</summary>
    public const string IgnoredHeader = "X-Prism-Ignored-Fields";

    /// <summary><c>POST /openai/v1/chat/completions</c>.</summary>
    public Task<IResult> ChatAsync(HttpContext http, CancellationToken ct) =>
        AnswerAsync(http, OpenAiRequests.ReadChat, (turn, answer, created) => new ChatCompletionWriter(turn, answer, created), ct);

    /// <summary><c>POST /openai/v1/responses</c>.</summary>
    public Task<IResult> ResponsesAsync(HttpContext http, CancellationToken ct) =>
        AnswerAsync(http, OpenAiRequests.ReadResponses, (turn, answer, created) => new ResponsesWriter(turn, answer, created), ct);

    /// <summary><c>GET /openai/v1/models</c>: each app the key may use, as <c>app/&lt;slug&gt;</c>.</summary>
    public async Task<IResult> ModelsAsync(CancellationToken ct)
    {
        var models = await form.ModelsAsync(ct);
        return Json(new JsonObject { ["object"] = "list", ["data"] = new JsonArray([.. models.Select(m => (JsonNode)Model(m))]) });
    }

    /// <summary><c>GET /openai/v1/models/{model}</c>.</summary>
    public async Task<IResult> ModelAsync(string model, CancellationToken ct) =>
        await form.ModelAsync(model, ct) is { } app ? Json(Model(app)) : OpenAiErrors.Result(OpenAiRequests.ModelNotFound(model));

    private JsonObject Model(Domain.App app) => new()
    {
        ["id"] = OpenAiRequests.AppPrefix + app.Slug,
        ["object"] = "model",
        ["created"] = app.CreatedAt.ToUnixTimeSeconds(),
        ["owned_by"] = workspace.RequireWorkspace().Value,
        ["name"] = app.Name,
    };

    private async Task<IResult> AnswerAsync(HttpContext http, Func<JsonElement, Result<OpenAiTurn>> read, Func<OpenAiTurn, OpenAiAnswer, long, IOpenAiWriter> writerOf,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        JsonElement body;
        try
        {
            body = await JsonSerializer.DeserializeAsync<JsonElement>(http.Request.Body, cancellationToken: ct);
        }
        catch (JsonException)
        {
            return OpenAiErrors.Result(OpenAiRequests.Invalid("body", "The body is not JSON."));
        }

        var turn = read(body);
        if (turn.IsFailure)
        {
            return OpenAiErrors.Result(turn.Error!);
        }

        if (turn.Value.Ignored.Count > 0)
        {
            http.Response.Headers[IgnoredHeader] = string.Join(", ", turn.Value.Ignored);
        }

        IDisposable? place = null;
        if (turn.Value.Stream)
        {
            place = limits.TryEnter(workspace.RequirePrincipal().Subject, out var refusal);
            if (place is null)
            {
                return OpenAiErrors.Result(refusal!);
            }
        }

        using (place)
        {
            Result<OpenAiStarted> started;
            try
            {
                started = await form.StartAsync(turn.Value, ct);
            }
            catch (PlaneException failure)
            {
                return OpenAiErrors.Result(failure.Error);
            }

            if (started.IsFailure)
            {
                return OpenAiErrors.Result(started.Error!);
            }

            var run = started.Value.Run;
            var answer = new OpenAiAnswer(run.Run, run.Session, workspace.RequireWorkspace(), run.Component);
            var writer = writerOf(turn.Value, answer, time.GetUtcNow().ToUnixTimeSeconds());
            var events = streams.Open(run.Principal, run.Run, null, ct);
            if (!turn.Value.Stream)
            {
                // Asked for whole: the run goes on if the caller leaves, and its follower records it.
                try
                {
                    await foreach (var item in events.WithCancellation(ct))
                    {
                        writer.Read(item);
                        if (answer.Ended)
                        {
                            break;
                        }
                    }
                }
                catch (PlaneException failure)
                {
                    return OpenAiErrors.Result(failure.Error);
                }

                return writer.Whole();
            }

            await StreamAsync(http.Response, writer, events, ct);
            return Results.Empty;
        }
    }

    // The frames of a run's answer, a comment whenever it is quiet, and the closing frames once it has ended; a caller who leaves leaves the run
    // running.
    private async Task StreamAsync(HttpResponse response, IOpenAiWriter writer, IAsyncEnumerable<StudioEvent> events, CancellationToken ct)
    {
        SseWriter.Start(response);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime.ApplicationStopping);
        try
        {
            await WriteAsync(response, writer.Opening(), linked.Token);
            await using var enumerator = events.GetAsyncEnumerator(linked.Token);
            Task<bool>? next = null;
            while (!writer.Answer.Ended)
            {
                next ??= enumerator.MoveNextAsync().AsTask();
                var beat = Task.Delay(SseWriter.Heartbeat, time, linked.Token);
                if (await Task.WhenAny(next, beat) == beat)
                {
                    await SseWriter.CommentAsync(response, linked.Token);
                    continue;
                }

                if (!await next)
                {
                    break;
                }

                next = null;
                await WriteAsync(response, writer.Read(enumerator.Current), linked.Token);
            }

            await WriteAsync(response, writer.Closing(), linked.Token);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            // The caller left, or the host is stopping: the run goes on, and its follower records it.
        }
        catch (PlaneException failure)
        {
            await response.WriteAsync("data: " + OpenAiErrors.Body(failure.Error).ToJsonString() + "\n\ndata: [DONE]\n\n", CancellationToken.None);
        }
    }

    private static async Task WriteAsync(HttpResponse response, IReadOnlyList<string> frames, CancellationToken ct)
    {
        if (frames.Count == 0)
        {
            return;
        }

        foreach (var frame in frames)
        {
            await response.WriteAsync(frame, ct);
        }

        await response.Body.FlushAsync(ct);
    }

    private static IResult Json(JsonObject value) => Results.Text(value.ToJsonString(), "application/json");
}
