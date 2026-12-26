using PrismRag.Abstractions.Access;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.HttpResults;
using PrismRag.Agents.Contracts;
using PrismRag.Conversations.Contracts;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Models.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Api.OpenAICompat;

/// <summary>
/// The OpenAI-compatible API (FR-API-010, ADR-017) at <c>/openai/v1</c>: chat completions whose <c>model</c> names an
/// assistant as <c>assistant/{id}</c>, a published agent as <c>agent/{id}</c>, or a model of the workspace as
/// <c>model@instance@provider</c>; embeddings; the list of the models the caller may use; and, when it is enabled, the
/// Responses-style endpoint for published agents (<see cref="ResponsesEndpoint"/>). The official OpenAI clients
/// work against it unchanged; what the platform adds is carried in extension fields (product document 05, section 5).
/// </summary>
internal static class OpenAICompatEndpoints
{
    /// <summary>The base path.</summary>
    public const string BasePath = "/openai/v1";

    /// <summary>The prefix of a model that names an assistant.</summary>
    public const string AssistantPrefix = "assistant/";

    /// <summary>Maps the routes, which need the scope <c>chat:use</c> and answer every error in the OpenAI error shape.</summary>
    public static IEndpointRouteBuilder MapOpenAICompat(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        // The routes follow the OpenAI API, which OpenAI describes; they are left out of the platform's own description.
        var group = endpoints.MapGroup(BasePath).ExcludeFromDescription().Protected();

        // Outermost, so that the permission filter's refusals are written in the OpenAI shape too.
        group.AddEndpointFilter<RouteGroupBuilder, OpenAIErrorFilter>();
        group.MapPost("/chat/completions", ChatCompletionsEndpoint.HandleAsync).WithName("OpenAIChatCompletions").RequirePermission(Permission.Read, "chat:use");
        group.MapGet("/models", ModelsEndpoint.HandleAsync).WithName("OpenAIListModels").RequirePermission(Permission.Read, "chat:use");
        group.MapPost("/embeddings", EmbeddingsEndpoint.HandleAsync).WithName("OpenAIEmbeddings").RequirePermission(Permission.Read, "chat:use");

        // The Responses-style endpoint for agents (FR-API-011, WP-10.6), when the deployment enables it.
        if (ResponsesSettings.Of(endpoints.ServiceProvider.GetRequiredService<IConfiguration>()).Enabled)
        {
            group.MapPost("/responses", ResponsesEndpoint.HandleAsync).WithName("OpenAIResponses").RequirePermission(Permission.Read, "chat:use");
        }

        return endpoints;
    }
}

/// <summary>Errors in the OpenAI error object shape, <c>{ "error": { message, type, param, code } }</c>, with the HTTP status kept.</summary>
internal static class OpenAIErrorWriter
{
    /// <summary>The OpenAI error for a status and a message.</summary>
    public static IResult Write(int status, string message, string? code = null, string? param = null) =>
        Results.Json(
            new JsonObject
            {
                ["error"] = new JsonObject
                {
                    ["message"] = message,
                    ["type"] = TypeOf(status),
                    ["param"] = param,
                    ["code"] = code,
                },
            },
            statusCode: status);

    /// <summary>The OpenAI error of a platform error.</summary>
    public static IResult Write(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);
        var problem = ProblemMapping.ToProblemDetails(error);
        var param = error is ValidationError invalid ? invalid.Errors.Keys.FirstOrDefault() : null;
        return Write(problem.Status ?? StatusCodes.Status500InternalServerError, error.Message, error.Code, param);
    }

    private static string TypeOf(int status) => status switch
    {
        StatusCodes.Status401Unauthorized => "authentication_error",
        StatusCodes.Status403Forbidden => "permission_error",
        StatusCodes.Status404NotFound => "not_found_error",
        StatusCodes.Status429TooManyRequests => "rate_limit_error",
        >= 500 => "api_error",
        _ => "invalid_request_error",
    };
}

