using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace PrismRag.Testing.Models;

/// <summary>One recorded exchange: the request in its normalised form and the response it got.</summary>
/// <param name="Key">The SHA-256 of the normalised request.</param>
/// <param name="Request">The normalised request, as indented JSON.</param>
/// <param name="Response">The response, as JSON.</param>
public sealed record CassetteEntry(string Key, string Request, string Response);

/// <summary>Thrown on replay when no recorded response matches a request. The message shows how the request differs from the closest recorded one.</summary>
public sealed class CassetteMissException : Exception
{
    /// <summary>Creates the exception.</summary>
    public CassetteMissException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public CassetteMissException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public CassetteMissException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Recorded model exchanges, kept in a JSON file so that a test can replay a real model's answers without
/// calling it. A request is found by a key computed from what matters in it: the model, the sampling
/// settings, the tool names and the messages. What changes from run to run (ids, timestamps, call ids) is
/// left out of the key. Secrets are scrubbed from everything before it is kept.
/// </summary>
public sealed class Cassette
{
    /// <summary>The version of the file format.</summary>
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions _indented = new(AIJsonUtilities.DefaultOptions) { WriteIndented = true };

    private readonly Dictionary<string, CassetteEntry> _entries = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];
    private readonly Lock _gate = new();
    private readonly List<(Regex Pattern, string Replacement)> _scrubbers =
    [
        (new Regex(@"sk-[A-Za-z0-9_\-]{16,}", RegexOptions.CultureInvariant), "[scrubbed]"),
        (new Regex(@"(?i)\bbearer\s+[A-Za-z0-9._~+/\-]{8,}=*", RegexOptions.CultureInvariant), "Bearer [scrubbed]"),
    ];

    /// <summary>The recorded exchanges, in the order they were recorded.</summary>
    public IReadOnlyList<CassetteEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return [.. _order.Select(key => _entries[key])];
            }
        }
    }

    /// <summary>Adds a rule: whatever matches the pattern is replaced before anything is kept or compared.</summary>
    public Cassette Scrub(string pattern, string replacement = "[scrubbed]")
    {
        ArgumentException.ThrowIfNullOrEmpty(pattern);
        ArgumentNullException.ThrowIfNull(replacement);
        _scrubbers.Add((new Regex(pattern, RegexOptions.CultureInvariant), replacement));
        return this;
    }

    /// <summary>Reads a cassette from a file.</summary>
    /// <exception cref="InvalidDataException">The file is not a cassette of a version this code reads.</exception>
    public static Cassette Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(File.ReadAllText(path));
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException($"The cassette '{path}' is not valid JSON: {exception.Message}", exception);
        }

        if (root?["version"]?.GetValue<int>() != FormatVersion || root["entries"] is not JsonArray entries)
        {
            throw new InvalidDataException($"The cassette '{path}' is not a cassette of format version {FormatVersion}.");
        }

        var cassette = new Cassette();
        foreach (var entry in entries)
        {
            var key = entry?["key"]?.GetValue<string>();
            if (key is null || entry!["request"] is null || entry["response"] is null)
            {
                throw new InvalidDataException($"The cassette '{path}' holds an entry without a key, a request or a response.");
            }

            cassette.Add(new CassetteEntry(key, entry["request"]!.ToJsonString(_indented), entry["response"]!.ToJsonString()));
        }

        return cassette;
    }

    /// <summary>Writes the cassette to a file, as indented JSON that reads well in a review.</summary>
    public void Save(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var entries = new JsonArray();
        foreach (var entry in Entries)
        {
            entries.Add(new JsonObject
            {
                ["key"] = entry.Key,
                ["request"] = JsonNode.Parse(entry.Request),
                ["response"] = JsonNode.Parse(entry.Response),
            });
        }

        var root = new JsonObject { ["version"] = FormatVersion, ["entries"] = entries };
        File.WriteAllText(path, root.ToJsonString(_indented) + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>The key of a request: the SHA-256 of its normalised, scrubbed form.</summary>
    public string KeyOf(IEnumerable<ChatMessage> messages, ChatOptions? options = null) => Hash(Normalise(messages, options));

    internal bool TryGet(string key, out CassetteEntry? entry)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(key, out entry);
        }
    }

    internal void Record(IEnumerable<ChatMessage> messages, ChatOptions? options, ChatResponse response)
    {
        var request = Normalise(messages, options);
        Add(new CassetteEntry(Hash(request), request, ScrubText(JsonSerializer.Serialize(response, AIJsonUtilities.DefaultOptions))));
    }

    /// <summary>The request reduced to what decides the answer, as indented JSON with the secrets scrubbed.</summary>
    internal string Normalise(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var request = new JsonObject
        {
            ["model"] = options?.ModelId,
            ["temperature"] = options?.Temperature,
            ["topP"] = options?.TopP,
            ["maxOutputTokens"] = options?.MaxOutputTokens,
            ["responseFormat"] = options?.ResponseFormat switch
            {
                null => null,
                ChatResponseFormatJson => "json",
                _ => "text",
            },
            ["tools"] = new JsonArray([.. (options?.Tools ?? []).Select(tool => tool.Name).Order(StringComparer.Ordinal).Select(name => (JsonNode?)name)]),
            ["messages"] = new JsonArray([.. messages.Select(NormaliseMessage)]),
        };

        return ScrubText(request.ToJsonString(_indented));
    }

    /// <summary>Describes how a request differs from the closest one that was recorded.</summary>
    internal string DescribeMiss(string request)
    {
        var recorded = Entries;
        if (recorded.Count == 0)
        {
            return "The cassette is empty.";
        }

        var requestLines = request.Split('\n');
        var closest = recorded
            .Select(entry => (Entry: entry, Diff: Diff(entry.Request.Split('\n'), requestLines)))
            .MinBy(candidate => candidate.Diff.Count(line => line[0] != ' '));

        var changed = closest.Diff.Where(line => line[0] != ' ').Take(40);
        return $"The closest recorded request (key {closest.Entry.Key[..12]}) differs as follows, where '-' is recorded and '+' is this request:\n{string.Join('\n', changed)}";
    }

    private static JsonNode? NormaliseMessage(ChatMessage message) => new JsonObject
    {
        ["role"] = message.Role.Value,
        ["author"] = message.AuthorName,
        ["contents"] = new JsonArray([.. message.Contents.Select(NormaliseContent).Where(node => node is not null)]),
    };

    // Call ids are issued by the provider and differ from run to run, so they are not part of the request.
    private static JsonNode? NormaliseContent(AIContent content) => content switch
    {
        TextContent text => new JsonObject { ["text"] = text.Text },
        FunctionCallContent call => new JsonObject
        {
            ["call"] = call.Name,
            ["arguments"] = JsonSerializer.SerializeToNode(call.Arguments, AIJsonUtilities.DefaultOptions),
        },
        FunctionResultContent result => new JsonObject { ["result"] = JsonSerializer.SerializeToNode(result.Result, AIJsonUtilities.DefaultOptions) },
        DataContent data => new JsonObject { ["data"] = data.MediaType, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(data.Data.Span)) },
        UriContent uri => new JsonObject { ["uri"] = uri.Uri.ToString(), ["mediaType"] = uri.MediaType },
        _ => null,
    };

    internal static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>A line diff by longest common subsequence. Each line starts with ' ', '-' or '+'.</summary>
    private static List<string> Diff(string[] recorded, string[] actual)
    {
        // One flat table of (recorded + 1) rows by (actual + 1) columns.
        var width = actual.Length + 1;
        var lengths = new int[(recorded.Length + 1) * width];
        for (var i = recorded.Length - 1; i >= 0; i--)
        {
            for (var j = actual.Length - 1; j >= 0; j--)
            {
                lengths[(i * width) + j] = recorded[i] == actual[j]
                    ? lengths[((i + 1) * width) + j + 1] + 1
                    : Math.Max(lengths[((i + 1) * width) + j], lengths[(i * width) + j + 1]);
            }
        }

        var lines = new List<string>();
        int r = 0, a = 0;
        while (r < recorded.Length && a < actual.Length)
        {
            if (recorded[r] == actual[a])
            {
                lines.Add(" " + recorded[r]);
                r++;
                a++;
            }
            else if (lengths[((r + 1) * width) + a] >= lengths[(r * width) + a + 1])
            {
                lines.Add("-" + recorded[r++]);
            }
            else
            {
                lines.Add("+" + actual[a++]);
            }
        }

        lines.AddRange(recorded.Skip(r).Select(line => "-" + line));
        lines.AddRange(actual.Skip(a).Select(line => "+" + line));
        return lines;
    }

    private string ScrubText(string text) => _scrubbers.Aggregate(text, (current, scrubber) => scrubber.Pattern.Replace(current, scrubber.Replacement));

    private void Add(CassetteEntry entry)
    {
        lock (_gate)
        {
            if (!_entries.ContainsKey(entry.Key))
            {
                _order.Add(entry.Key);
            }

            _entries[entry.Key] = entry;
        }
    }
}

