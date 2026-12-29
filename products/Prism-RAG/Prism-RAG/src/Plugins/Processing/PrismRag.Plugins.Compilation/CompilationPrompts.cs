using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Documents;
using PrismRag.SharedKernel;

namespace PrismRag.Plugins.Compilation;

/// <summary>
/// The summary prompts of the compilers (design document 05, section 13.2): stored templates with the placeholders
/// <c>{{ passages }}</c>, <c>{{ words }}</c> and <c>{{ rules }}</c>, the template's global rules (FR-KC-003). A template
/// may set its own in its compiler's <c>prompt</c> setting.
/// </summary>
public static class SummaryPrompts
{
    /// <summary>The summary of a group of passages, as plain text.</summary>
    public const string Group = """
        Summarise the passages below in at most {{ words }} words, in the language of the passages. Say what they establish together; use only what they say, and add no fact of your own.
        {{ rules }}
        Passages:
        {{ passages }}
        """;

    /// <summary>The summary of a section from its own passages and the summaries of its sub-sections, as plain text.</summary>
    public const string Section = """
        Summarise the section "{{ title }}" of a document in at most {{ words }} words, in the language of the text, from its passages and the summaries of its sub-sections below. Use only what they say.
        {{ rules }}
        Content:
        {{ passages }}
        """;
}

/// <summary>The claim prompt of the tree compiler (design document 05, section 13.2), with the same placeholders.</summary>
public static class ClaimPrompts
{
    /// <summary>The atomic claims of a group of passages, each with a verbatim quote and its passage, as JSON.</summary>
    public const string Claims = """
        List the atomic claims the numbered passages below make: each one statement of fact, with a quote copied word for word from the passage that makes it, and that passage's number.
        {{ rules }}
        Answer with only a JSON object such as {"claims": [{"statement": "The warranty lasts two years.", "quote": "warranted for two years", "passage": 1}]}.

        Passages:
        {{ passages }}
        """;
}

/// <summary>The mind map prompts (design document 05, section 13.2).</summary>
public static class MindMapPrompts
{
    /// <summary>The topics and sub-topics of a section's passages, as JSON.</summary>
    public const string Topics = """
        Map the topics of the passages below: the main topics, each with its sub-topics, as short labels in the language of the passages.
        {{ rules }}
        Answer with only a JSON object such as {"topics": [{"label": "Solar power", "subtopics": [{"label": "Panels"}, {"label": "Storage"}]}]}.

        Passages:
        {{ passages }}
        """;

    /// <summary>The central topic of a document from its main topics, as plain text.</summary>
    public const string Root = """
        Name in at most eight words the central topic of a document whose main topics are listed below, in their language. Answer with the name alone.
        {{ rules }}
        Topics:
        {{ passages }}
        """;
}

/// <summary>What the compilers share: the settings, the prompts filled in, and the calls to the models with the context's cache.</summary>
public static class CompilerCalls
{
    /// <summary>The longest prompt a setting may hold, in characters.</summary>
    public const int MaximumPromptLength = 4000;

    /// <summary>The code of the warning for an answer that was not the JSON asked for, even repaired.</summary>
    public const string MalformedWarning = "compilation.malformed-output";

    private const string Repair = "That answer was not a valid JSON object. Answer again with only the JSON object, and nothing before or after it.";

    /// <summary>A template with its placeholders filled; the rules line is left out when there are none.</summary>
    public static string Render(string template, CompilationContext context, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(values);
        var rules = Text(context.Settings, "globalRules");
        var text = new StringBuilder(template).Replace("{{ rules }}", rules is null ? string.Empty : $"Follow these rules as well: {rules}\n");
        foreach (var (name, value) in values)
        {
            text.Replace("{{ " + name + " }}", value);
        }

        return text.ToString();
    }

    /// <summary>The passages of a group, each under its number from 1.</summary>
    public static string Passages(IEnumerable<string> texts) =>
        string.Join("\n\n", texts.Select((text, index) => string.Create(CultureInfo.InvariantCulture, $"[{index + 1}]\n{text.Trim()}")));

    /// <summary>The prompt a setting gives, or the default; a setting longer than <see cref="MaximumPromptLength"/> is not taken.</summary>
    public static string Prompt(JsonElement? settings, string name, string fallback) =>
        Text(settings, name) is { Length: <= MaximumPromptLength } prompt ? prompt : fallback;

    /// <summary>A text setting, or null.</summary>
    public static string? Text(JsonElement? settings, string name) =>
        settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
            ? text
            : null;

    /// <summary>A whole number setting within its bounds, or the fallback.</summary>
    public static int Number(JsonElement? settings, string name, int fallback, int minimum, int maximum) =>
        settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? Math.Clamp(number, minimum, maximum)
            : fallback;