/// <summary>Rewrites a problem document a filter or a handler answered with as the OpenAI error.</summary>
internal sealed class OpenAIErrorFilter : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var result = await next(context).ConfigureAwait(false);
        if (result is not ProblemHttpResult problem)
        {
            return result;
        }

        var details = problem.ProblemDetails;
        var code = details.Extensions.TryGetValue(ProblemMapping.CodeExtension, out var value) ? value?.ToString() : null;
        return OpenAIErrorWriter.Write(problem.StatusCode, details.Detail ?? details.Title ?? "The request failed.", code);
    }
}

/// <summary>
/// The extension fields of a chat completion request (product document 05, section 5): what the platform adds to the
/// OpenAI request. A field that is neither OpenAI's nor one of these is refused with the list of these.
/// </summary>
internal static class OpenAIExtensions
{
    /// <summary>Continue a stored conversation instead of sending the history.</summary>
    public const string ConversationId = "conversation_id";

    /// <summary><c>true</c> to return the citations.</summary>
    public const string Reference = "reference";

    /// <summary>Document metadata on the citations; accepted, applied from Phase 5.</summary>
    public const string ReferenceMetadata = "reference_metadata";

    /// <summary>A metadata filter of the retrieval; accepted, applied from Phase 5.</summary>
    public const string MetadataCondition = "metadata_condition";

    /// <summary><c>naive</c>, or <c>agentic</c> from Phase 5.</summary>
    public const string Mode = "mode";

    /// <summary>An effort level of agentic mode; accepted, applied from Phase 5.</summary>
    public const string Effort = "effort";

    /// <summary>The values of the assistant's prompt variables.</summary>
    public const string Variables = "variables";

    /// <summary>In a response from an agent: the run that answered.</summary>
    public const string RunId = "run_id";

    /// <summary>In a response from an agent whose run waits for a person: the run and the request it waits on.</summary>
    public const string PendingRequest = "pending_request";

    /// <summary>The extension fields of a request, in the order they are listed.</summary>
    public static IReadOnlyList<string> Names { get; } = [ConversationId, Reference, ReferenceMetadata, MetadataCondition, Mode, Effort, Variables];

    /// <summary>The fields of the OpenAI request itself, which are accepted whether or not they mean anything to an assistant.</summary>
    public static IReadOnlySet<string> OpenAIFields { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "model", "messages", "stream", "stream_options", "temperature", "top_p", "max_tokens", "max_completion_tokens",
        "presence_penalty", "frequency_penalty", "n", "stop", "user", "seed", "tools", "tool_choice", "response_format",
        "logprobs", "top_logprobs", "logit_bias", "metadata", "store", "parallel_tool_calls", "service_tier", "modalities",
        "reasoning_effort", "prediction", "audio", "web_search_options", "functions", "function_call", "prompt_cache_key",
        "safety_identifier", "verbosity",
    };
}

/// <summary>What a request's <c>model</c> names.</summary>
internal enum ModelTargetKind
{
    /// <summary><c>assistant/{id}</c>.</summary>
    Assistant,

    /// <summary><c>agent/{id}</c>, a published agent.</summary>
    Agent,

    /// <summary><c>model@instance@provider</c>, a model of the workspace called directly.</summary>
    Model,
}

/// <summary>The target a request's <c>model</c> names, as the caller wrote it.</summary>
internal sealed record ModelTarget(ModelTargetKind Kind, string Name)
{
    public AssistantId Assistant { get; init; }

    public AgentId Agent { get; init; }

    public ModelRef Model { get; init; }
}

/// <summary>Reads a request's <c>model</c>: <c>assistant/{id}</c>, <c>agent/{id}</c>, or a configured <c>model@instance@provider</c>.</summary>
internal static class ModelTargetResolver
{
    /// <summary>The prefix of a model that names an agent.</summary>
    public const string AgentPrefix = "agent/";

