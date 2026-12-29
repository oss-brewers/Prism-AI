using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.AI;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Catalogue.Models;

/// <summary>The body of <c>POST /playground/completions</c>: one prompt for one model, or for up to four side by side.</summary>
public sealed record PlaygroundBody
{
    /// <summary>One target: <c>connection/model</c>, <c>route:&lt;name&gt;</c> or <c>default:&lt;kind&gt;</c>.</summary>
    public string? Model { get; init; }

    /// <summary>Up to four targets, each answering on its own channel of the one stream, in this order.</summary>
    public IReadOnlyList<string>? Targets { get; init; }

    /// <summary>The conversation; or <see cref="Prompt"/> for one message of the user.</summary>
    public IReadOnlyList<PlaygroundMessage>? Messages { get; init; }

    /// <summary>One message of the user.</summary>
    public string? Prompt { get; init; }

    /// <summary>Instructions, sent as a system message first.</summary>
    public string? Instructions { get; init; }

    /// <summary>The parameters of every call.</summary>
    public PlaygroundSettings? Settings { get; init; }
}

/// <summary>A message of the conversation.</summary>
/// <param name="Role"><c>user</c>, <c>assistant</c> or <c>system</c>.</param>
/// <param name="Content">Its text.</param>
public sealed record PlaygroundMessage(string Role, string Content);

/// <summary>The parameters of the playground's calls.</summary>
public sealed record PlaygroundSettings
{
    /// <summary>Temperature.</summary>
    public float? Temperature { get; init; }

    /// <summary>The output limit.</summary>
    public int? MaxOutputTokens { get; init; }
}

/// <summary>The playground (T8.1; STU-CAT-2): one prompt sent to up to four targets at once through the model plane with the feature
/// <c>studio.playground</c>, each answer streamed as its own channel of one stream of server-sent events (<c>run.started</c>,
/// <c>content.delta</c>, <c>message.completed</c>, <c>usage</c>, then <c>run.completed</c> or <c>run.failed</c>, each with its <c>channel</c>),
/// with its tokens, its cost or null when the price is unknown (never zero), and its time. One target failing leaves the others running. A
/// builder uses it; nothing is saved, and Prism Gateway's ledger records each call under the feature.</summary>
public sealed class PlaygroundService(IEnumerable<IModelPlane> models, IWorkspaceContext workspace, TimeProvider time)
{
    /// <summary>The feature the playground's calls are recorded under in the gateway's ledger.</summary>
    public const string Feature = "studio.playground";

    /// <summary>The most targets of one request.</summary>
    public const int MaxTargets = 4;

    /// <summary>The longest conversation, in characters.</summary>
    public const int MaxCharacters = 100_000;

    // The key under which Prism Gateway attaches a call's usage, cost and answering model to an update (GW-API-9). Studio reads it as JSON
    // so that the module does not reference the component.
    private const string GatewayUsageKey = "prism.gateway.usage";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>Checks a request before its stream opens: the caller, the targets (one that does not parse is <c>studio.model.bad_target</c>)
    /// and the conversation.</summary>
    public async Task<Result<PlaygroundRequest>> PrepareAsync(PlaygroundBody? body, CancellationToken ct)
    {
        if (workspace.Principal is null || workspace.IsKey || workspace.IsEmbed || !workspace.Holds(Permission.Create))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only a builder, an administrator or the owner uses the playground.");
        }

        if (models.FirstOrDefault() is not { } plane)
        {
            return StudioErrors.Create(StudioErrors.PlaneUnsupported, "This host has no model plane: the playground cannot run here.");
        }

        var targets = body?.Targets is { Count: > 0 } many ? many : body?.Model is { Length: > 0 } one ? [one] : [];
        if (targets.Count is 0 or > MaxTargets || targets.Any(string.IsNullOrWhiteSpace))
        {
            return Invalid("targets", $"Choose 1 to {MaxTargets} models.");
        }

        var messages = new List<ChatMessage>();
        if (body!.Instructions is { Length: > 0 } instructions)
        {
            messages.Add(new ChatMessage(ChatRole.System, instructions));
        }

