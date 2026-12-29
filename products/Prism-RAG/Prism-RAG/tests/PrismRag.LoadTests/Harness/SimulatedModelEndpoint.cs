using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PrismRag.Testing.Models;

namespace PrismRag.LoadTests.Harness;

/// <summary>How the simulated model answers.</summary>
public sealed class SimulatedModelOptions
{
    /// <summary>The time from the request to the first token (NFR-PERF-003 asks for 800 ms).</summary>
    public TimeSpan FirstToken { get; init; } = TimeSpan.FromMilliseconds(800);

    /// <summary>The time between tokens.</summary>
    public TimeSpan TokenInterval { get; init; } = TimeSpan.FromMilliseconds(20);

    /// <summary>The tokens of an answer.</summary>
    public int Tokens { get; init; } = 40;

    /// <summary>The width of the embeddings.</summary>
    public int Dimensions { get; init; } = 1_024;

    /// <summary>The time an embedding request takes; none by default, as NFR-PERF-010 excludes embedding latency.</summary>
    public TimeSpan EmbeddingLatency { get; init; } = TimeSpan.Zero;

    /// <summary>The port to listen on; any free one when 0.</summary>
    public int Port { get; init; }
}

/// <summary>When the simulated model received a request and wrote each token, as timestamps of the run's clock.</summary>
/// <param name="Received">When the request arrived.</param>
/// <param name="TokensEmitted">When each token was flushed.</param>
public sealed record ModelCall(long Received, IReadOnlyList<long> TokensEmitted);

/// <summary>
/// An OpenAI-compatible model endpoint with fixed latency (product document 03: model latency is excluded from platform
/// targets by a simulated endpoint with fixed latency): chat completions, streamed or not, whose first token comes after
/// <see cref="SimulatedModelOptions.FirstToken"/> and each next one after the interval; embeddings from the test
/// toolkit's hash embeddings. A question carrying <see cref="Marker"/> has its arrival and its tokens' writes recorded on
/// the run's clock, from which the platform's overhead before the model and its relay delay per token are computed in
/// the same process as the client's reads. A request for JSON of the grades or the rewritten query of <c>corrective</c> is
/// answered in that shape (<see cref="JsonAnswer"/>). A deployment in containers reaches it at the address the run
/// advertises.
/// </summary>
public sealed partial class SimulatedModelEndpoint : IAsyncDisposable
{
    /// <summary>The chat model it lists.</summary>
    public const string ChatModel = "simulated-chat";

    /// <summary>The embedding model it answers for.</summary>
    public const string EmbeddingModel = "simulated-embed";

    // The run's markers are bounded, so that a long soak keeps no growing record.
    private const int MaxCalls = 100_000;

    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, ModelCall> _calls = new(StringComparer.Ordinal);
    private long _embedded;
    private long _completions;

    private SimulatedModelEndpoint(WebApplication app, Uri baseAddress, SimulatedModelOptions options)
    {
        _app = app;
        BaseAddress = baseAddress;
        Options = options;
    }

    /// <summary>How it answers.</summary>
    public SimulatedModelOptions Options { get; }

    /// <summary>The width of its embeddings.</summary>
    public int Dimensions => Options.Dimensions;

    /// <summary>The base address on this machine, ending in <c>/v1/</c>.</summary>
    public Uri BaseAddress { get; }

    /// <summary>The calls whose questions carried a marker, by the marker's id.</summary>
    public IReadOnlyDictionary<string, ModelCall> Calls => _calls;

    /// <summary>How many texts it embedded.</summary>
    public long EmbeddedTexts => Interlocked.Read(ref _embedded);

    /// <summary>How many completions it answered.</summary>
    public long Completions => Interlocked.Read(ref _completions);

    /// <summary>The marker to put in a question for its call to be recorded under the id.</summary>
    public static string Marker(string id) => $"[load:{id}]";