    /// <summary>The target, or null when the text names none.</summary>
    public static ModelTarget? Resolve(string? model)
    {
        if (string.IsNullOrEmpty(model))
        {
            return null;
        }

        if (model.StartsWith(OpenAICompatEndpoints.AssistantPrefix, StringComparison.Ordinal))
        {
            return AssistantId.TryParse(model[OpenAICompatEndpoints.AssistantPrefix.Length..], out var assistant) ? new ModelTarget(ModelTargetKind.Assistant, model) { Assistant = assistant } : null;
        }

        if (model.StartsWith(AgentPrefix, StringComparison.Ordinal))
        {
            return AgentId.TryParse(model[AgentPrefix.Length..], out var agent) ? new ModelTarget(ModelTargetKind.Agent, model) { Agent = agent } : null;
        }

        return ModelRef.TryParse(model, out var reference) ? new ModelTarget(ModelTargetKind.Model, model) { Model = reference } : null;
    }
}

/// <summary>Reading the fields of an OpenAI request.</summary>
internal static class OpenAIJson
{
    /// <summary>A text field, or null.</summary>
    public static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Whether a field is <c>true</c>.</summary>
    public static bool Flag(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>A number field, or null.</summary>
    public static double? Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    /// <summary>A whole-number field, or null.</summary>
    public static int? Integer(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;

    /// <summary>An array field, or null.</summary>
    public static JsonElement? Array(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value : null;

    /// <summary>The items of an array, or none when it is not one.</summary>
    public static IEnumerable<JsonElement> Items(JsonElement? array) =>
        array is { ValueKind: JsonValueKind.Array } items ? items.EnumerateArray() : [];

    /// <summary>A message's text content, as a string or as an array of text parts.</summary>
    public static string? Content(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("content", out var content))
        {
            return null;
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            return content.GetString();
        }

        if (content.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var parts = content.EnumerateArray().Where(part => Text(part, "type") == "text").Select(part => Text(part, "text")).OfType<string>().ToList();
        return parts.Count > 0 ? string.Concat(parts) : null;
    }

    /// <summary>The last of the messages, when it is the user's, as text.</summary>
    public static string? LastUserText(JsonElement body)
    {
        var messages = Array(body, "messages");
        if (messages is not { } list || list.GetArrayLength() == 0)
        {
            return null;
        }

        var last = list[list.GetArrayLength() - 1];
        return Text(last, "role") == "user" ? Content(last) : null;
    }
}

/// <summary>A chat completion request, read and checked.</summary>
internal sealed record OpenAIChatRequest(string Model, AssistantId Assistant, CompletionRequest Completion, bool Stream, bool IncludeUsage, bool Reference)
{
    /// <summary>Reads a request, or the OpenAI error that refuses it.</summary>
    public static (OpenAIChatRequest? Request, IResult? Error) Read(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            return (null, OpenAIErrorWriter.Write(StatusCodes.Status400BadRequest, "The body is a JSON object."));
        }

        if (Unknown(body) is { } unknown)
        {
            return (null, unknown);
        }

        var model = OpenAIJson.Text(body, "model") ?? string.Empty;
        if (!model.StartsWith(OpenAICompatEndpoints.AssistantPrefix, StringComparison.Ordinal)
            || !AssistantId.TryParse(model[OpenAICompatEndpoints.AssistantPrefix.Length..], out var assistant))
        {
            return (null, ModelNotFound(model));
        }

        if (OpenAIJson.Integer(body, "n") is > 1)
        {
            return (null, Invalid("An assistant gives one choice; n is 1.", "n"));
        }

        if (body.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Array && tools.GetArrayLength() > 0)
        {
            return (null, Invalid("An assistant takes no tools; tools are for raw models.", "tools"));
        }

        if (!body.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array || messages.GetArrayLength() == 0)
        {
            return (null, Invalid("Give the messages, the last of them the user's question.", "messages"));
        }

        var history = new List<CompletionHistoryMessage>();
        foreach (var message in messages.EnumerateArray())
        {
            var role = OpenAIJson.Text(message, "role");
            var content = OpenAIJson.Content(message);
            switch (role)
            {
                case "system" or "developer":
                    // The assistant has its own system prompt; a client's is not sent to it.
                    continue;
                case "user" or "assistant" when content is not null:
                    history.Add(new CompletionHistoryMessage(role, content));
                    break;
                default:
                    return (null, Invalid("A message is a system, user or assistant message with text content.", "messages"));
            }
        }

        if (history.Count == 0 || history[^1].Role != "user")
        {
            return (null, Invalid("The last message is the user's question.", "messages"));
        }

        var conversationText = OpenAIJson.Text(body, OpenAIExtensions.ConversationId);
        ConversationId? conversation = null;
        if (conversationText is not null)
        {
            if (!ConversationId.TryParse(conversationText, out var parsed))
            {
                return (null, OpenAIErrorWriter.Write(StatusCodes.Status404NotFound, $"There is no conversation {conversationText}.", ConversationsErrors.ConversationNotFound, OpenAIExtensions.ConversationId));
            }

            conversation = parsed;
        }

        Dictionary<string, string>? variables = null;
        if (body.TryGetProperty(OpenAIExtensions.Variables, out var given) && given.ValueKind != JsonValueKind.Null)
        {
            if (given.ValueKind != JsonValueKind.Object || given.EnumerateObject().Any(variable => variable.Value.ValueKind != JsonValueKind.String))
            {
                return (null, Invalid("The variables are an object of text values.", OpenAIExtensions.Variables));
            }

            variables = given.EnumerateObject().ToDictionary(variable => variable.Name, variable => variable.Value.GetString()!, StringComparer.Ordinal);
        }

        var completion = new CompletionRequest(history[^1].Content)
        {
            Conversation = conversation,

            // A stored conversation brings its own history; otherwise the client's is used and nothing is stored.
            History = conversation is null ? history[..^1] : null,
            Store = conversation is not null,
            Variables = variables,
            Mode = OpenAIJson.Text(body, OpenAIExtensions.Mode),
            Stream = OpenAIJson.Flag(body, "stream"),
            Generation = new GenerationOverrides(OpenAIJson.Number(body, "temperature"), OpenAIJson.Number(body, "top_p"), OpenAIJson.Number(body, "presence_penalty"), OpenAIJson.Number(body, "frequency_penalty"), OpenAIJson.Integer(body, "max_completion_tokens") ?? OpenAIJson.Integer(body, "max_tokens")),
        };
        var includeUsage = body.TryGetProperty("stream_options", out var streamOptions) && streamOptions.ValueKind == JsonValueKind.Object && OpenAIJson.Flag(streamOptions, "include_usage");
        return (new OpenAIChatRequest(model, assistant, completion, completion.Stream, includeUsage, OpenAIJson.Flag(body, OpenAIExtensions.Reference)), null);
    }

    /// <summary>The error of a field that is neither OpenAI's nor an extension, or null when there is none.</summary>
    public static IResult? Unknown(JsonElement body)
    {
        var unknown = body.EnumerateObject().Select(property => property.Name).Where(name => !OpenAIExtensions.OpenAIFields.Contains(name) && !OpenAIExtensions.Names.Contains(name)).ToList();
        return unknown.Count > 0
            ? OpenAIErrorWriter.Write(StatusCodes.Status400BadRequest, $"Unknown field {string.Join(", ", unknown)}. The extension fields are {string.Join(", ", OpenAIExtensions.Names)}.", "unknown_field", unknown[0])
            : null;
    }

    /// <summary>The error of a model that is no assistant, agent or model the caller has.</summary>
    public static IResult ModelNotFound(string model) =>
        OpenAIErrorWriter.Write(StatusCodes.Status404NotFound, $"The model '{model}' does not exist or you do not have access to it. A model is assistant/{{id}}, agent/{{id}} or model@instance@provider; GET /openai/v1/models lists yours.", "model_not_found", "model");

    /// <summary>The error of a request that is not right, naming the field.</summary>
    public static IResult Invalid(string message, string param) => OpenAIErrorWriter.Write(StatusCodes.Status400BadRequest, message, CompletionErrors.Invalid, param);
}

/// <summary>
/// <c>POST /openai/v1/chat/completions</c>: the question to an assistant, answered as an OpenAI chat completion, or
/// streamed as its chunks. The answer carries its citations inline as <c>[n]</c>, and, with <c>reference: true</c>, the
/// spans and sources of product document 05, section 4.1.
/// </summary>
internal static class ChatCompletionsEndpoint
{
    public static async Task<IResult> HandleAsync(HttpContext context, IAssistantCompletionService completions, ICitationService citations, IAgentCompletions agents, IPlatformModelResolver models, IWorkspaceContext workspace, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (await ReadBodyAsync(context.Request, cancellationToken).ConfigureAwait(false) is not { } body)
        {
            return OpenAIErrorWriter.Write(StatusCodes.Status400BadRequest, "The body is not JSON.");
        }

        if (body.ValueKind == JsonValueKind.Object && OpenAIChatRequest.Unknown(body) is { } unknown)
        {
            return unknown;
        }

        var target = ModelTargetResolver.Resolve(OpenAIJson.Text(body, "model"));
        switch (target?.Kind)
        {
            case ModelTargetKind.Agent:
                return await AgentCompletionAdapter.HandleAsync(context, body, target, agents, timeProvider, cancellationToken).ConfigureAwait(false);
            case ModelTargetKind.Model:
                return await RawModelCompletionAdapter.HandleAsync(context, body, target, models, timeProvider, cancellationToken).ConfigureAwait(false);
        }

        var (request, error) = OpenAIChatRequest.Read(body);
        if (request is null)
        {
            return error!;
        }

        var started = await completions.StartAsync(workspace.Current.GetValueOrDefault(), request.Assistant, request.Completion, cancellationToken).ConfigureAwait(false);
        if (started.IsFailure)
        {
            return started.Error.Code == ConversationsErrors.AssistantNotFound ? OpenAIChatRequest.ModelNotFound(request.Model) : OpenAIErrorWriter.Write(started.Error);
        }

        var stream = started.Value;
        var created = timeProvider.GetUtcNow().ToUnixTimeSeconds();
        var writer = new ChatCompletionChunkWriter(request, stream, citations, created);
        if (!request.Stream)
        {
            var finished = await stream.Finished.WaitAsync(cancellationToken).ConfigureAwait(false);
            return finished.IsFailure ? OpenAIErrorWriter.Write(finished.Error) : Results.Json(writer.Completion(finished.Value));
        }

        await writer.WriteAsync(context.Response, cancellationToken).ConfigureAwait(false);
        return Results.Empty;
    }

    /// <summary>The body as JSON, or null when it is not JSON.</summary>
    public static async Task<JsonElement?> ReadBodyAsync(HttpRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            using var document = await JsonDocument.ParseAsync(request.Body, cancellationToken: cancellationToken).ConfigureAwait(false);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// Completion events as OpenAI chat completion chunks: a first chunk with the role, <c>delta.content</c> and
/// <c>delta.reasoning_content</c> as the model writes, a last chunk with the finish reason (and <c>reference</c> when it
/// was asked for), a usage chunk when <c>stream_options.include_usage</c> asked for it, and <c>[DONE]</c>.
/// </summary>
internal sealed class ChatCompletionChunkWriter(OpenAIChatRequest request, ICompletionStream stream, ICitationService citations, long created)
{
    private string Id => "chatcmpl-" + stream.Message.ToString("N", CultureInfo.InvariantCulture);

    /// <summary>The whole answer as a chat completion.</summary>
    public JsonObject Completion(CompletionResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var answer = response.Answer;
        var message = new JsonObject { ["role"] = "assistant", ["content"] = Inline(answer) };
        if (answer.Reasoning is { } reasoning)
        {
            message["reasoning_content"] = reasoning;
        }

        var completion = new JsonObject
        {
            ["id"] = Id,
            ["object"] = "chat.completion",
            ["created"] = created,
            ["model"] = request.Model,
            ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["message"] = message, ["finish_reason"] = FinishReason(answer.FinishReason) }),
            ["usage"] = Usage(answer.Usage?.InputTokens ?? 0, answer.Usage?.OutputTokens ?? 0),
            [OpenAIExtensions.ConversationId] = request.Completion.Store ? response.Conversation.Id.ToString() : null,
        };
        if (request.Reference)
        {
            completion[OpenAIExtensions.Reference] = Reference(answer);
        }

        return completion;
    }

    /// <summary>Streams the chunks of the answer.</summary>
    public async Task WriteAsync(HttpResponse response, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(response);
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no";
        await WriteAsync(response, Chunk(new JsonObject { ["role"] = "assistant", ["content"] = string.Empty }, null), cancellationToken).ConfigureAwait(false);
        var markers = new MarkerRewriter();
        try
        {
            await foreach (var item in stream.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                switch (item.Name)
                {
                    case CompletionEvents.ContentDelta when markers.Push(item.Data.Text ?? string.Empty) is { Length: > 0 } text:
                        await WriteAsync(response, Chunk(new JsonObject { ["content"] = text }, null), cancellationToken).ConfigureAwait(false);
                        break;
                    case CompletionEvents.ReasoningDelta when item.Data.Text is { Length: > 0 } reasoning:
                        await WriteAsync(response, Chunk(new JsonObject { ["reasoning_content"] = reasoning }, null), cancellationToken).ConfigureAwait(false);
                        break;
                    case CompletionEvents.Completed when item.Data.Answer is { } answer:
                        if (markers.Flush() is { Length: > 0 } rest)
                        {
                            await WriteAsync(response, Chunk(new JsonObject { ["content"] = rest }, null), cancellationToken).ConfigureAwait(false);
                        }

                        var last = Chunk(new JsonObject(), FinishReason(item.Data.FinishReason));
                        last[OpenAIExtensions.ConversationId] = request.Completion.Store ? stream.Conversation.ToString() : null;
                        if (request.Reference)
                        {
                            last[OpenAIExtensions.Reference] = Reference(answer);
                        }

                        await WriteAsync(response, last, cancellationToken).ConfigureAwait(false);
                        if (request.IncludeUsage)
                        {
                            var usage = Chunk(null, null);
                            usage["usage"] = Usage(answer.Usage?.InputTokens ?? 0, answer.Usage?.OutputTokens ?? 0);
                            await WriteAsync(response, usage, cancellationToken).ConfigureAwait(false);
                        }

                        break;
                    case CompletionEvents.Error:
                        await WriteAsync(response, new JsonObject { ["error"] = new JsonObject { ["message"] = item.Data.Detail, ["type"] = "api_error", ["param"] = null, ["code"] = item.Data.Code } }, cancellationToken).ConfigureAwait(false);
                        break;
                }
            }

            await response.WriteAsync("data: [DONE]\n\n", cancellationToken).ConfigureAwait(false);
            await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The client left; the answer is cancelled after the grace period unless it reconnects.
        }
    }

    private static string FinishReason(string? reason) => reason is "length" or "content_filter" or "tool_calls" ? reason : "stop";

    private static JsonObject Usage(long input, long output) => new() { ["prompt_tokens"] = input, ["completion_tokens"] = output, ["total_tokens"] = input + output };

    private static async Task WriteAsync(HttpResponse response, JsonObject chunk, CancellationToken cancellationToken)
    {
        await response.WriteAsync("data: " + chunk.ToJsonString() + "\n\n", cancellationToken).ConfigureAwait(false);
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static JsonObject Reference(MessageDto answer) => new()
    {
        ["citations"] = JsonSerializer.SerializeToNode(answer.Citations, JsonSerializerOptions.Web),
        ["sources"] = JsonSerializer.SerializeToNode(answer.References, JsonSerializerOptions.Web),
    };

    private string Inline(MessageDto answer) => citations.RenderInline(new CitedAnswer(answer.Content, answer.Citations, answer.References));

    private JsonObject Chunk(JsonObject? delta, string? finishReason) => new()
    {
        ["id"] = Id,
        ["object"] = "chat.completion.chunk",
        ["created"] = created,
        ["model"] = request.Model,
        ["choices"] = delta is null ? new JsonArray() : new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta, ["finish_reason"] = finishReason }),
    };
}

/// <summary>
/// Rewrites the model's <c>[ID:n]</c> markers as <c>[n]</c> while the answer streams, holding back the end of a chunk
/// that may be the start of a marker until the next chunk shows what it is.
/// </summary>
internal sealed partial class MarkerRewriter
{
    private readonly StringBuilder _pending = new();

