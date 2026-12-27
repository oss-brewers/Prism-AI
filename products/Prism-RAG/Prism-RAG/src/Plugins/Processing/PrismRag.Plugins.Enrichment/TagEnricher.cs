using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Enrichment;

/// <summary>
/// Auto-tagging from a tag set (FR-ENR-003; design document 05, section 9): each chunk takes the weighted vote of the
/// tagged chunks of the tag-source dataset nearest it, at most <c>count</c> tags, in the fields <c>tags</c> and
/// <c>tag_features</c> (the tags' weights, which ranking multiplies with a query's). A chunk with no tagged neighbour is
/// tagged by the chat model, which may choose only tags of the set, all of equal weight. The tags join those the chunk
/// already has, as a person's; a tag set without tags tags nothing.
/// </summary>
public sealed class TagEnricher(IServiceScopeFactory scopes) : IChunkEnricher
{
    /// <summary>The id of the enricher.</summary>
    public const string EnricherId = "tags";

    /// <summary>The most tags a chunk takes.</summary>
    public const int MaximumCount = 10;

    /// <summary>How many neighbours vote.</summary>
    public const int Neighbours = 8;

    /// <summary>The most tags of the set the model is shown.</summary>
    public const int MaximumListed = 200;

    /// <inheritdoc />
    public EnricherDescriptor Descriptor { get; } = new()
    {
        Id = EnricherId,
        DisplayName = "Tags",
        ProducesFields = [IndexFields.Tags, IndexFields.TagFeatures],
        Skills = new Dictionary<string, string>(StringComparer.Ordinal) { ["prompt"] = "builtin/tags" },
        RequiredCapabilities = Abstractions.Models.ModelCapabilities.Chat,
        OptionsSchema = JsonSchemaDocument.Parse(string.Create(CultureInfo.InvariantCulture, $$$"""
            {"type":"object","required":["tagSet"],"properties":{
              "tagSet":{"type":"string","format":"uuid","description":"The tag-source dataset"},
              "count":{"type":"integer","minimum":1,"maximum":{{{MaximumCount}}},"default":3,"description":"The most tags per chunk"},
              "prompt":{"type":"string","maxLength":{{{EnrichmentPrompts.MaximumLength}}},"description":"The fallback prompt, with {{ topn }}, {{ tags }} and {{ chunks }}"}
            }}
            """)),
    };

    /// <inheritdoc />
    public async Task EnrichAsync(EnrichmentContext context, IReadOnlyList<Chunk> batch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(batch);
        if (TagSet(context.Settings) is not { } tagSet)
        {
            return;
        }

        var count = EnrichmentPrompts.Number(context.Settings, "count", 3, 1, MaximumCount);
        await using var scope = scopes.CreateAsyncScope();
        var examples = scope.ServiceProvider.GetRequiredService<ITagExamples>();
        var unmatched = new List<Chunk>();
        foreach (var chunk in batch)
        {
            var text = EnrichmentPrompts.TextOf(chunk);
            if (text.Length == 0)
            {
                continue;
            }

            var votes = TagVote.Of(await examples.NearestAsync(tagSet, text, Neighbours, cancellationToken).ConfigureAwait(false), count);
            if (votes.Count > 0)
            {
                Apply(chunk, votes);
            }
            else
            {
                unmatched.Add(chunk);
            }
        }

        if (unmatched.Count > 0)
        {
            await FallBackAsync(context, examples, tagSet, count, unmatched, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The tag-source dataset the settings name, or null.</summary>
    public static DatasetId? TagSet(JsonElement? settings) =>
        settings is { ValueKind: JsonValueKind.Object } given && given.TryGetProperty("tagSet", out var value) && value.ValueKind == JsonValueKind.String
        && Guid.TryParse(value.GetString(), out var id) && id != Guid.Empty
            ? new DatasetId(id)
            : null;

    /// <summary>The tags a chunk is given with their weights, joined to those it has.</summary>
    public static void Apply(Chunk chunk, IReadOnlyList<KeyValuePair<string, double>> tags)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        ArgumentNullException.ThrowIfNull(tags);
        chunk.Fields[IndexFields.Tags] = ListEnricher.Texts(chunk.Fields.GetValueOrDefault(IndexFields.Tags)).Concat(tags.Select(tag => tag.Key)).Distinct(StringComparer.Ordinal).ToList();
        var features = Features(chunk.Fields.GetValueOrDefault(IndexFields.TagFeatures));
        foreach (var (tag, weight) in tags)
        {
            features[tag] = Math.Max(features.GetValueOrDefault(tag), weight);
        }

        chunk.Fields[IndexFields.TagFeatures] = features;
    }

    private static Dictionary<string, double> Features(object? value) => value switch
    {
        IReadOnlyDictionary<string, double> features => new(features, StringComparer.Ordinal),
        JsonElement { ValueKind: JsonValueKind.Object } element => element.EnumerateObject().Where(entry => entry.Value.ValueKind == JsonValueKind.Number)
            .ToDictionary(entry => entry.Name, entry => entry.Value.GetDouble(), StringComparer.Ordinal),
        _ => new(StringComparer.Ordinal),
    };

    // The chunks no tagged example is near, tagged by the model from the tag set alone.
    private static async Task FallBackAsync(EnrichmentContext context, ITagExamples examples, DatasetId tagSet, int count, List<Chunk> chunks, CancellationToken cancellationToken)
    {
        var tags = (await examples.TagsAsync(tagSet, cancellationToken).ConfigureAwait(false)).Take(MaximumListed).ToList();
        if (tags.Count == 0 || context.ChatModel is not { } chat)
        {
            return;
        }

        var allowed = new HashSet<string>(tags, StringComparer.Ordinal);
        var prompt = EnrichmentPrompts.Render(EnrichmentPrompts.Of(context, "prompt", EnrichmentPrompts.Tags), new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["topn"] = count.ToString(CultureInfo.InvariantCulture),
            ["tags"] = string.Join("\n", tags.Select(tag => "- " + tag)),
            ["chunks"] = EnrichmentPrompts.Passages([.. chunks.Select(EnrichmentPrompts.TextOf)]),
        });
        if (await StructuredCall.AskAsync(chat, prompt, cancellationToken).ConfigureAwait(false) is not { } answer)
        {
            context.Warn(new StageWarning(StructuredCall.MalformedWarning, string.Create(CultureInfo.InvariantCulture, $"The tags of {chunks.Count} chunk{(chunks.Count == 1 ? string.Empty : "s")} were left out: the model did not answer with JSON.")));
            return;
        }

        for (var index = 0; index < chunks.Count; index++)
        {
            if (!answer.TryGetProperty((index + 1).ToString(CultureInfo.InvariantCulture), out var given) || given.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            // Only tags of the set; the model's other words are dropped.
            var chosen = given.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String).Select(value => value.GetString()!.Trim())
                .Where(allowed.Contains).Distinct(StringComparer.Ordinal).Take(count).ToList();
            if (chosen.Count > 0)
            {
                Apply(chunks[index], [.. chosen.Select(tag => KeyValuePair.Create(tag, Math.Round(1.0 / chosen.Count, 6)))]);
            }
        }
    }
}