/// <summary>Passes every request to a real client and records the exchange in a cassette.</summary>
public sealed class RecordingChatClient(IChatClient innerClient, Cassette cassette) : DelegatingChatClient(innerClient)
{
    private readonly Cassette _cassette = cassette ?? throw new ArgumentNullException(nameof(cassette));

    /// <inheritdoc />
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var request = messages.ToArray();
        var response = await base.GetResponseAsync(request, options, cancellationToken).ConfigureAwait(false);
        _cassette.Record(request, options, response);
        return response;
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var request = messages.ToArray();
        var updates = new List<ChatResponseUpdate>();

        await foreach (var update in base.GetStreamingResponseAsync(request, options, cancellationToken).ConfigureAwait(false))
        {
            updates.Add(update);
            yield return update;
        }

        _cassette.Record(request, options, updates.ToChatResponse());
    }
}

/// <summary>Answers every request from a cassette and fails, with a diff, on a request that was never recorded.</summary>
public sealed class ReplayChatClient(Cassette cassette) : IChatClient
{
    private readonly Cassette _cassette = cassette ?? throw new ArgumentNullException(nameof(cassette));

    /// <inheritdoc />
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var request = _cassette.Normalise(messages, options);
        var key = Cassette.Hash(request);
        if (!_cassette.TryGet(key, out var entry))
        {
            throw new CassetteMissException($"No recorded response matches this request (key {key[..12]}). {_cassette.DescribeMiss(request)}");
        }

        var response = JsonSerializer.Deserialize<ChatResponse>(entry!.Response, AIJsonUtilities.DefaultOptions)
            ?? throw new InvalidDataException($"The recorded response of key {key[..12]} is empty.");
        return Task.FromResult(response);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
        foreach (var update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    /// <inheritdoc />
    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }
}