    /// <summary>The text of a chunk that can be written now.</summary>
    public string Push(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        _pending.Append(text);
        var all = _pending.ToString();
        var partial = PartialMarker().Match(all);
        var ready = partial.Success ? all[..partial.Index] : all;
        _pending.Clear();
        if (partial.Success)
        {
            _pending.Append(all[partial.Index..]);
        }

        return Marker().Replace(ready, "[$1]");
    }

    /// <summary>What is held back, at the end of the answer.</summary>
    public string Flush()
    {
        var rest = Marker().Replace(_pending.ToString(), "[$1]");
        _pending.Clear();
        return rest;
    }

    [GeneratedRegex(@"\[ID:(\d+)\]", RegexOptions.CultureInvariant)]
    private static partial Regex Marker();

    [GeneratedRegex(@"\[(?:I(?:D(?::\d*)?)?)?$", RegexOptions.CultureInvariant)]
    private static partial Regex PartialMarker();
}

/// <summary>
/// <c>GET /openai/v1/models</c>: the assistants the caller may chat with, as <c>assistant/{id}</c>; the published agents
/// they may run, as <c>agent/{id}</c>; and the workspace's chat and embedding models, as <c>model@instance@provider</c>.
/// </summary>
internal static class ModelsEndpoint
{
    public static async Task<IResult> HandleAsync(IAssistantCompletionService completions, IAgentCompletions agents, IModelDirectory directory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(completions);
        ArgumentNullException.ThrowIfNull(agents);
        ArgumentNullException.ThrowIfNull(directory);
        var assistants = await completions.ListAssistantsAsync(cancellationToken).ConfigureAwait(false);
        var runnable = await agents.ListAsync(cancellationToken).ConfigureAwait(false);
        var usable = await directory.UsableAsync(null, cancellationToken).ConfigureAwait(false);
        var data = new JsonArray(
        [
            .. assistants.Select(assistant => (JsonNode)Model(OpenAICompatEndpoints.AssistantPrefix + assistant.Id, assistant.CreatedAt, "prismrag", assistant.Name)),
            .. runnable.Select(agent => (JsonNode)Model(ModelTargetResolver.AgentPrefix + agent.Id, agent.CreatedAt, "prismrag", agent.Name)),
            .. usable.Where(model => model.Capabilities.Contains("chat") || model.Capabilities.Contains("embedding"))
                .Select(model => (JsonNode)Model(model.Reference, DateTimeOffset.UnixEpoch, model.ProviderId, model.Name)),
        ]);
        return Results.Json(new JsonObject { ["object"] = "list", ["data"] = data });
    }

    private static JsonObject Model(string id, DateTimeOffset created, string owner, string name) => new()
    {
        ["id"] = id,
        ["object"] = "model",
        ["created"] = created.ToUnixTimeSeconds(),
        ["owned_by"] = owner,
        ["name"] = name,
    };
}