    /// <summary>A number setting within its bounds, or the fallback.</summary>
    public static double Fraction(JsonElement? settings, string name, double fallback, double minimum, double maximum) =>
        settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? Math.Clamp(value.GetDouble(), minimum, maximum)
            : fallback;

    /// <summary>A true-or-false setting, or false.</summary>
    public static bool Flag(JsonElement? settings, string name) =>
        settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>The chat model the compiler was handed.</summary>
    /// <exception cref="InvalidOperationException">It was handed none.</exception>
    public static IChatClient Chat(CompilationContext context, string compiler)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.ChatModel ?? throw new InvalidOperationException($"The {compiler} compiler needs a chat model, and the workspace has none for it.");
    }

    /// <summary>The model's plain-text answer to a prompt, from the context's cache when the same prompt was answered before.</summary>
    public static async Task<string> AskTextAsync(CompilationContext context, IChatClient chat, string prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(chat);
        var key = ContentHash.OfString("text|" + prompt);
        if (await context.GetCachedAsync(key, cancellationToken).ConfigureAwait(false) is { } cached)
        {
            return cached;
        }

        var response = await chat.GetResponseAsync([new ChatMessage(ChatRole.User, prompt)], new ChatOptions { Temperature = 0 }, cancellationToken).ConfigureAwait(false);
        var text = response.Text.Trim();
        await context.SetCachedAsync(key, text, cancellationToken).ConfigureAwait(false);
        return text;
    }

    /// <summary>
    /// The JSON object the model answers, from the cache when the same prompt was answered before; an answer that is not one
    /// is sent back once for repair, and null comes back when the repair fails too.
    /// </summary>
    public static async Task<JsonElement?> AskJsonAsync(CompilationContext context, IChatClient chat, string prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(chat);
        var key = ContentHash.OfString("json|" + prompt);
        if (Parse(await context.GetCachedAsync(key, cancellationToken).ConfigureAwait(false)) is { } cached)
        {
            return cached;
        }

        List<ChatMessage> messages = [new(ChatRole.User, prompt)];
        var options = new ChatOptions { ResponseFormat = ChatResponseFormat.Json, Temperature = 0 };
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var response = await chat.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
            if (Parse(response.Text) is { } json)
            {
                await context.SetCachedAsync(key, json.GetRawText(), cancellationToken).ConfigureAwait(false);
                return json;
            }

            messages.AddRange(response.Messages);
            messages.Add(new ChatMessage(ChatRole.User, Repair));
        }

        return null;
    }

    /// <summary>The JSON object in a model's answer, which may wrap it in a code fence or a sentence; null when there is none.</summary>
    public static JsonElement? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var start = text.IndexOf('{', StringComparison.Ordinal);
        var end = text.LastIndexOf('}', StringComparison.Ordinal);
        if (start < 0 || end <= start)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(text[start..(end + 1)]);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The vectors of texts from the embedding model, in batches.</summary>
    public static async Task<IReadOnlyList<float[]>> EmbedAsync(IEmbeddingGenerator<string, Embedding<float>> embeddings, IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(embeddings);
        ArgumentNullException.ThrowIfNull(texts);
        var vectors = new List<float[]>(texts.Count);
        foreach (var batch in texts.Chunk(64))
        {
            var generated = await embeddings.GenerateAsync(batch, cancellationToken: cancellationToken).ConfigureAwait(false);
            vectors.AddRange(generated.Select(embedding => embedding.Vector.ToArray()));
        }

        return vectors;
    }

    /// <summary>Roughly how many tokens a text is: four characters each.</summary>
    public static int Tokens(string text) => ((text?.Length ?? 0) + 3) / 4;

    /// <summary>A text cut to at most the tokens given, at a word where it can be.</summary>
    public static string Cut(string text, int tokens)
    {
        ArgumentNullException.ThrowIfNull(text);
        var limit = tokens * 4;
        if (text.Length <= limit)
        {
            return text;
        }

        var cut = text[..limit];
        var space = cut.LastIndexOf(' ', StringComparison.Ordinal);
        return (space > limit / 2 ? cut[..space] : cut).TrimEnd();
    }

    /// <summary>A short, stable key part from the text given.</summary>
    public static string KeyOf(string text) => ContentHash.OfString(text).ToHex()[..16];

    /// <summary>The text a compiler reads of a chunk.</summary>
    public static string TextOf(Chunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return (chunk.IndexText ?? chunk.Text).Trim();
    }

    /// <summary>The chunks in scope, with text, in reading order.</summary>
    public static async Task<List<Chunk>> ChunksAsync(CompilationContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var chunks = new List<Chunk>();
        await foreach (var chunk in context.ReadChunksAsync(cancellationToken).ConfigureAwait(false))
        {
            if (TextOf(chunk).Length > 0)
            {
                chunks.Add(chunk);
            }
        }

        return chunks;
    }
}