    /// <summary>Starts the endpoint.</summary>
    public static async Task<SimulatedModelEndpoint> StartAsync(SimulatedModelOptions options, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();

        // On Linux a container reaches this machine through the bridge, so the endpoint listens on every address; Docker
        // Desktop passes host.docker.internal to the loopback, so elsewhere it listens there only.
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ? IPAddress.Any : IPAddress.Loopback, options.Port));
        var app = builder.Build();
        var embeddings = new HashEmbeddingGenerator(options.Dimensions);
        SimulatedModelEndpoint? endpoint = null;
        app.MapGet("/v1/models", () => Results.Json(new { @object = "list", data = new[] { new { id = ChatModel, @object = "model", created = 0, owned_by = "load" } } }));
        app.MapPost("/v1/embeddings", async (HttpContext context) =>
        {
            var request = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false);
            var input = request?["input"];
            var texts = input is JsonArray array ? array.Select(item => item?.GetValue<string>() ?? string.Empty).ToList() : [input?.GetValue<string>() ?? string.Empty];
            if (options.EmbeddingLatency > TimeSpan.Zero)
            {
                await Task.Delay(options.EmbeddingLatency, timeProvider, context.RequestAborted).ConfigureAwait(false);
            }

            Interlocked.Add(ref endpoint!._embedded, texts.Count);
            var base64 = request?["encoding_format"]?.GetValue<string>() == "base64";
            var data = texts.Select((text, index) =>
            {
                var vector = embeddings.Embed(text);
                object embedding = base64 ? Convert.ToBase64String(MemoryMarshal.AsBytes(vector.AsSpan())) : vector;
                return new { @object = "embedding", index, embedding };
            });
            var tokens = texts.Sum(text => text.Length / 4);
            return Results.Json(new { @object = "list", data, model = EmbeddingModel, usage = new { prompt_tokens = tokens, total_tokens = tokens } });
        });
        app.MapPost("/v1/chat/completions", async (HttpContext context) =>
        {
            var received = timeProvider.GetTimestamp();
            Interlocked.Increment(ref endpoint!._completions);
            var request = await JsonNode.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted).ConfigureAwait(false);
            var question = request?["messages"]?.AsArray().LastOrDefault(message => message?["role"]?.GetValue<string>() == "user")?["content"] switch
            {
                JsonValue value => value.GetValue<string>(),
                JsonArray parts => string.Concat(parts.Select(part => part?["text"]?.GetValue<string>() ?? string.Empty)),
                _ => string.Empty,
            };
            var marker = MarkerPattern().Match(question);
            var hold = HoldPattern().Match(question);
            var interval = hold.Success ? TimeSpan.FromMilliseconds(int.Parse(hold.Groups[1].Value, CultureInfo.InvariantCulture) / (double)Math.Max(1, options.Tokens)) : options.TokenInterval;
            var emitted = new List<long>(options.Tokens);
            endpoint.Keep(marker, received, emitted);
            var usage = new { prompt_tokens = question.Length / 4, completion_tokens = options.Tokens, total_tokens = (question.Length / 4) + options.Tokens };
            await Task.Delay(options.FirstToken, timeProvider, context.RequestAborted).ConfigureAwait(false);
            if (request?["stream"]?.GetValue<bool>() != true)
            {
                var answer = JsonAnswer(request, question) ?? string.Concat(Enumerable.Range(0, options.Tokens).Select(Token));
                emitted.Add(timeProvider.GetTimestamp());
                await context.Response.WriteAsJsonAsync(new { id = "chatcmpl-simulated", @object = "chat.completion", created = 0, model = ChatModel, choices = new[] { new { index = 0, message = new { role = "assistant", content = answer }, finish_reason = "stop" } }, usage }, context.RequestAborted).ConfigureAwait(false);
                return;
            }

            context.Response.ContentType = "text/event-stream";
            async Task WriteAsync(object chunk)
            {
                await context.Response.WriteAsync($"data: {JsonSerializer.Serialize(chunk)}\n\n", Encoding.UTF8, context.RequestAborted).ConfigureAwait(false);
                await context.Response.Body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
            }

            for (var token = 0; token < options.Tokens; token++)
            {
                if (token > 0)
                {
                    await Task.Delay(interval, timeProvider, context.RequestAborted).ConfigureAwait(false);
                }

                // The time is taken before the write, so that a reader never sees a token whose time is not there yet.
                emitted.Add(timeProvider.GetTimestamp());
                await WriteAsync(new { id = "chatcmpl-simulated", @object = "chat.completion.chunk", created = 0, model = ChatModel, choices = new[] { new { index = 0, delta = new { role = "assistant", content = Token(token) }, finish_reason = (string?)null } } }).ConfigureAwait(false);
            }

            await WriteAsync(new { id = "chatcmpl-simulated", @object = "chat.completion.chunk", created = 0, model = ChatModel, choices = new[] { new { index = 0, delta = new { }, finish_reason = "stop" } } }).ConfigureAwait(false);
            if (request?["stream_options"]?["include_usage"]?.GetValue<bool>() == true)
            {
                await WriteAsync(new { id = "chatcmpl-simulated", @object = "chat.completion.chunk", created = 0, model = ChatModel, choices = Array.Empty<object>(), usage }).ConfigureAwait(false);
            }

            await context.Response.WriteAsync("data: [DONE]\n\n", Encoding.UTF8, context.RequestAborted).ConfigureAwait(false);
            endpoint.Keep(marker, received, emitted);
        });
        await app.StartAsync(cancellationToken).ConfigureAwait(false);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var port = new Uri(address.Replace("[::]", "localhost", StringComparison.Ordinal).Replace("0.0.0.0", "localhost", StringComparison.Ordinal)).Port;
        endpoint = new SimulatedModelEndpoint(app, new Uri(string.Create(CultureInfo.InvariantCulture, $"http://localhost:{port}/v1/")), options);
        return endpoint;
    }

    /// <summary>Takes the record of a marked call out, once the model has finished it.</summary>
    public bool TryTake(string id, out ModelCall? call)
    {
        var taken = _calls.TryRemove(id, out var found);
        call = found;
        return taken;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync().ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// The answer to a request for JSON of a schema the strategies ask for, so that their model steps run as under a real
    /// model: <c>corrective</c>'s grades (every passage irrelevant, so that a correction round follows) and its rewritten
    /// query. Null for any other request, which gets the usual words.
    /// </summary>
    internal static string? JsonAnswer(JsonNode? request, string question)
    {
        var format = request?["response_format"];
        if (format?["type"]?.GetValue<string>() != "json_schema")
        {
            return null;
        }

        var properties = format["json_schema"]?["schema"]?["properties"];
        if (properties?["grades"] is not null)
        {
            var passages = PassagePattern().Count(question);
            return JsonSerializer.Serialize(new { grades = Enumerable.Range(1, passages).Select(n => new { n, grade = "irrelevant", score = 0.05 }) });
        }

        if (properties?["query"] is not null)
        {
            var asked = QuestionPattern().Match(question) is { Success: true } line ? line.Groups[1].Value.Trim() : question;
            return JsonSerializer.Serialize(new { query = $"{asked} in more detail" });
        }

        return null;
    }

    // A word a token, each ending in a space, so that the client can count them.
    private static string Token(int index) => string.Create(CultureInfo.InvariantCulture, $"word{index} ");

    [GeneratedRegex(@"\[load:([A-Za-z0-9\-]+)\]")]
    private static partial Regex MarkerPattern();

    // The numbered passages of a grading prompt.
    [GeneratedRegex(@"<passage n=""[0-9]+"">")]
    private static partial Regex PassagePattern();

    // The question of a strategy's prompt, on its first line.
    [GeneratedRegex(@"Question: ([^\n]*)")]
    private static partial Regex QuestionPattern();

    // A question carrying [hold:milliseconds] is answered over that time, for a test of streams held open.
    [GeneratedRegex(@"\[hold:([0-9]{1,7})\]")]
    private static partial Regex HoldPattern();

    private void Keep(Match marker, long received, List<long> emitted)
    {
        if (marker.Success && _calls.Count < MaxCalls)
        {
            _calls[marker.Groups[1].Value] = new ModelCall(received, emitted);
        }
    }
}