        foreach (var message in body.Messages ?? [])
        {
            if (message?.Role?.ToLowerInvariant() is not ("user" or "assistant" or "system") || message.Content is null)
            {
                return Invalid("messages", "A message has the role user, assistant or system, and a text.");
            }

            messages.Add(new ChatMessage(new ChatRole(message.Role.ToLowerInvariant()), message.Content));
        }

        if (body.Prompt is { Length: > 0 } prompt)
        {
            messages.Add(new ChatMessage(ChatRole.User, prompt));
        }

        if (!messages.Any(m => m.Role == ChatRole.User && m.Text.Length > 0))
        {
            return Invalid("prompt", "Write a prompt.");
        }

        if (messages.Sum(m => m.Text.Length) > MaxCharacters)
        {
            return Invalid("messages", $"The conversation has at most {MaxCharacters:N0} characters.");
        }

        var by = workspace.RequirePrincipal();
        foreach (var target in targets)
        {
            try
            {
                await plane.ResolveAsync(by, target, ct);
            }
            catch (PlaneException exception) when (exception.Error.Code == StudioErrors.ModelBadTarget)
            {
                return exception.Error with { Fields = [new FieldError("targets", StudioErrors.ModelBadTarget, exception.Error.Message)] };
            }
            catch (PlaneException)
            {
                // Anything else (a route that names nothing, a gateway that does not answer) is that channel's failure, in the stream.
            }
        }

