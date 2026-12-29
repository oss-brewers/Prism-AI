using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Documents;

namespace PrismRag.Plugins.Enrichment;

/// <summary>
/// The prompts of the enrichers (design document 05, section 9): stored templates with the placeholders
/// <c>{{ topn }}</c>, <c>{{ chunks }}</c>, <c>{{ chunk }}</c>, <c>{{ summary }}</c>, <c>{{ outline }}</c>, <c>{{ text }}</c>
/// and <c>{{ schema }}</c>. A dataset may set its own in an enricher's <c>prompt</c> setting.
/// </summary>
public static class EnrichmentPrompts
{
    /// <summary>The longest prompt a setting may hold, in characters.</summary>
    public const int MaximumLength = 4000;

    /// <summary>Keywords of each passage of a batch, as a JSON object of passage numbers to lists.</summary>
    public const string Keywords = """
        Extract up to {{ topn }} keywords or key phrases from each passage below: the names, terms and topics a reader would search for. Write each in the language of the passage it comes from.
        Answer with only a JSON object that maps the number of each passage to its list of keywords, such as {"1": ["first keyword", "second keyword"]}.

        Passages:
        {{ chunks }}
        """;

    /// <summary>Questions each passage of a batch answers, as a JSON object of passage numbers to lists.</summary>
    public const string Questions = """
        Write up to {{ topn }} questions that each passage below answers, as a reader of the document would ask them. Write each question in the language of the passage it comes from, and only questions the passage answers itself.
        Answer with only a JSON object that maps the number of each passage to its list of questions, such as {"1": ["First question?", "Second question?"]}.

        Passages:
        {{ chunks }}
        """;

    /// <summary>Tags of each passage of a batch chosen from a tag set, as a JSON object of passage numbers to lists.</summary>
    public const string Tags = """
        Choose up to {{ topn }} tags for each passage below, only from this tag set, written exactly as it writes them:
        {{ tags }}

        Choose a tag only when the passage is about it; a passage may have none.
        Answer with only a JSON object that maps the number of each passage to its list of tags, such as {"1": ["first tag", "second tag"]}.

        Passages:
        {{ chunks }}
        """;

    /// <summary>The summary of a whole document, from its outline and its opening, as plain text.</summary>
    public const string DocumentSummary = """
        Summarise the document below in at most five sentences, in the language of the document. Use only what it says, and add no fact of your own.

        Outline:
        {{ outline }}

        Opening:
        {{ text }}
        """;

    /// <summary>The contextual summary of one passage, with the document's summary as its context, as plain text.</summary>
    public const string ChunkSummary = """
        This is a summary of a document:
        {{ summary }}

        Write one or two sentences that say what the passage below is about and where it stands in the document, in the language of the passage. Use only what the document says.

        Passage:
        {{ chunk }}
        """;

    /// <summary>The metadata of a document from excerpts of it, as a JSON object the schema describes.</summary>
    public const string Metadata = """
        Read the excerpts of a document below and fill in the fields this JSON Schema describes. Use only what the document says, write values in the language of the document, and leave out a field the document does not tell.
        Answer with only a JSON object.

        Schema:
        {{ schema }}

        Excerpts:
        {{ chunks }}
        """;

    /// <summary>A template with its placeholders filled.</summary>
    public static string Render(string template, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(values);
        var text = new StringBuilder(template);
        foreach (var (name, value) in values)
        {
            text.Replace("{{ " + name + " }}", value).Replace("{{" + name + "}}", value);
        }

        return text.ToString();
    }

    /// <summary>The passages of a batch, each under its number from 1, for the placeholder <c>{{ chunks }}</c>.</summary>
    public static string Passages(IReadOnlyList<string> texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        return string.Join("\n\n", texts.Select((text, index) => string.Create(CultureInfo.InvariantCulture, $"[{index + 1}]\n{text.Trim()}")));
    }

    /// <summary>The prompt a setting gives, or the default; a setting longer than <see cref="MaximumLength"/> is not taken.</summary>
    public static string Of(JsonElement? settings, string name, string fallback) =>
        settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 and <= MaximumLength } prompt
            ? prompt
            : fallback;

    /// <summary>
    /// The prompt an enricher sends (C4.6): the dataset's own (a setting), else the instructions of the skill it works by,
    /// which the enrich stage gives it, else its own text, for a run with no skill library.
    /// </summary>
    public static string Of(EnrichmentContext context, string name, string fallback)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Of(context.Settings, name, context.Instructions.TryGetValue(name, out var instructions) && instructions.Length > 0 ? instructions : fallback);
    }

    /// <summary>A whole number setting within its bounds, or the fallback.</summary>
    public static int Number(JsonElement? settings, string name, int fallback, int minimum, int maximum) =>
        settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? Math.Clamp(number, minimum, maximum)
            : fallback;

    /// <summary>The text an enricher reads of a chunk: what is searched for it, else what is shown.</summary>
    public static string TextOf(Chunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return (chunk.IndexText ?? chunk.Text).Trim();
    }
}

/// <summary>
/// A call that answers with JSON: the model is asked for a JSON object, and an answer that is not one is sent back once for
/// repair; when the repair fails too, the call answers null and the enricher warns.
/// </summary>
public static class StructuredCall
{
    /// <summary>The code of the warning for an answer that was not JSON, even repaired.</summary>
    public const string MalformedWarning = "enrich.malformed-output";

    private const string Repair = "That answer was not a valid JSON object. Answer again with only the JSON object, and nothing before or after it.";

    /// <summary>The JSON object the model answers, or null when it does not give one in two tries.</summary>
    public static async Task<JsonElement?> AskAsync(IChatClient chat, string prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(chat);
        List<ChatMessage> messages = [new(ChatRole.User, prompt)];
        var options = new ChatOptions { ResponseFormat = ChatResponseFormat.Json, Temperature = 0 };
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var response = await chat.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
            if (Parse(response.Text) is { } json)
            {
                return json;
            }

            messages.AddRange(response.Messages);
            messages.Add(new ChatMessage(ChatRole.User, Repair));
        }

        return null;
    }

    /// <summary>The plain text the model answers, trimmed.</summary>
    public static async Task<string> AskTextAsync(IChatClient chat, string prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(chat);
        var response = await chat.GetResponseAsync([new ChatMessage(ChatRole.User, prompt)], new ChatOptions { Temperature = 0 }, cancellationToken).ConfigureAwait(false);
        return response.Text.Trim();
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
}
