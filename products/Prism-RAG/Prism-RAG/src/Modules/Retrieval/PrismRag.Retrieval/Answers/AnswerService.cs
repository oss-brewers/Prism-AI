using PrismRag.Templates.Contracts;
using PrismRag.Abstractions.Retrieval;
using System.Text.Json;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Models;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;

namespace PrismRag.Retrieval.Answers;

/// <summary>
/// The stateless answer (L08, section 8; C1.5): retrieval, the share of the model's window, the sources in rank order
/// while they fit, one model call with the feature <c>answers.generate</c>, then the citations. Written from the steps of
/// the platform's completion service, without an agent and without storing anything.
/// </summary>
/// <param name="retrieval">Retrieval.</param>
/// <param name="models">Models.</param>
/// <param name="citations">The citation service.</param>
/// <param name="counters">Token counters, when the host has them; an estimate otherwise.</param>
/// <param name="templates">The template store, for a retrieval template's answer settings (C5.2).</param>
internal sealed partial class AnswerService(IRetrievalService retrieval, IModelResolver models, ICitationService citations, ITokenCounterProvider? counters = null, ITemplateResolver? templates = null) : IAnswerService
{
    /// <summary>The instruction that tells the model how to use and cite the sources (the platform's, unchanged).</summary>
    public static string CitationInstruction { get; } = Resource("citation-instruction.en.txt");

    /// <summary>What the model is told when it is given no source.</summary>
    public const string NoKnowledge = "No passage of the knowledge base was found for this question. Say that you could not find it.";

    /// <summary>The instructions of an answer that names none.</summary>
    public const string DefaultInstructions = "You answer questions from the knowledge base given below. Answer in the language of the question.";

    /// <summary>The error code of a model the call could not reach.</summary>
    public const string ModelUnreachable = "model.unreachable";

    /// <summary>The window assumed for a model that does not say its own.</summary>
    public const int DefaultWindow = 8192;