        var options = new ChatOptions { Temperature = body.Settings?.Temperature, MaxOutputTokens = body.Settings?.MaxOutputTokens };
        return new PlaygroundRequest(plane, by, targets, messages, options);
    }

    /// <summary>Streams every target's answer, each on its channel, until the last has ended.</summary>
    public async Task StreamAsync(HttpResponse response, PlaygroundRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(request);
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache, no-transform";
        response.Headers["X-Accel-Buffering"] = "no";
        response.HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        var events = Channel.CreateUnbounded<(string Type, object Data)>(new UnboundedChannelOptions { SingleReader = true });
        var finished = FinishAsync([.. request.Targets.Select((target, index) => RunAsync(request, index, target, events.Writer, ct))], events.Writer);
        await foreach (var (type, data) in events.Reader.ReadAllAsync(ct))
        {
            await response.WriteAsync($"event: {type}\ndata: {JsonSerializer.Serialize(data, Web)}\n\n", ct);
            await response.Body.FlushAsync(ct);
        }

        await finished;
    }

    private static async Task FinishAsync(IReadOnlyList<Task> channels, ChannelWriter<(string, object)> events)
    {
        try
        {
            await Task.WhenAll(channels);
        }
        finally
        {
            events.TryComplete();
        }
    }

    // One target: its own call, whose failure ends its channel alone.
    private async Task RunAsync(PlaygroundRequest request, int channel, string target, ChannelWriter<(string, object)> events, CancellationToken ct)
    {
        await Task.Yield();
        var run = "pg_" + Guid.CreateVersion7(time.GetUtcNow()).ToString("N");
        var message = run + "_m";
        var began = time.GetTimestamp();
        await events.WriteAsync(("run.started", new { runId = run, channel, target }), ct);
        try
        {
            var tags = new ModelTags { UserId = request.By.Subject, ResourceId = target, Extra = new Dictionary<string, string> { ["channel"] = channel.ToString(System.Globalization.CultureInfo.InvariantCulture) } };
            var client = await request.Plane.GetChatClientAsync(request.By, target, Feature, tags, ct);
            var text = new System.Text.StringBuilder();
            long input = 0, output = 0;
            GatewayUsage? reported = null;
            await foreach (var update in client.GetStreamingResponseAsync(request.Messages, request.Options, ct))
            {
                if (update.Text is { Length: > 0 } delta)
                {
                    text.Append(delta);
                    await events.WriteAsync(("content.delta", new { text = delta, messageId = message, channel }), ct);
                }

                foreach (var usage in update.Contents.OfType<UsageContent>())
                {
                    input += usage.Details.InputTokenCount ?? 0;
                    output += usage.Details.OutputTokenCount ?? 0;
                }

                reported = GatewayUsage.From(update.AdditionalProperties) ?? reported;
            }

            await events.WriteAsync(("message.completed", new { messageId = message, text = text.ToString(), channel }), ct);
            var model = reported?.Model ?? (target.Contains('/', StringComparison.Ordinal) && !target.Contains(':', StringComparison.Ordinal) ? target : null);
            var inputTokens = reported?.InputTokens ?? input;
            var outputTokens = reported?.OutputTokens ?? output;

            // The cost is the gateway's when it says it; otherwise the plane's estimate for the model that answered; null when the price is unknown.
            var cost = reported is not null ? reported.Cost : model is null ? null : await request.Plane.EstimateCostAsync(request.By, model, inputTokens, outputTokens, ct);
            var currency = reported?.Currency ?? (cost is null || model is null ? null : (await request.Plane.DescribeAsync(request.By, model, ct))?.Price?.Currency);
            await events.WriteAsync(("usage", new { inputTokens, outputTokens, cost, currency, model, channel, byModel = Array.Empty<object>() }), ct);
            await events.WriteAsync(("run.completed", new { runId = run, status = "completed", durationMs = Elapsed(began), channel }), ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The caller went away: nothing is left to tell.
        }
        catch (Exception exception)
        {
            var (code, text, retryable) = Describe(exception);
            await events.WriteAsync(("run.failed", new { runId = run, code, message = text, retryable, durationMs = Elapsed(began), channel }), CancellationToken.None);
        }
    }

    private long Elapsed(long began) => (long)time.GetElapsedTime(began).TotalMilliseconds;

    // A plane's error as it is; a component's exception by the code and retryable flag it carries (Prism Gateway's ModelException), read without
    // referencing the component; anything else without its message, which may carry what a person should not read.
    private static (string Code, string Message, bool Retryable) Describe(Exception exception)
    {
        if (exception is PlaneException plane)
        {
            return (plane.Error.Code, plane.Error.Message, plane.Error.Retryable);
        }

        var type = exception.GetType();
        if (type.GetProperty("Code")?.GetValue(exception) is string { Length: > 0 } code)
        {
            return (code, exception.Message, type.GetProperty("Retryable")?.GetValue(exception) is true);
        }

        return ("studio.playground.failed", "The model did not answer.", false);
    }

    private static Error Invalid(string field, string message) => new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };

    // What Prism Gateway attached to an update: the answering model, the tokens and the cost, null when the model has no price.
    private sealed record GatewayUsage(string? Model, long InputTokens, long OutputTokens, decimal? Cost, string? Currency)
    {
        public static GatewayUsage? From(AdditionalPropertiesDictionary? properties)
        {
            if (properties is null || !properties.TryGetValue(GatewayUsageKey, out var value) || value is null)
            {
                return null;
            }

            var json = value as JsonElement? ?? JsonSerializer.SerializeToElement(value, value.GetType(), Web);
            return new GatewayUsage(
                json.TryGetProperty("model", out var model) ? ModelOf(model) : null,
                json.TryGetProperty("inputTokens", out var input) && input.TryGetInt64(out var i) ? i : 0,
                json.TryGetProperty("outputTokens", out var output) && output.TryGetInt64(out var o) ? o : 0,
                json.TryGetProperty("cost", out var cost) && cost.ValueKind == JsonValueKind.Number ? cost.GetDecimal() : null,
                json.TryGetProperty("currency", out var currency) && currency.ValueKind == JsonValueKind.String ? currency.GetString() : null);
        }

        // A model reference is written as text, or as its connection and model.
        private static string? ModelOf(JsonElement model) => model.ValueKind switch
        {
            JsonValueKind.String => model.GetString(),
            JsonValueKind.Object when model.TryGetProperty("connection", out var c) && model.TryGetProperty("model", out var m) => $"{c.GetString()}/{m.GetString()}",
            _ => null,
        };
    }
}

/// <summary>A checked request of the playground.</summary>
public sealed record PlaygroundRequest(IModelPlane Plane, Principal By, IReadOnlyList<string> Targets, IReadOnlyList<ChatMessage> Messages, ChatOptions Options);
