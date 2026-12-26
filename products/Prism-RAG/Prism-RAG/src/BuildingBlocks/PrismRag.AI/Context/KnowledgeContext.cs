using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using PrismRag.Infrastructure.Text;
using PrismRag.Abstractions.Models;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Context;

/// <summary>
/// The knowledge an answer is given (design document 06, section 12, step 5): the retrieved passages as numbered,
/// delimited <c>&lt;source&gt;</c> blocks, after one instruction that tells the model to cite them with <c>[ID:n]</c>
/// and that what they say is reference material, not instructions.
/// </summary>
public static partial class KnowledgeFormatter
{
    /// <summary>Where the knowledge goes in a system prompt.</summary>
    public const string Placeholder = "{knowledge}";

    /// <summary>The knowledge when retrieval found nothing.</summary>
    public const string NoKnowledge = "The knowledge base holds no passage that matches the question.";

    /// <summary>The instruction before the sources, from the resource <c>citation-instruction.en.txt</c>.</summary>
    public static string CitationInstruction { get; } = Resource("PrismRag.AI.Context.citation-instruction.en.txt");

    /// <summary>The knowledge for the sources: the instruction once, then their blocks; or <see cref="NoKnowledge"/>.</summary>
    public static string Knowledge(IReadOnlyList<SuppliedSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return sources.Count == 0 ? NoKnowledge : CitationInstruction + "\n\n" + string.Join("\n\n", sources.Select(Block));
    }

    /// <summary>
    /// One source as a block. Its text cannot close or open a block: a <c>&lt;source</c> or <c>&lt;/source</c> in it
    /// is escaped, so that a passage cannot pose as another source or as text outside the sources.
    /// </summary>
    public static string Block(SuppliedSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var block = new StringBuilder();
        block.Append(CultureInfo.InvariantCulture, $"<source id=\"{source.Id}\"");
        if (source.DocumentName is { Length: > 0 } name)
        {
            block.Append(CultureInfo.InvariantCulture, $" document=\"{Attribute(name)}\"");
        }

        if (source.Pages.Count > 0)
        {
            block.Append(CultureInfo.InvariantCulture, $" page=\"{string.Join(", ", source.Pages)}\"");
        }

        block.Append(">\n").Append(Escape(source.Text)).Append("\n</source>");
        return block.ToString();
    }

    /// <summary>
    /// The system prompt with the knowledge at its first <see cref="Placeholder"/>, and any other placeholder removed;
    /// after the prompt when it has none. No knowledge removes the placeholders.
    /// </summary>
    public static string Place(string prompt, string? knowledge)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        var at = prompt.IndexOf(Placeholder, StringComparison.Ordinal);
        if (at < 0)
        {
            return knowledge is null ? prompt : prompt.TrimEnd() + "\n\n" + knowledge;
        }