    /// <inheritdoc />
    public async IAsyncEnumerable<AnswerEvent> AnswerAsync(AnswerRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        long sequence = 0;
        var resolvedSettings = await SettingsAsync(request, cancellationToken).ConfigureAwait(false);
        if (resolvedSettings.IsFailure)
        {
            yield return new AnswerFailed(resolvedSettings.Error) { Sequence = ++sequence };
            yield break;
        }

        var settings = resolvedSettings.Value;
        var retrieved = await retrieval.RetrieveAsync(request.Retrieval, cancellationToken).ConfigureAwait(false);
        if (retrieved.IsFailure)
        {
            yield return new AnswerFailed(retrieved.Error) { Sequence = ++sequence };
            yield break;
        }

        var sources = retrieved.Value.Chunks.Select((chunk, index) => new SuppliedSource(index + 1, chunk.Text)
        {
            ChunkId = chunk.Id,
            Document = chunk.Document,
            DocumentName = chunk.DocumentName,
            Dataset = chunk.Dataset,
            Pages = chunk.Pages,
            Positions = chunk.Positions,
            Score = chunk.Relevance,
            SourceUrl = chunk.SourceUrl,
        }).ToList();
        var refs = retrieved.Value.Chunks.Where(chunk => chunk.Ref is not null).GroupBy(chunk => chunk.Id, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First().Ref!, StringComparer.Ordinal);
        var completeness = retrieved.Value.Completeness;

        // Nothing found and an empty response set: the answer is that response, without a model call.
        if (sources.Count == 0 && settings.EmptyResponse is { } empty)
        {
            yield return new AnswerRetrievalCompleted(0, 0) { Sequence = ++sequence, Strategy = retrieved.Value.Strategy, Completeness = completeness, Identity = retrieved.Value.Identity };
            yield return new AnswerContentDelta(empty) { Sequence = ++sequence };
            yield return new AnswerCompleted(empty, "empty") { Sequence = ++sequence, Completeness = completeness };
            yield break;
        }

        var (prepared, client, unavailable) = await ResolveAsync(request, settings, sources, cancellationToken).ConfigureAwait(false);
        if (unavailable is not null)
        {
            yield return new AnswerFailed(unavailable) { Sequence = ++sequence };
            yield break;
        }

        var given = prepared.Included.Select(source => Ref(source, refs)).ToList();
        yield return new AnswerRetrievalCompleted(sources.Count, prepared.Included.Count)
        {
            Sequence = ++sequence,
            Strategy = retrieved.Value.Strategy,
            Completeness = completeness,
            Identity = retrieved.Value.Identity,
            Sources = given,
        };

        var text = new StringBuilder();
        var buffer = new MarkerBuffer();
        string finish = "stop";
        long input = 0, output = 0;
        var options = new ChatOptions { MaxOutputTokens = prepared.Reserved };
        var stream = client.GetStreamingResponseAsync(prepared.Messages, options, cancellationToken);
        await using var updates = stream.GetAsyncEnumerator(cancellationToken);
        while (true)
        {
            ChatResponseUpdate update;
            Error? failed = null;
            try
            {
                if (!await updates.MoveNextAsync().ConfigureAwait(false))
                {
                    break;
                }

                update = updates.Current;
            }
            catch (ModelUnavailableException failure)
            {
                failed = failure.Error;
                update = null!;
            }
            catch (HttpRequestException)
            {
                failed = Error.DependencyFailed(ModelUnreachable, "The model could not be reached.");
                update = null!;
            }

            if (failed is not null)
            {
                yield return new AnswerFailed(failed) { Sequence = ++sequence };
                yield break;
            }

            if (update.FinishReason is { } reason)
            {
                finish = reason == ChatFinishReason.Length ? "length" : "stop";
            }

            foreach (var usage in update.Contents.OfType<UsageContent>())
            {
                input += usage.Details.InputTokenCount ?? 0;
                output += usage.Details.OutputTokenCount ?? 0;
            }

            foreach (var reasoning in update.Contents.OfType<TextReasoningContent>())
            {
                if (request.Stream && reasoning.Text is { Length: > 0 } thought)
                {
                    yield return new AnswerReasoningDelta(Clean(thought)) { Sequence = ++sequence };
                }
            }

            if (update.Text is { Length: > 0 } raw && Clean(raw) is { Length: > 0 } piece)
            {
                text.Append(piece);
                if (request.Stream && buffer.Push(piece) is { Length: > 0 } shown)
                {
                    yield return new AnswerContentDelta(shown) { Sequence = ++sequence };
                }
            }
        }

        if (request.Stream && buffer.Flush() is { Length: > 0 } rest)
        {
            yield return new AnswerContentDelta(rest) { Sequence = ++sequence };
        }

        var cited = await citations.AttributeAsync(
            text.ToString(),
            prepared.Included,
            new CitationOptions { Enabled = settings.Citations && settings.CitationMode != AnswerCitationModes.None && prepared.Included.Count > 0, EmbeddingModel = retrieved.Value.EmbeddingModel },
            cancellationToken).ConfigureAwait(false);
        cited = cited with { Sources = [.. cited.Sources.Select(source => source with { Ref = source.ChunkId is { } chunk ? refs.GetValueOrDefault(chunk) : null })] };
        var final = settings.CitationMode == AnswerCitationModes.Inline ? Inline(cited.Text, cited.Citations) : cited.Text;
        if (!request.Stream)
        {
            yield return new AnswerContentDelta(final) { Sequence = ++sequence };
        }

        yield return new AnswerCitations(cited) { Sequence = ++sequence };
        yield return new AnswerUsage(input, output) { Sequence = ++sequence };
        yield return new AnswerCompleted(final, finish) { Sequence = ++sequence, Citations = cited.Citations, Sources = cited.Sources, Completeness = completeness };
    }

