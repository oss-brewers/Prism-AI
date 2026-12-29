using System.Globalization;
using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.SharedKernel;

namespace PrismRag.Plugins.Enrichment;

/// <summary>
/// An enricher that writes a list of up to <c>count</c> texts to each chunk of a batch, from one structured-output call per
/// batch: the chunks are numbered in the prompt and the model answers a JSON object of numbers to lists (design document 05,
/// section 9). A chunk whose result is cached is not sent again; what the model answers for a chunk is cached by its text,
/// the count and the prompt. The values join those the chunk already has, as a chunker's or a person's.
/// </summary>
public abstract class ListEnricher : IChunkEnricher
{
    private readonly string _template;
    private readonly int _maximum;

    /// <summary>An enricher of the field, with its default prompt and the largest count it takes.</summary>
    protected ListEnricher(string id, string displayName, string field, string template, int maximum)
    {
        _template = template;
        _maximum = maximum;
        Field = field;
        Descriptor = new EnricherDescriptor
        {
            Id = id,
            Skills = new Dictionary<string, string>(StringComparer.Ordinal) { ["prompt"] = "builtin/" + id },
            DisplayName = displayName,
            ProducesFields = [field],
            RequiredCapabilities = Abstractions.Models.ModelCapabilities.Chat,
            OptionsSchema = JsonSchemaDocument.Parse(string.Create(CultureInfo.InvariantCulture, $$$"""
                {"type":"object","properties":{
                  "count":{"type":"integer","minimum":0,"maximum":{{{maximum}}},"default":0,"description":"How many per chunk; none when 0"},
                  "prompt":{"type":"string","maxLength":{{{EnrichmentPrompts.MaximumLength}}},"description":"The prompt, with {{ topn }} and {{ chunks }}"}
                }}
                """)),
        };
    }

    /// <summary>The code of the warning for chunks the model gave no values for.</summary>
    public const string MissingWarning = "enrich.missing-output";

    /// <summary>The chunk field it writes.</summary>
    public string Field { get; }

    /// <inheritdoc />
    public EnricherDescriptor Descriptor { get; }

    /// <inheritdoc />
    public async Task EnrichAsync(EnrichmentContext context, IReadOnlyList<Chunk> batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(batch);
        var count = EnrichmentPrompts.Number(context.Settings, "count", 0, 0, _maximum);
        if (count == 0)
        {
            return;
        }

        var chat = context.ChatModel ?? throw new InvalidOperationException($"The {Descriptor.DisplayName} enricher was given no chat model.");
        var template = EnrichmentPrompts.Of(context, "prompt", _template);
        var pending = new List<(Chunk Chunk, ContentHash Key)>();
        foreach (var chunk in batch)
        {
            var text = EnrichmentPrompts.TextOf(chunk);
            if (text.Length == 0)
            {
                continue;
            }

            var key = ContentHash.OfString(string.Create(CultureInfo.InvariantCulture, $"{Descriptor.Id}|{count}|{template}|{text}"));
            if (await context.GetCachedAsync(key, cancellationToken).ConfigureAwait(false) is { } cached)
            {
                Apply(chunk, JsonSerializer.Deserialize<List<string>>(cached) ?? []);
            }
            else
            {
                pending.Add((chunk, key));
            }
        }

        if (pending.Count == 0)
        {
            return;
        }

        var prompt = EnrichmentPrompts.Render(template, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["topn"] = count.ToString(CultureInfo.InvariantCulture),
            ["chunks"] = EnrichmentPrompts.Passages([.. pending.Select(entry => EnrichmentPrompts.TextOf(entry.Chunk))]),
        });
        if (await StructuredCall.AskAsync(chat, prompt, cancellationToken).ConfigureAwait(false) is not { } answer)
        {
            context.Warn(new StageWarning(StructuredCall.MalformedWarning, string.Create(CultureInfo.InvariantCulture, $"The {Field} of {pending.Count} chunk{(pending.Count == 1 ? string.Empty : "s")} were left out: the model did not answer with JSON.")));
            return;
        }

        var missing = 0;
        for (var index = 0; index < pending.Count; index++)
        {
            var (chunk, key) = pending[index];
            if (!answer.TryGetProperty((index + 1).ToString(CultureInfo.InvariantCulture), out var given) || given.ValueKind != JsonValueKind.Array)
            {
                missing++;
                continue;
            }

            List<string> values = [.. given.EnumerateArray()
                .Where(value => value.ValueKind == JsonValueKind.String)
                .Select(value => value.GetString()!.Trim())
                .Where(value => value.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(count)];
            Apply(chunk, values);
            await context.SetCachedAsync(key, JsonSerializer.Serialize(values), cancellationToken).ConfigureAwait(false);
        }

        if (missing > 0)
        {
            context.Warn(new StageWarning(MissingWarning, string.Create(CultureInfo.InvariantCulture, $"The model gave no {Field} for {missing} chunk{(missing == 1 ? string.Empty : "s")}.")));
        }
    }

    /// <summary>The texts of a field's value, as a chunker or an earlier stage left it: a list, or JSON read back.</summary>
    public static IReadOnlyList<string> Texts(object? value) => value switch
    {
        null => [],
        string text => [text],
        IEnumerable<string> texts => [.. texts],
        JsonElement { ValueKind: JsonValueKind.Array } array => [.. array.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()!)],
        JsonElement { ValueKind: JsonValueKind.String } element => [element.GetString()!],
        _ => [],
    };

    private void Apply(Chunk chunk, IReadOnlyList<string> values) =>
        chunk.Fields[Field] = Texts(chunk.Fields.GetValueOrDefault(Field)).Concat(values).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>Up to <c>count</c> keywords of each chunk, in its language (FR-ENR-001), in the field <c>keywords</c>.</summary>
public sealed class KeywordEnricher() : ListEnricher("keywords", "Keywords", "keywords", EnrichmentPrompts.Keywords, 30);

/// <summary>Up to <c>count</c> questions each chunk answers, in its language (FR-ENR-002), in the field <c>questions</c>.</summary>
public sealed class QuestionEnricher() : ListEnricher("questions", "Questions", "questions", EnrichmentPrompts.Questions, 10);