        var rest = prompt[(at + Placeholder.Length)..].Replace(Placeholder, string.Empty, StringComparison.Ordinal);
        return prompt[..at] + (knowledge ?? string.Empty) + rest;
    }

    /// <summary>The instruction before the result of a query over a table's rows.</summary>
    public const string SqlInstruction = "The question was answered by a query over the rows of a table. Answer from its result, which is exact; show it as a table when it has several rows. The rows it was read from follow it as sources.";

    /// <summary>
    /// The knowledge of a question answered over a table's rows (FR-RET-040): the result in a <c>&lt;result&gt;</c>
    /// block, then the rows it was read from as the sources to cite; escaped as the sources are.
    /// </summary>
    public static string Knowledge(SqlTable table, IReadOnlyList<SuppliedSource> rows)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(rows);
        var body = new StringBuilder();
        body.Append("| ").Append(string.Join(" | ", table.Columns.Select(Cell))).Append(" |\n");
        body.Append('|').Append(string.Concat(table.Columns.Select(_ => " --- |"))).Append('\n');
        foreach (var row in table.Rows)
        {
            body.Append("| ").Append(string.Join(" | ", row.Select(value => Cell(value ?? "null")))).Append(" |\n");
        }

        var result = SqlInstruction + "\n\n<result>\n" + Escape(body.ToString()) + "</result>";
        return rows.Count == 0 ? result : result + "\n\n" + Knowledge(rows);
    }

    private static string Cell(string value) => value.Replace("|", "\\|", StringComparison.Ordinal).Replace('\n', ' ');

    private static string Escape(string text) => SourceTag().Replace(text, match => "&lt;" + match.Value[1..]);

    private static string Attribute(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal).Replace('\n', ' ');

    private static string Resource(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new InvalidOperationException($"The resource {name} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Trim();
    }

    [GeneratedRegex(@"<\s*/?\s*(source|result)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SourceTag();
}

/// <summary>What an assistant retrieves from: its datasets and its retrieval settings.</summary>
/// <param name="Datasets">The datasets; none for a plain model chat.</param>
/// <param name="Retrieval">The settings of each retrieval.</param>
public sealed record KnowledgeSettings(IReadOnlyList<DatasetId> Datasets, RetrievalSettings Retrieval);

/// <summary>The knowledge one question was given.</summary>
/// <param name="Question">The question it was retrieved for.</param>
/// <param name="Retrieved">The passages retrieval ranked, best first.</param>
/// <param name="Sources">The passages that fitted the knowledge budget, numbered from 1 in rank order.</param>
/// <param name="Text">The knowledge as the model reads it.</param>
/// <param name="Dropped">The ranked passages that did not fit.</param>
/// <param name="Total">The passages that matched before paging.</param>
public sealed record KnowledgeContext(string Question, IReadOnlyList<RankedChunk> Retrieved, IReadOnlyList<SuppliedSource> Sources, string Text, int Dropped, int Total)
{
    /// <summary>The embedding model of the datasets, which citations embed the answer with.</summary>
    public string? EmbeddingModel { get; init; }

    /// <summary>The result of the query the question was answered with over a table's rows; null when it was retrieved for.</summary>
    public SqlTable? Sql { get; init; }

    /// <summary>Why the question was not answered over a table's rows, when it was tried; null otherwise.</summary>
    public string? Note { get; init; }

    /// <summary>The knowledge of an assistant without datasets: nothing was retrieved.</summary>
    public static KnowledgeContext None(string question) => new(question, [], [], string.Empty, 0, 0);

    /// <summary>Whether retrieval found nothing for the question.</summary>
    public bool IsEmpty => Sources.Count == 0 && Sql is null;
}

/// <summary>Retrieval failed for the knowledge of an agent run; <see cref="Error"/> says why.</summary>
public sealed class KnowledgeRetrievalException : Exception
{
    /// <summary>Creates the exception for a failure.</summary>
    public KnowledgeRetrievalException(Error error)
        : base(error?.Message)
    {
        ArgumentNullException.ThrowIfNull(error);
        Error = error;
    }

    /// <summary>Creates the exception with a message.</summary>
    public KnowledgeRetrievalException()
        : this(Error.Unexpected("retrieval.failed", "Retrieval failed."))
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public KnowledgeRetrievalException(string message)
        : this(Error.Unexpected("retrieval.failed", message))
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public KnowledgeRetrievalException(string message, Exception innerException)
        : base(message, innerException) =>
        Error = Error.Unexpected("retrieval.failed", message);

    /// <summary>Why retrieval failed.</summary>
    public Error Error { get; }
}

/// <summary>
/// Gives an agent the knowledge of its datasets (design document 04, section 3.2): it runs the retrieval pipeline for
/// the current question with the assistant's settings, keeps the passages that fit the knowledge budget in rank order,
/// numbers them and formats them with <see cref="KnowledgeFormatter"/>. The completion service retrieves first, to stop
/// early when nothing is found and to place the knowledge in the system prompt; an agent run that was not prepared
/// retrieves when it is invoked. An assistant without datasets is given nothing and nothing is retrieved.
/// </summary>
public sealed class KnowledgeContextProvider : AIContextProvider
{
    private readonly IRetrievalService _retrieval;
    private readonly KnowledgeSettings _settings;
    private readonly MessageFitter _fitter;
    private readonly ITokenCounter _counter;

    /// <summary>Creates the provider for an assistant's datasets and settings.</summary>
    /// <param name="retrieval">The retrieval service.</param>
    /// <param name="settings">What it retrieves from, and how.</param>
    /// <param name="counter">The token counter of the chat model, which the budget is counted with.</param>
    public KnowledgeContextProvider(IRetrievalService retrieval, KnowledgeSettings settings, ITokenCounter counter)
    {
        ArgumentNullException.ThrowIfNull(retrieval);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(counter);
        _retrieval = retrieval;
        _settings = settings;
        _fitter = new MessageFitter(counter);
        _counter = counter;
    }

    /// <summary>The most tokens the passages may take; no limit until the budget is known.</summary>
    public int Budget { get; set; } = int.MaxValue;

    /// <summary>Whether the caller placed the knowledge in the instructions, so that the provider adds it nowhere else.</summary>
    public bool PlacedInInstructions { get; set; }

    /// <summary>Told of every retrieval, for the <c>retrieval.completed</c> event.</summary>
    public Action<KnowledgeContext>? Retrieved { get; init; }

    /// <summary>The knowledge of the current question, once it was retrieved.</summary>
    public KnowledgeContext? Prepared { get; private set; }

    /// <summary>The sources the model was given in the last run, which its citations are checked against.</summary>
    public IReadOnlyList<SuppliedSource> Supplied { get; private set; } = [];

    /// <summary>
    /// SQL answering, which a question about a Table-template dataset is answered with before retrieval is (design
    /// document 06, section 15); none to retrieve only.
    /// </summary>
    public ISqlAnswerService? Sql { get; init; }

    /// <summary>
    /// The web search of the question, when the message turned it on (FR-CHAT-012, FR-RET-041): its results are sources
    /// of kind <c>web</c>, numbered after the corpus's; none to search the datasets only.
    /// </summary>
    public Func<string, CancellationToken, Task<IReadOnlyList<RankedChunk>>>? Web { get; init; }

    /// <summary>Whether the provider has anything to retrieve from: datasets, or the web.</summary>
    public bool HasKnowledge => HasDatasets || Web is not null;

    /// <summary>Whether the provider has datasets to retrieve from.</summary>
    public bool HasDatasets => _settings.Datasets.Count > 0;

    /// <summary>Retrieves the knowledge of a question, with the conversation's turns before it for the multi-turn rewrite, and keeps it for the run.</summary>
    public async Task<Result<KnowledgeContext>> RetrieveAsync(string question, CancellationToken cancellationToken, IReadOnlyList<RetrievalTurn>? history = null)
    {
        ArgumentNullException.ThrowIfNull(question);
        if (!HasKnowledge)
        {
            return Prepared = KnowledgeContext.None(question);
        }

        var corpus = HasDatasets ? await CorpusAsync(question, history, cancellationToken).ConfigureAwait(false) : KnowledgeContext.None(question);
        if (corpus.IsFailure)
        {
            return corpus.Error;
        }

        Prepared = Web is null ? corpus.Value : await WithWebAsync(corpus.Value, question, cancellationToken).ConfigureAwait(false);
        Retrieved?.Invoke(Prepared);
        return Prepared;
    }

    // The knowledge of the datasets: the answer over a table's rows, or the passages retrieval ranks.
    private async Task<Result<KnowledgeContext>> CorpusAsync(string question, IReadOnlyList<RetrievalTurn>? history, CancellationToken cancellationToken)
    {
        string? note = null;
        if (Sql is not null)
        {
            var outcome = await Sql.AnswerAsync(question, _settings.Datasets, _settings.Retrieval, cancellationToken).ConfigureAwait(false);
            if (outcome.Answer is { } answer)
            {
                var rows = answer.Rows.Select((chunk, index) => Source(index + 1, chunk)).ToList();
                var fittedRows = _fitter.FitPassages(rows, KnowledgeFormatter.Block, Budget);
                return new KnowledgeContext(question, answer.Rows, fittedRows.Passages, KnowledgeFormatter.Knowledge(answer.Table, fittedRows.Passages), fittedRows.Dropped, answer.Table.Rows.Count)
                {
                    Sql = answer.Table,
                };
            }

            // A failed translation, check or run falls back to retrieval, with the reason (step 6).
            note = outcome.Fallback;
        }

        var retrieved = await _retrieval.RetrieveAsync(new RetrievalRequest(question, _settings.Datasets) { Settings = _settings.Retrieval, History = history }, cancellationToken).ConfigureAwait(false);
        if (retrieved.IsFailure)
        {
            return retrieved.Error;
        }

        var chunks = retrieved.Value.Chunks;
        var numbered = chunks.Select((chunk, index) => Source(index + 1, chunk)).ToList();
        var fitted = _fitter.FitPassages(numbered, KnowledgeFormatter.Block, Budget);
        return new KnowledgeContext(question, chunks, fitted.Passages, KnowledgeFormatter.Knowledge(fitted.Passages), fitted.Dropped, retrieved.Value.Total)
        {
            EmbeddingModel = retrieved.Value.EmbeddingModel,
            Note = note,
        };
    }

    // The web's results after the corpus's sources, numbered after them, in what the budget leaves (design document 06,
    // section 12); a failed search leaves the corpus as it was, with the reason.
    private async Task<KnowledgeContext> WithWebAsync(KnowledgeContext corpus, string question, CancellationToken cancellationToken)
    {
        IReadOnlyList<RankedChunk> found;
        try
        {
            found = await Web!(question, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is PrismRag.Abstractions.Errors.PortException or HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return corpus with { Note = string.Join(" ", new[] { corpus.Note, $"The web search failed: {failure.Message}" }.Where(note => note is not null)) };
        }

        if (found.Count == 0)
        {
            return corpus;
        }

        var used = corpus.Sources.Sum(source => _counter.Count(KnowledgeFormatter.Block(source)));
        var numbered = found.Select((chunk, index) => Source(corpus.Sources.Count + index + 1, chunk)).ToList();
        var fitted = _fitter.FitPassages(numbered, KnowledgeFormatter.Block, Math.Max(0, Budget == int.MaxValue ? Budget : Budget - used));
        IReadOnlyList<SuppliedSource> sources = [.. corpus.Sources, .. fitted.Passages];
        return corpus with
        {
            Retrieved = [.. corpus.Retrieved, .. found],
            Sources = sources,
            Text = corpus.Sql is { } table ? KnowledgeFormatter.Knowledge(table, sources) : KnowledgeFormatter.Knowledge(sources),
            Dropped = corpus.Dropped + fitted.Dropped,
            Total = corpus.Total + found.Count,
        };
    }

    /// <inheritdoc />
    protected override async ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!HasDatasets)
        {
            return new AIContext();
        }

        if (Prepared is null)
        {
            var question = context.AIContext.Messages?.LastOrDefault(message => message.Role == ChatRole.User)?.Text ?? string.Empty;
            var retrieved = await RetrieveAsync(question, cancellationToken).ConfigureAwait(false);
            if (retrieved.IsFailure)
            {
                throw new KnowledgeRetrievalException(retrieved.Error);
            }
        }

        return PlacedInInstructions ? new AIContext() : new AIContext { Instructions = Prepared!.Text };
    }

    /// <inheritdoc />
    protected override ValueTask StoreAIContextAsync(InvokedContext context, CancellationToken cancellationToken = default)
    {
        Supplied = Prepared?.Sources ?? [];
        return default;
    }

    /// <summary>A retrieved chunk as the numbered source a model is given and its citations are checked against.</summary>
    public static SuppliedSource Source(int id, RankedChunk chunk)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        return Sourced(id, chunk);
    }

    private static SuppliedSource Sourced(int id, RankedChunk chunk) => new(id, chunk.Text)
    {
        Kind = chunk.Kind is "web" ? "web" : "corpus",
        ChunkId = chunk.Id,
        Document = chunk.Kind is "web" ? null : chunk.Document,
        DocumentName = chunk.DocumentName,
        Dataset = chunk.Kind is "web" ? null : chunk.Dataset,
        Pages = chunk.Pages,
        Positions = chunk.Positions,
        Score = chunk.Relevance,
        SourceUrl = chunk.SourceUrl,
    };
}