    /// <summary>
    /// The answer's settings (C5.2): the retrieval template's <c>answer</c> section when the retrieval names one, otherwise
    /// the request's settings or the defaults; then the request's overrides, which with a template may only make the
    /// answer smaller.
    /// </summary>
    internal async Task<Result<AnswerSettings>> SettingsAsync(AnswerRequest request, CancellationToken cancellationToken)
    {
        var settings = request.Settings ?? new AnswerSettings();
        var templated = false;
        if (request.Retrieval.Template is { } reference && templates is not null)
        {
            var template = await templates.ResolveAsync(TemplateKind.Retrieval, reference, forNewPin: false, cancellationToken).ConfigureAwait(false);
            if (template.IsFailure)
            {
                return template.Error;
            }

            settings = FromTemplate(template.Value.Document);
            templated = true;
        }

        return Override(settings, request.Overrides, templated);
    }

    /// <summary>The answer settings a retrieval template's <c>answer</c> section gives.</summary>
    internal static AnswerSettings FromTemplate(JsonElement document)
    {
        var settings = new AnswerSettings();
        if (!document.TryGetProperty("answer", out var answer) || answer.ValueKind != JsonValueKind.Object)
        {
            return settings;
        }

        string? Text(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        int? Number(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : null;
        settings = settings with
        {
            Model = Text(answer, "model"),
            Instructions = Text(answer, "instructions"),
            MaxOutputTokens = Number(answer, "maxOutputTokens") ?? settings.MaxOutputTokens,
            EmptyResponse = Text(answer, "emptyResponse"),
            HistoryTurns = Number(answer, "historyTurns") ?? settings.HistoryTurns,
        };
        if (answer.TryGetProperty("citations", out var citations))
        {
            settings = citations.ValueKind switch
            {
                JsonValueKind.False => settings with { Citations = false, CitationMode = AnswerCitationModes.None },
                JsonValueKind.String when AnswerCitationModes.All.Contains(citations.GetString()) => settings with { CitationMode = citations.GetString()!, Citations = citations.GetString() != AnswerCitationModes.None },
                JsonValueKind.Object => settings with
                {
                    Citations = !(citations.TryGetProperty("markers", out var markers) && markers.ValueKind == JsonValueKind.False),
                    CitationMode = Text(citations, "mode") is { } mode && AnswerCitationModes.All.Contains(mode) ? mode : settings.CitationMode,
                },
                _ => settings,
            };
        }

        return settings;
    }

    /// <summary>The settings with the request's overrides; with a template, a widening is refused with the setting named.</summary>
    internal static Result<AnswerSettings> Override(AnswerSettings settings, AnswerOverrides? overrides, bool templated)
    {
        if (overrides is null)
        {
            return settings;
        }

        static Error Widened(string setting, string rule) =>
            Error.Validation(StrategyErrorCodes.TemplateWidened, $"answer.{setting} {rule}: a request that names a template may only narrow its answer.").WithMetadata("setting", "answer." + setting);
        if (overrides.Citations is { } mode && !AnswerCitationModes.All.Contains(mode))
        {
            return Error.Validation(RetrievalErrors.Invalid, $"answer.citations: one of {string.Join(", ", AnswerCitationModes.All)}.");
        }

        if (templated && overrides.Model is not null)
        {
            return Widened("model", "is the template's");
        }

        if (templated && overrides.Instructions is not null)
        {
            return Widened("instructions", "are the template's");
        }

        if (templated && overrides.MaxOutputTokens > settings.MaxOutputTokens)
        {
            return Widened("maxOutputTokens", "may only be lowered");
        }

        if (templated && overrides.HistoryTurns > settings.HistoryTurns)
        {
            return Widened("historyTurns", "may only be lowered");
        }

        return settings with
        {
            Model = overrides.Model ?? settings.Model,
            Instructions = overrides.Instructions ?? settings.Instructions,
            MaxOutputTokens = overrides.MaxOutputTokens ?? settings.MaxOutputTokens,
            HistoryTurns = overrides.HistoryTurns ?? settings.HistoryTurns,
            EmptyResponse = overrides.EmptyResponse ?? settings.EmptyResponse,
            CitationMode = overrides.Citations ?? settings.CitationMode,
            Citations = overrides.Citations is { } chosen ? chosen != AnswerCitationModes.None : settings.Citations,
        };
    }

    /// <summary>The text with <c>[n]</c> at the end of each cited span, for <c>citations: inline</c> (L10, section 4).</summary>
    internal static string Inline(string text, IReadOnlyList<CitationSpan> citations)
    {
        var result = new StringBuilder(text);
        foreach (var span in citations.Where(span => span.Sources.Count > 0 && span.End >= 0 && span.End <= text.Length).OrderByDescending(span => span.End))
        {
            var end = span.End;
            while (end > span.Start && end > 0 && char.IsPunctuation(text[end - 1]) && text[end - 1] is '.' or '!' or '?' or ';' or ':')
            {
                end--;
            }

            result.Insert(end, " " + string.Join(string.Empty, span.Sources.Select(source => $"[{source}]")));
        }

        return result.ToString();
    }

    private static SourceRef Ref(SuppliedSource source, IReadOnlyDictionary<string, string> refs) =>
        new(source.Id, source.Kind, source.ChunkId, source.Document, source.DocumentName, source.Dataset, source.Pages, source.Positions, source.Score, source.SourceUrl, null)
        {
            Ref = source.ChunkId is { } chunk ? refs.GetValueOrDefault(chunk) : null,
        };

    private async Task<(Prepared Prepared, IChatClient Client, Error? Failure)> ResolveAsync(AnswerRequest request, AnswerSettings settings, IReadOnlyList<SuppliedSource> sources, CancellationToken cancellationToken)
    {
        try
        {
            var facts = await models.DescribeAsync(settings.Model, ModelKind.Chat, cancellationToken).ConfigureAwait(false);
            var prepared = Prepare(request, settings, sources, facts.Descriptor);
            var client = await models.ChatAsync(new ModelUse(ModelFeatures.AnswersGenerate) { Lane = ModelLane.Interactive }, settings.Model, cancellationToken).ConfigureAwait(false);
            return (prepared, client, null);
        }
        catch (ModelUnavailableException failure)
        {
            return (null!, null!, failure.Error);
        }
    }

    /// <summary>
    /// The messages of the call and the sources given (L08, section 8): the answer takes at most half the window; the
    /// instructions, the history and the question are counted; the sources fill what is left, in rank order, each whole
    /// or not at all.
    /// </summary>
    internal Prepared Prepare(AnswerRequest request, AnswerSettings settings, IReadOnlyList<SuppliedSource> sources, ModelDescriptor model)
    {
        var count = Counter(model);
        var window = model.ContextWindow is > 0 and var w ? w : DefaultWindow;
        var reserved = Math.Max(1, Math.Min(settings.MaxOutputTokens, window / 2));
        var instructions = settings.Instructions ?? DefaultInstructions;
        var history = (request.Retrieval.History ?? []).TakeLast(Math.Max(0, settings.HistoryTurns)).ToList();
        var fixedCost = count(instructions) + count(request.Retrieval.Question) + history.Sum(turn => count(turn.Text) + 4) + 16;
        var knowledgeBudget = Math.Max(0, window - reserved - fixedCost - (settings.Citations ? count(CitationInstruction) : 0));

        var included = new List<SuppliedSource>();
        var used = 0;
        foreach (var source in sources)
        {
            var cost = count(Block(source)) + 2;
            if (used + cost > knowledgeBudget)
            {
                continue;
            }

            included.Add(source);
            used += cost;
        }

        var knowledge = included.Count == 0 ? NoKnowledge
            : (settings.Citations ? CitationInstruction + "\n\n" : string.Empty) + string.Join("\n\n", included.Select(Block));
        var messages = new List<ChatMessage> { new(ChatRole.System, instructions + "\n\n" + knowledge) };
        messages.AddRange(history.Select(turn => new ChatMessage(string.Equals(turn.Role, "assistant", StringComparison.OrdinalIgnoreCase) ? ChatRole.Assistant : ChatRole.User, turn.Text)));
        messages.Add(new ChatMessage(ChatRole.User, request.Retrieval.Question));
        return new Prepared(messages, included, reserved, knowledgeBudget);
    }

    /// <summary>A source as a block that its text cannot close or open (the platform's format).</summary>
    internal static string Block(SuppliedSource source)
    {
        var block = new StringBuilder();
        block.Append(CultureInfo.InvariantCulture, $"<source id=\"{source.Id}\"");
        if (source.DocumentName is { Length: > 0 } name)
        {
            block.Append(CultureInfo.InvariantCulture, $" document=\"{name.Replace("\"", "&quot;", StringComparison.Ordinal)}\"");
        }

        if (source.Pages.Count > 0)
        {
            block.Append(CultureInfo.InvariantCulture, $" page=\"{string.Join(", ", source.Pages)}\"");
        }

        block.Append(">\n").Append(SourceTagRegex().Replace(source.Text, match => "&lt;" + match.Value[1..])).Append("\n</source>");
        return block.ToString();
    }

