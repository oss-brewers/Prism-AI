using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using Prism.Agents.Events;
using Prism.Agents.Security;
using Prism.Agents.Storage;

namespace Prism.Agents.Server;

/// <summary>The routes of runs (design 11, section 9): start, read, list, the event stream, the result and the files of a run.</summary>
internal static class RunRoutes
{
    public static void Map(RouteGroupBuilder group, ServerContext server)
    {
        group.MapPost("/agents/{agent}/runs", (HttpContext http, string agent) => StartAsync(http, server, agent))
            .WithName("StartRun").WithTags("Runs")
            .WithSummary("Starts a run of the agent. With Accept: text/event-stream the response is the run's event stream; otherwise 202 with the run's location. Idempotency-Key makes a retried start return the first run. Needs runs.start.")
            .Accepts<StartRunBody>("application/json")
            .Produces<StartedRun>(StatusCodes.Status202Accepted).Produces(StatusCodes.Status200OK, contentType: "text/event-stream")
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/runs", (HttpContext http, string? session, string? status, string? agent, string? root, string? createdFrom, string? createdBefore,
                string? limit, string? cursor) => ListAsync(http, session, status, agent, root, createdFrom, createdBefore, limit, cursor))
            .WithName("ListRuns").WithTags("Runs")
            .WithSummary("The caller's tenant's runs, newest first, in pages of at most 200, by session, status, agent and time. Needs runs.read.")
            .Produces(StatusCodes.Status200OK, contentType: "application/json").ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/runs/{runId}", async (HttpContext http, string runId) =>
            {
                var record = await http.RequestServices.GetRequiredService<IRunReader>().GetAsync(http.User, ServerRequest.RunOf(runId), http.RequestAborted);
                return record is null ? NotFound(http, runId) : Results.Json(record, ServerJson.Options);
            })
            .WithName("GetRun").WithTags("Runs").WithSummary("The run record, with its status as the run host reports it and its host reference. Needs runs.read.")
            .Produces(StatusCodes.Status200OK, contentType: "application/json").ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/runs/{runId}/result", async (HttpContext http, string runId) =>
            {
                var result = await http.RequestServices.GetRequiredService<IRunReader>().GetResultAsync(http.User, ServerRequest.RunOf(runId), http.RequestAborted);
                return result is null ? NotFound(http, runId) : Results.Json(result, ServerJson.Options);
            })
            .WithName("GetRunResult").WithTags("Runs")
            .WithSummary("The result of a run that has ended. Needs runs.read; its output and messages only with runs.read_content.")
            .Produces(StatusCodes.Status200OK, contentType: "application/json").ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/runs/{runId}/events", (HttpContext http, string runId, string? after) => EventsAsync(http, server, runId, after))
            .WithName("ReadRunEvents").WithTags("Runs")
            .WithSummary("The run's event stream as server-sent events: the id is the event's sequence, the name its type. Last-Event-ID (or after) resumes after a sequence. A client that disconnects detaches; it does not cancel the run. Needs runs.read.")
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream").ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status429TooManyRequests);

        group.MapGet("/runs/{runId}/files/{fileId}", (HttpContext http, string runId, string fileId) => FileAsync(http, runId, fileId))
            .WithName("ReadRunFile").WithTags("Runs").WithSummary("A file the run received or produced, as a stream. Needs runs.read_content.")
            .Produces(StatusCodes.Status200OK, contentType: "application/octet-stream").ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);

        // What an operator console needs beside the routes above (WP-8.11; design 11, section 9.1): what a waiting run waits for, and its files.
        group.MapGet("/runs/{runId}/pending", (HttpContext http, string runId) => PendingAsync(http, runId))
            .WithName("ReadRunPending").WithTags("Runs")
            .WithSummary("What the run waits for while it is parked, as its run host reports it: each approval with its terms (no argument), and each question to the user with its question, the schema of its answer and its expiry. Empty for a run that waits for nothing. Needs runs.read.")
            .Produces(StatusCodes.Status200OK, contentType: "application/json").ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/runs/{runId}/files", (HttpContext http, string runId, string? limit, string? cursor) => FilesAsync(http, runId, limit, cursor))
            .WithName("ListRunFiles").WithTags("Runs")
            .WithSummary("The records of the files the run received or produced, newest first, in pages of at most 200: name, media type, origin, size and SHA-256. Needs runs.read_content.")
            .Produces(StatusCodes.Status200OK, contentType: "application/json").ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
    }

    // The run is found in the caller's tenant alone before the permission is asked, as the library's reader does (TEN-3).
    private static async Task<IResult> PendingAsync(HttpContext http, string runId)
    {
        var run = ServerRequest.RunOf(runId);
        var tenant = http.Tenant();
        if (await http.RequestServices.GetRequiredService<IRunStore>().GetAsync(tenant, run, http.RequestAborted) is not { } record)
        {
            return NotFound(http, runId);
        }

        await http.RequestServices.GetRequiredService<IPermissionGate>().DemandAsync(http.User, tenant, Permissions.RunsRead, ResourceRef.Run(run), http.RequestAborted);
        var state = record.IsTerminal ? null : await http.RequestServices.GetRequiredService<Hosting.IRunHost>().GetStateAsync(tenant, run, http.RequestAborted);
        return Results.Json(new { items = state?.Pending ?? [] }, ServerJson.Options);
    }

    private static async Task<IResult> FilesAsync(HttpContext http, string runId, string? limit, string? cursor)
    {
        var run = ServerRequest.RunOf(runId);
        var tenant = http.Tenant();
        var query = new FileQuery { Run = run, Limit = Limit(limit), Cursor = cursor };
        if (await http.RequestServices.GetRequiredService<IRunStore>().GetAsync(tenant, run, http.RequestAborted) is null)
        {
            return NotFound(http, runId);
        }

        await http.RequestServices.GetRequiredService<IPermissionGate>().DemandAsync(http.User, tenant, Permissions.RunsReadContent, ResourceRef.Run(run), http.RequestAborted);
        return Results.Json(await http.RequestServices.GetRequiredService<IFileStore>().ListAsync(tenant, query, http.RequestAborted), ServerJson.Options);
    }

    private static async Task<IResult> StartAsync(HttpContext http, ServerContext server, string agent)
    {
        var tenant = http.Tenant();
        var gate = http.RequestServices.GetRequiredService<IPermissionGate>();
        await gate.DemandAsync(http.User, tenant, Permissions.RunsStart, new ResourceRef("agent", agent), http.RequestAborted);
        var body = await ServerRequest.ReadObjectAsync(http, server);
        var streaming = http.Request.Headers.Accept.Any(a => a is not null && a.Contains("text/event-stream", StringComparison.OrdinalIgnoreCase));
        if (streaming)
        {
            // The stream is the run's events, read as the caller: it needs runs.read as well, asked before anything is started.
            await gate.DemandAsync(http.User, tenant, Permissions.RunsRead, null, http.RequestAborted);
        }

        var request = new RunRequest
        {
            Agent = agent,
            AgentVersion = ServerRequest.String(body, "agentVersion"),
            Input = Input(body),
            Session = ServerRequest.String(body, "session") is { } session
                ? SessionId.TryParse(session, out var id) ? id : throw ServerRequest.Invalid("'session' is not a valid session identifier.")
                : null,
            IdempotencyKey = IdempotencyKey(http, server),
            Caller = http.User,
            Headers = ServerRequest.Headers(http.Request),
            User = UserId.TryParse(ServerRequest.Actor(http.User), out var user) ? new RunPrincipal(user) { DisplayName = http.User.Identity?.Name } : null,
            Metadata = Metadata(body),
            DryRun = body.TryGetProperty("dryRun", out var dry) && dry.ValueKind == JsonValueKind.True,
        };

        if (streaming)
        {
            using var slot = server.Streams.TryEnter(tenant, http.User);
            if (slot is null)
            {
                return StreamLimit(http, server);
            }

            var handle = await http.RequestServices.GetRequiredService<IAgentRunner>().StartAsync(request, http.RequestAborted);
            http.Response.Headers.Location = $"{server.Prefix}/runs/{handle.Id}";
            await StreamAsync(http, server, http.RequestServices.GetRequiredService<IRunReader>().ReadEventsAsync(http.User, handle.Id, 0, follow: true, http.RequestAborted));
            return Results.Empty;
        }

        var started = await http.RequestServices.GetRequiredService<IAgentRunner>().StartAsync(request, http.RequestAborted);
        return new Located(Results.Json(new StartedRun(started.Id.Value, started.Session.Value), ServerJson.Options, statusCode: StatusCodes.Status202Accepted),
            $"{server.Prefix}/runs/{started.Id}");
    }

    private static async Task<IResult> ListAsync(HttpContext http, string? session, string? status, string? agent, string? root, string? createdFrom, string? createdBefore,
        string? limit, string? cursor)
    {
        var query = new RunQuery
        {
            Session = session is null ? null : SessionId.TryParse(session, out var s) ? s : throw ServerRequest.Invalid("'session' is not a valid session identifier."),
            Status = status is null ? null : Enum.TryParse<Runs.RunStatus>(status, ignoreCase: true, out var st) && Enum.IsDefined(st) ? st : throw ServerRequest.Invalid("'status' is not a run status."),
            Agent = agent,
            RootRun = root is null ? null : ServerRequest.RunOf(root),
            CreatedFrom = Time(createdFrom, "createdFrom"),
            CreatedBefore = Time(createdBefore, "createdBefore"),
            Limit = Limit(limit),
            Cursor = cursor,
        };
        var page = await http.RequestServices.GetRequiredService<IRunReader>().ListAsync(http.User, query, http.RequestAborted);
        return Results.Json(page, ServerJson.Options);
    }

    private static async Task<IResult> EventsAsync(HttpContext http, ServerContext server, string runId, string? after)
    {
        var run = ServerRequest.RunOf(runId);
        var last = http.Request.Headers["Last-Event-ID"].FirstOrDefault() ?? after;
        long sequence = 0;
        if (last is not null && (!long.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out sequence)))
        {
            throw ServerRequest.Invalid("Last-Event-ID (or after) must be the sequence of an event.");
        }

        // The run and the permission are checked before the stream opens, so that a refusal is problem details and not an empty stream.
        var reader = http.RequestServices.GetRequiredService<IRunReader>();
        if (await reader.GetAsync(http.User, run, http.RequestAborted) is null)
        {
            return NotFound(http, runId);
        }

        using var slot = server.Streams.TryEnter(http.Tenant(), http.User);
        if (slot is null)
        {
            return StreamLimit(http, server);
        }

        await StreamAsync(http, server, reader.ReadEventsAsync(http.User, run, sequence, follow: true, http.RequestAborted));
        return Results.Empty;
    }

    private static async Task<IResult> FileAsync(HttpContext http, string runId, string fileId)
    {
        var run = ServerRequest.RunOf(runId);
        var id = FileId.TryParse(fileId, out var file) ? file : throw ServerRequest.Invalid("The file is not a valid file identifier.");
        var opened = await http.RequestServices.GetRequiredService<IRunControl>().OpenFileAsync(http.User, run, id, http.RequestAborted);
        if (opened is null)
        {
            return ServerProblems.From(http, AgentErrorCodes.FileNotFound, $"The run '{run}' has no file '{id}'.");
        }

        http.Response.RegisterForDisposeAsync(opened);
        return Results.Stream(opened.Content, opened.Record.MediaType, opened.Record.Name, enableRangeProcessing: false,
            entityTag: new EntityTagHeaderValue("\"" + opened.Record.Sha256 + "\""));
    }

    /// <summary>Writes the events as server-sent events until the run ends or the client goes: the id is the sequence (none for a transient
    /// event), the name the type, a comment line at the keep-alive interval.</summary>
    private static async Task StreamAsync(HttpContext http, ServerContext server, IAsyncEnumerable<RunEvent> events)
    {
        var response = http.Response;
        response.StatusCode = StatusCodes.Status200OK;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no";
        http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();

        var ct = http.RequestAborted;
        using var writing = new SemaphoreSlim(1, 1);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        await response.StartAsync(ct);
        var keepAlive = KeepAliveAsync(http, server, writing, stop.Token);
        try
        {
            await foreach (var e in events.WithCancellation(ct))
            {
                var frame = new StringBuilder();
                if (!e.IsTransient && e.Sequence > 0)
                {
                    frame.Append("id: ").Append(e.Sequence.ToString(CultureInfo.InvariantCulture)).Append('\n');
                }

                frame.Append("event: ").Append(e.Type).Append('\n');
                frame.Append("data: ").Append(JsonSerializer.Serialize(e, e.GetType(), ServerJson.Options)).Append("\n\n");
                await WriteAsync(response, writing, frame.ToString(), ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The client went away: it detaches, and the run goes on.
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The stream has begun, so a failure cannot be problem details: it is the last frame.
            var problem = exception is AgentException agent ? agent.Error : AgentErrorCatalogue.Create(AgentErrorCodes.Unexpected);
            var data = JsonSerializer.Serialize(new { code = problem.Code, retryable = problem.Retryable, detail = problem.Message }, ServerJson.Options);
            await WriteAsync(response, writing, "event: error\ndata: " + data + "\n\n", CancellationToken.None);
        }
        finally
        {
            await stop.CancelAsync();
            await keepAlive;
        }
    }

    private static async Task KeepAliveAsync(HttpContext http, ServerContext server, SemaphoreSlim writing, CancellationToken ct)
    {
        var time = http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
        using var timer = new PeriodicTimer(server.Options.KeepAliveInterval, time);
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                await WriteAsync(http.Response, writing, ": keep-alive\n\n", ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static async Task WriteAsync(HttpResponse response, SemaphoreSlim writing, string text, CancellationToken ct)
    {
        await writing.WaitAsync(ct);
        try
        {
            await response.WriteAsync(text, ct);
            await response.Body.FlushAsync(ct);
        }
        finally
        {
            writing.Release();
        }
    }

    private static List<ChatMessage> Input(JsonElement body)
    {
        if (!body.TryGetProperty("input", out var input))
        {
            throw ServerRequest.Invalid("'input' is required: a text, or a list of messages with a role and a text.");
        }

        if (input.ValueKind == JsonValueKind.String)
        {
            return [new ChatMessage(ChatRole.User, input.GetString())];
        }

        if (input.ValueKind != JsonValueKind.Array || input.GetArrayLength() == 0)
        {
            throw ServerRequest.Invalid("'input' must be a text or a non-empty list of messages.");
        }

        var messages = new List<ChatMessage>();
        foreach (var message in input.EnumerateArray())
        {
            var role = ServerRequest.String(message, "role") ?? "user";
            var text = ServerRequest.String(message, "text") ?? throw ServerRequest.Invalid("Each message of 'input' needs a 'text'.");

            // A caller speaks as the user, or replays what the assistant said; it never writes the agent's instructions.
            messages.Add(role switch
            {
                "user" => new ChatMessage(ChatRole.User, text),
                "assistant" => new ChatMessage(ChatRole.Assistant, text),
                _ => throw ServerRequest.Invalid("A message's 'role' is 'user' or 'assistant'."),
            });
        }

        return messages;
    }

    private static Dictionary<string, string> Metadata(JsonElement body)
    {
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!body.TryGetProperty("metadata", out var values) || values.ValueKind == JsonValueKind.Null)
        {
            return metadata;
        }

        if (values.ValueKind != JsonValueKind.Object)
        {
            throw ServerRequest.Invalid("'metadata' must be an object of strings.");
        }

        foreach (var value in values.EnumerateObject())
        {
            metadata[value.Name] = value.Value.ValueKind == JsonValueKind.String ? value.Value.GetString()! : throw ServerRequest.Invalid("'metadata' must be an object of strings.");
        }

        return metadata;
    }

    private static string? IdempotencyKey(HttpContext http, ServerContext server)
    {
        var key = http.Request.Headers["Idempotency-Key"].FirstOrDefault();
        return key switch
        {
            null => null,
            { Length: 0 } => throw ServerRequest.Invalid("Idempotency-Key is empty."),
            _ when key.Length > server.Options.MaxIdempotencyKeyLength => throw ServerRequest.Invalid($"Idempotency-Key is longer than {server.Options.MaxIdempotencyKeyLength} characters."),
            _ => key,
        };
    }

    internal static int Limit(string? limit) => limit is null ? 50
        : int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value is >= 1 and <= Page<RunRecord>.MaxSize ? value
        : throw ServerRequest.Invalid($"'limit' must be a whole number from 1 to {Page<RunRecord>.MaxSize}.");

    private static DateTimeOffset? Time(string? value, string name) => value is null ? null
        : DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time
        : throw ServerRequest.Invalid($"'{name}' must be a date and time.");

    internal static IResult NotFound(HttpContext http, string runId) => ServerProblems.From(http, AgentErrorCodes.RunNotFound, $"There is no run '{runId}'.");

    private static IResult StreamLimit(HttpContext http, ServerContext server) => ServerProblems.From(http, AgentErrorCodes.RequestStreamLimit,
        $"The caller holds {server.Options.MaxStreamsPerCaller} open event streams, as many as the server allows.");

    /// <summary>A result with the location of what it created.</summary>
    private sealed class Located(IResult inner, string location) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers.Location = location;
            return inner.ExecuteAsync(httpContext);
        }
    }
}

/// <summary>The body of a start (design 11, section 9).</summary>
/// <param name="Input">A text, or a list of messages, each with a <c>role</c> (<c>user</c> or <c>assistant</c>) and a <c>text</c>.</param>
/// <param name="Session">The session the run continues; a new one when absent.</param>
/// <param name="AgentVersion">The agent's version; the current one when absent.</param>
/// <param name="Metadata">The host's facts about the run, kept with it and never sent to the model.</param>
/// <param name="DryRun">Whether tools with side effects are not executed.</param>
internal sealed record StartRunBody(JsonElement Input, string? Session, string? AgentVersion, IReadOnlyDictionary<string, string>? Metadata, bool DryRun);

/// <summary>What a start answers with 202.</summary>
/// <param name="Run">The run.</param>
/// <param name="Session">The run's session.</param>
internal sealed record StartedRun(string Run, string Session);