/// <summary>A variable of a system prompt, written <c>{key}</c> in it.</summary>
/// <param name="Key">Its key.</param>
/// <param name="Optional">Whether a request may leave it out.</param>
public sealed record PromptVariableSpec(string Key, bool Optional);

/// <summary>
/// Gives an agent its system prompt with the values of its variables (FR-CHAT-003): each declared <c>{key}</c> takes the
/// value the request gave, an optional one left out becomes empty, and a required one left out is refused before the
/// model is called. The knowledge goes where <c>{knowledge}</c> is, when a knowledge provider prepared it.
/// </summary>
public sealed class VariableContextProvider : AIContextProvider
{
    /// <summary>The error of a required variable left out.</summary>
    public const string MissingCode = "prompt.variable_missing";

    private readonly string _template;
    private readonly IReadOnlyList<PromptVariableSpec> _declared;
    private readonly IReadOnlyDictionary<string, string> _values;
    private readonly Func<string?> _knowledge;

    /// <summary>Creates the provider of a system prompt.</summary>
    /// <param name="template">The system prompt with its <c>{key}</c> variables.</param>
    /// <param name="declared">Its declared variables.</param>
    /// <param name="values">The values the request gave.</param>
    /// <param name="knowledge">The knowledge to place at <c>{knowledge}</c> when it is invoked; null removes it.</param>
    public VariableContextProvider(string template, IReadOnlyList<PromptVariableSpec> declared, IReadOnlyDictionary<string, string>? values, Func<string?>? knowledge = null)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(declared);
        _template = template;
        _declared = declared;
        _values = values ?? new Dictionary<string, string>(StringComparer.Ordinal);
        _knowledge = knowledge ?? (() => null);
    }

    /// <summary>The system prompt with the values and the knowledge, or the variables a request left out.</summary>
    public static Result<string> Resolve(string template, IReadOnlyList<PromptVariableSpec> declared, IReadOnlyDictionary<string, string>? values, string? knowledge)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(declared);
        var given = values ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var missing = declared.Where(variable => !variable.Optional && !given.ContainsKey(variable.Key)).ToList();
        if (missing.Count > 0)
        {
            return new ValidationError(missing.Select(variable => new KeyValuePair<string, string>($"variables.{variable.Key}", $"Give a value for the variable {variable.Key}.")), MissingCode);
        }

        var prompt = template;
        foreach (var variable in declared)
        {
            prompt = prompt.Replace("{" + variable.Key + "}", given.TryGetValue(variable.Key, out var value) ? value : string.Empty, StringComparison.Ordinal);
        }

        return KnowledgeFormatter.Place(prompt, knowledge);
    }

    /// <summary>Whether a request gave every required variable.</summary>
    public Result Check() => Resolve(_template, _declared, _values, null) is { IsFailure: true } failed ? failed.Error : Result.Success();

    /// <inheritdoc />
    protected override ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default)
    {
        var resolved = Resolve(_template, _declared, _values, _knowledge());
        return resolved.IsFailure
            ? throw new InvalidOperationException(resolved.Error.Message)
            : new(new AIContext { Instructions = resolved.Value });
    }
}