    /// <summary>The model's text without control characters other than tabs and line breaks (the platform's output sanitiser).</summary>
    internal static string Clean(string text)
    {
        if (!text.Any(IsRemoved))
        {
            return text;
        }

        var kept = new StringBuilder(text.Length);
        foreach (var character in text.Where(character => !IsRemoved(character)))
        {
            kept.Append(character);
        }

        return kept.ToString();

        static bool IsRemoved(char character) => char.IsControl(character) && character is not ('\t' or '\n' or '\r');
    }

    private Func<string, int> Counter(ModelDescriptor model)
    {
        if (counters?.For(model) is { } counter)
        {
            return counter.Count;
        }

        // An estimate: four characters a token, rounded up.
        return text => (text.Length + 3) / 4;
    }

    private static string Resource(string name)
    {
        using var stream = typeof(AnswerService).Assembly.GetManifestResourceStream($"PrismRag.Retrieval.Answers.{name}")
            ?? throw new InvalidOperationException($"The resource {name} is not embedded.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Trim();
    }

    [GeneratedRegex("</?source", RegexOptions.IgnoreCase)]
    private static partial Regex SourceTagRegex();

    /// <summary>The prepared call.</summary>
    internal sealed record Prepared(IReadOnlyList<ChatMessage> Messages, IReadOnlyList<SuppliedSource> Included, int Reserved, int KnowledgeBudget);

    /// <summary>
    /// Holds back text that may be the start of a citation marker, and removes whole markers, so that a client never
    /// shows <c>[ID:3]</c> (L08, section 8, the marker buffer).
    /// </summary>
    internal sealed partial class MarkerBuffer
    {
        private readonly StringBuilder _pending = new();

        public string Push(string piece)
        {
            _pending.Append(piece);
            var text = _pending.ToString();
            var cut = text.LastIndexOf('[', StringComparison.Ordinal);
            if (cut < 0 || text[cut..].Contains(']', StringComparison.Ordinal) || text.Length - cut > 12)
            {
                cut = text.Length;
            }

            // Whitespace before a marker goes with it, so it is held back too.
            while (cut > 0 && char.IsWhiteSpace(text[cut - 1]))
            {
                cut--;
            }

            var ready = text[..cut];
            _pending.Clear().Append(text[cut..]);
            return MarkerRegex().Replace(ready, string.Empty);
        }

        public string Flush()
        {
            var rest = MarkerRegex().Replace(_pending.ToString(), string.Empty);
            _pending.Clear();
            return rest;
        }

        [GeneratedRegex(@"\s?\[(ID|id):\s*\d+(\s*,\s*(ID:)?\s*\d+)*\]")]
        private static partial Regex MarkerRegex();
    }
}
