using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.AI.Agents;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Tools.Retrieval;

/// <summary>The names of the agentic retrieval tools (design document 06, section 14.1).</summary>
public static class AgenticToolNames
{
    /// <summary>Regular-expression search.</summary>
    public const string Grep = "grep_chunks";

    /// <summary>Keyword-only search.</summary>
    public const string Keyword = "search_keyword_chunks";

    /// <summary>Vector-only search.</summary>
    public const string Semantic = "search_semantic_chunks";

    /// <summary>Search of document metadata.</summary>
    public const string Metadata = "search_metadata";

    /// <summary>Chunks of a document with their neighbours.</summary>
    public const string List = "list_chunks";

    /// <summary>A note to plan with.</summary>
    public const string Think = "think";

    /// <summary>A calculation.</summary>
    public const string Script = "run_script";
}

/// <summary>
/// The opaque handles the tools show a model instead of identifiers: <c>d1</c>, <c>d2</c>… for documents, and for chunks
/// the numbers of the run's citation registry, which are also what the model cites.
/// </summary>
public sealed class AgenticHandles
{
    private readonly Lock _gate = new();
    private readonly Dictionary<DocumentId, string> _handles = [];
    private readonly Dictionary<string, DocumentId> _documents = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The handle of a document, given the first time it is asked for.</summary>
    public string Of(DocumentId document)
    {
        lock (_gate)
        {
            if (!_handles.TryGetValue(document, out var handle))
            {
                handle = $"d{(_handles.Count + 1).ToString(CultureInfo.InvariantCulture)}";
                _handles[document] = handle;
                _documents[handle] = document;
            }

            return handle;
        }
    }

    /// <summary>The document a handle names, or null when no tool gave it.</summary>
    public DocumentId? Find(string? handle)
    {
        lock (_gate)
        {
            return handle is not null && _documents.TryGetValue(handle.Trim(), out var document) ? document : null;
        }
    }
}

/// <summary>A condition on document metadata, as a model gives it to <c>search_metadata</c>.</summary>
/// <param name="Key">The metadata field.</param>
/// <param name="Operator">One of <c>=</c>, <c>≠</c>, <c>&gt;</c>, <c>&lt;</c>, <c>≥</c>, <c>≤</c>, <c>contains</c>, <c>not contains</c>, <c>start with</c>, <c>end with</c>, <c>empty</c>, <c>not empty</c>.</param>
/// <param name="Value">The value to compare with; none for <c>empty</c> and <c>not empty</c>.</param>
public sealed record MetadataConditionArgument(string Key, string Operator, JsonElement? Value = null);

/// <summary>
/// Writes what the tools return as compact text a model reads well: each passage under its <c>[ref=n]</c> handle with
/// its document's name and handle, its page and its position, and nothing the platform uses internally.
/// </summary>
public static class ToolOutputFormatter
{
    /// <summary>Passages found by a search, with their snippets.</summary>
    public static string Passages(IReadOnlyList<(SuppliedSource Source, ChunkHit Hit)> passages, AgenticHandles handles, string none)
    {
        ArgumentNullException.ThrowIfNull(passages);
        ArgumentNullException.ThrowIfNull(handles);
        if (passages.Count == 0)
        {
            return none;
        }

        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{passages.Count} passage{(passages.Count == 1 ? string.Empty : "s")}:\n");
        foreach (var (source, hit) in passages)
        {
            text.Append(Header(source, hit, handles)).Append('\n').Append(hit.Snippet).Append("\n\n");
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>The chunks of a listing in reading order, in full.</summary>
    public static string Listing(ChunkListing listing, IReadOnlyList<SuppliedSource> sources, AgenticHandles handles, IReadOnlyList<string> notes)
    {
        ArgumentNullException.ThrowIfNull(listing);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(handles);
        ArgumentNullException.ThrowIfNull(notes);
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{Name(listing.DocumentName)} (doc {handles.Of(listing.Document)}): doc_chunks_total {listing.Total}; {listing.Chunks.Count} shown in reading order.\n");
        foreach (var note in notes)
        {
            text.Append(note).Append('\n');
        }

        for (var index = 0; index < listing.Chunks.Count; index++)
        {
            text.Append('\n').Append(Header(sources[index], listing.Chunks[index], handles)).Append('\n').Append(listing.Chunks[index].Chunk.Text.Trim()).Append('\n');
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>The documents a metadata search found, without content.</summary>
    public static string Documents(IReadOnlyList<DocumentMatch> documents, AgenticHandles handles)
    {
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(handles);
        if (documents.Count == 0)
        {
            return "No document's metadata matches.";
        }

        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{documents.Count} document{(documents.Count == 1 ? string.Empty : "s")} match; pass their handles as doc_scope or doc_id:\n");
        foreach (var document in documents)
        {
            text.Append(CultureInfo.InvariantCulture, $"doc {handles.Of(document.Document)}: {Name(document.Name)}\n");
        }

        return text.ToString().TrimEnd();
    }

    private static string Header(SuppliedSource source, ChunkHit hit, AgenticHandles handles)
    {
        var pages = hit.Chunk.Pages.Count switch
        {
            0 => string.Empty,
            1 => $" · p. {hit.Chunk.Pages[0].ToString(CultureInfo.InvariantCulture)}",
            _ => $" · pp. {hit.Chunk.Pages.Min().ToString(CultureInfo.InvariantCulture)}–{hit.Chunk.Pages.Max().ToString(CultureInfo.InvariantCulture)}",
        };
        return $"[ref={source.Id.ToString(CultureInfo.InvariantCulture)}] {Name(hit.Chunk.DocumentName)} · doc {handles.Of(hit.Chunk.Document)}{pages} · chunk {(hit.Ordinal + 1).ToString(CultureInfo.InvariantCulture)}";
    }

    private static string Name(string name) => string.IsNullOrWhiteSpace(name) ? "Untitled document" : name;
}

/// <summary>
/// The agentic retrieval tools over a chunk reader (design document 06, section 14.1). Every passage they return is
/// registered with the run's citations and shown under its number; a wrong call returns a sentence that says what to
/// change, never an exception.
/// </summary>
/// <param name="reader">The reads of chunks, as the run's user may make them.</param>
/// <param name="datasets">The datasets the tools read.</param>
/// <param name="documents">The documents they are confined to, or null.</param>
/// <param name="sources">The run's citation registry.</param>
/// <param name="handles">The handles shown for documents.</param>
public sealed class AgenticTools(IChunkReader reader, IReadOnlyList<DatasetId> datasets, IReadOnlyList<DocumentId>? documents, RunSourceCollector sources, AgenticHandles handles)
{
    /// <summary>The most queries one search takes.</summary>
    public const int MaximumQueries = 5;

    /// <summary>The most chunks one listing names.</summary>
    public const int MaximumChunks = 20;

    /// <summary>How many passages one query of a ranked search returns.</summary>
    public const int PerQuery = 8;

    /// <summary>The most passages a ranked search returns over its queries.</summary>
    public const int MaximumPassages = 20;

    /// <summary>The description of each tool, as the model is given it.</summary>
    public static IReadOnlyDictionary<string, string> Descriptions { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [AgenticToolNames.Grep] = "Finds passages whose text matches a case-insensitive regular expression, in reading order, at most 30. Use it for exact names, codes, numbers and phrases.",
        [AgenticToolNames.Keyword] = "Ranks passages by keyword relevance only. Give one to five keyword queries.",
        [AgenticToolNames.Semantic] = "Ranks passages by meaning only. Give one to five natural-language queries.",
        [AgenticToolNames.Metadata] = "Finds the documents whose metadata meets conditions; returns their handles, not their content.",
        [AgenticToolNames.List] = "Reads passages of one document in full, by their ref numbers, with neighbouring passages, in reading order.",
        [AgenticToolNames.Think] = "Write down a plan or what you have learnt so far. It changes nothing.",
        [AgenticToolNames.Script] = "Runs a short JavaScript calculation and returns what it prints with console.log, and its last value. It cannot read the documents or the network.",
    };

    /// <summary>The JSON schema of each tool's parameters, as the model is given it.</summary>
    public static IReadOnlyDictionary<string, string> Schemas { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [AgenticToolNames.Grep] = """{"type":"object","properties":{"pattern":{"type":"string","description":"A case-insensitive regular expression."},"doc_scope":{"type":"array","items":{"type":"string"},"description":"Document handles (d1, d2…) to search within; every document when absent."}},"required":["pattern"]}""",
        [AgenticToolNames.Keyword] = """{"type":"object","properties":{"queries":{"type":"array","items":{"type":"string"},"minItems":1,"maxItems":5,"description":"One to five keyword queries."},"doc_scope":{"type":"array","items":{"type":"string"},"description":"Document handles (d1, d2…) to search within; every document when absent."}},"required":["queries"]}""",
        [AgenticToolNames.Semantic] = """{"type":"object","properties":{"queries":{"type":"array","items":{"type":"string"},"minItems":1,"maxItems":5,"description":"One to five natural-language queries."},"doc_scope":{"type":"array","items":{"type":"string"},"description":"Document handles (d1, d2…) to search within; every document when absent."}},"required":["queries"]}""",
        [AgenticToolNames.Metadata] = """{"type":"object","properties":{"conditions":{"type":"array","minItems":1,"items":{"type":"object","properties":{"key":{"type":"string","description":"The metadata field."},"operator":{"type":"string","enum":["=","≠",">","<","≥","≤","contains","not contains","start with","end with","empty","not empty"]},"value":{"description":"The value to compare with; none for empty and not empty."}},"required":["key","operator"]}},"logic":{"type":"string","enum":["and","or"],"description":"Every condition (and) or any (or); and when absent."}},"required":["conditions"]}""",
        [AgenticToolNames.List] = """{"type":"object","properties":{"doc_id":{"type":"string","description":"The handle of the document (d1, d2…)."},"chunk_ids":{"type":"array","items":{"type":"string"},"minItems":1,"maxItems":20,"description":"One to twenty ref numbers of passages of that document."},"number_neighbors":{"type":"integer","minimum":0,"maximum":5,"description":"How many neighbouring passages to add on each side of each; 1 when absent."}},"required":["doc_id","chunk_ids"]}""",
        [AgenticToolNames.Think] = """{"type":"object","properties":{"thought":{"type":"string","description":"The plan, or what you have learnt so far."}},"required":["thought"]}""",
        [AgenticToolNames.Script] = """{"type":"object","properties":{"code":{"type":"string","description":"JavaScript; print results with console.log."}},"required":["code"]}""",
    };

    /// <summary>The tools: every one, or without the keyword or semantic search when the store cannot run it.</summary>
    public IReadOnlyList<AIFunction> Create(bool keyword = true, bool semantic = true)
    {
        List<AIFunction> tools = [Function(AgenticToolNames.Grep, (arguments, token) => GrepAsync(ToolArguments.Text(arguments, "pattern") ?? string.Empty, ToolArguments.Texts(arguments, "doc_scope"), token))];
        if (keyword)
        {
            tools.Add(Function(AgenticToolNames.Keyword, (arguments, token) => SearchKeywordsAsync(ToolArguments.Texts(arguments, "queries") ?? [], ToolArguments.Texts(arguments, "doc_scope"), token)));
        }

        if (semantic)
        {
            tools.Add(Function(AgenticToolNames.Semantic, (arguments, token) => SearchSemanticAsync(ToolArguments.Texts(arguments, "queries") ?? [], ToolArguments.Texts(arguments, "doc_scope"), token)));
        }

        tools.Add(Function(AgenticToolNames.Metadata, (arguments, token) => SearchMetadataAsync(ToolArguments.Conditions(arguments, "conditions"), ToolArguments.Text(arguments, "logic"), token)));
        tools.Add(Function(AgenticToolNames.List, (arguments, token) => ListAsync(ToolArguments.Text(arguments, "doc_id"), ToolArguments.Texts(arguments, "chunk_ids") ?? [], ToolArguments.WholeNumber(arguments, "number_neighbors"), token)));
        tools.AddRange(Standalone());
        return tools;
    }

    /// <summary><c>think</c> and <c>run_script</c>, which read no chunk.</summary>
    public static IReadOnlyList<AIFunction> Standalone() =>
    [
        Function(AgenticToolNames.Think, (arguments, _) => Task.FromResult(Think(ToolArguments.Text(arguments, "thought")))),
        Function(AgenticToolNames.Script, (arguments, token) => Task.FromResult(RunScriptTool.Run(ToolArguments.Text(arguments, "code") ?? string.Empty, token))),
    ];

    private static SchemaFunction Function(string name, Func<AIFunctionArguments, CancellationToken, Task<string>> invoke) =>
        new(name, Descriptions[name], Schemas[name], invoke);

    /// <summary><c>grep_chunks</c>.</summary>
    public async Task<string> GrepAsync(string pattern, IReadOnlyList<string>? docScope, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return "Give a regular expression to search for.";
        }

        var scope = Scope(docScope);
        if (scope.IsFailure)
        {
            return scope.Error.Message;
        }

        var found = await reader.GrepAsync(scope.Value, pattern, cancellationToken).ConfigureAwait(false);
        return found.IsFailure ? Explain(found.Error) : ToolOutputFormatter.Passages(Register(found.Value), handles, "No passage matches the pattern.");
    }

    /// <summary><c>search_keyword_chunks</c>.</summary>
    public Task<string> SearchKeywordsAsync(IReadOnlyList<string> queries, IReadOnlyList<string>? docScope, CancellationToken cancellationToken) =>
        RankedAsync(queries, docScope, (reader.Modes & ChunkSearchModes.Keyword) != 0, reader.SearchKeywordsAsync, "Keyword search", cancellationToken);

    /// <summary><c>search_semantic_chunks</c>.</summary>
    public Task<string> SearchSemanticAsync(IReadOnlyList<string> queries, IReadOnlyList<string>? docScope, CancellationToken cancellationToken) =>
        RankedAsync(queries, docScope, (reader.Modes & ChunkSearchModes.Semantic) != 0, reader.SearchSemanticAsync, "Semantic search", cancellationToken);

    /// <summary><c>search_metadata</c>.</summary>
    public async Task<string> SearchMetadataAsync(IReadOnlyList<MetadataConditionArgument> conditions, string? logic, CancellationToken cancellationToken)
    {
        if (conditions is not { Count: > 0 } || conditions.Any(condition => condition is null || string.IsNullOrWhiteSpace(condition.Key) || string.IsNullOrWhiteSpace(condition.Operator)))
        {
            return "Give at least one condition, each with a key and an operator.";
        }

        var found = await reader.SearchMetadataAsync(
            new ChunkScope(datasets) { Documents = documents },
            [.. conditions.Select(condition => new MetadataCondition(condition.Key, condition.Operator, condition.Value))],
            logic ?? "and",
            cancellationToken).ConfigureAwait(false);
        return found.IsFailure ? Explain(found.Error) : ToolOutputFormatter.Documents(found.Value, handles);
    }

    /// <summary><c>list_chunks</c>.</summary>
    public async Task<string> ListAsync(string? docId, IReadOnlyList<string> chunkIds, int? neighbours, CancellationToken cancellationToken)
    {
        if (handles.Find(docId) is not { } document)
        {
            return $"There is no document {docId}: use a document handle (d1, d2…) a search returned.";
        }

        if (chunkIds is not { Count: >= 1 and <= MaximumChunks })
        {
            return $"Give one to {MaximumChunks} ref numbers.";
        }

        var notes = new List<string>();
        var chunks = new List<string>();
        foreach (var given in chunkIds)
        {
            var text = (given ?? string.Empty).Trim().TrimStart('[').TrimEnd(']');
            text = text.StartsWith("ref=", StringComparison.OrdinalIgnoreCase) ? text[4..] : text;
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || sources.Find(number) is not { ChunkId: { } chunk } source)
            {
                notes.Add($"No passage has ref {given}.");
            }
            else if (source.Document != document)
            {
                notes.Add($"Ref {number.ToString(CultureInfo.InvariantCulture)} is a passage of another document.");
            }
            else
            {
                chunks.Add(chunk);
            }
        }

        if (chunks.Count == 0)
        {
            return string.Join(" ", notes) + " Give refs of passages of this document.";
        }

        var listed = await reader.ListAsync(new ChunkScope(datasets) { Documents = documents }, document, chunks, Math.Clamp(neighbours ?? 1, 0, 5), cancellationToken).ConfigureAwait(false);
        if (listed.IsFailure)
        {
            return Explain(listed.Error);
        }

        var registered = sources.Add([.. listed.Value.Chunks.Select(hit => hit.Chunk)]);
        return ToolOutputFormatter.Listing(listed.Value, registered, handles, notes);
    }

    /// <summary><c>think</c>: the model writes its plan down; nothing happens.</summary>
    public static string Think(string? thought) =>
        string.IsNullOrWhiteSpace(thought) ? "Write down what you think." : "Noted.";

    private async Task<string> RankedAsync(
        IReadOnlyList<string> queries,
        IReadOnlyList<string>? docScope,
        bool offered,
        Func<ChunkScope, string, int, CancellationToken, Task<Result<IReadOnlyList<ChunkHit>>>> search,
        string what,
        CancellationToken cancellationToken)
    {
        if (!offered)
        {
            return $"{what} is not available for these datasets; use grep_chunks or the other search.";
        }

        var asked = (queries ?? []).Where(query => !string.IsNullOrWhiteSpace(query)).Select(query => query.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (asked.Count is < 1 or > MaximumQueries)
        {
            return $"Give one to {MaximumQueries} queries.";
        }

        var scope = Scope(docScope);
        if (scope.IsFailure)
        {
            return scope.Error.Message;
        }

        var best = new Dictionary<string, ChunkHit>(StringComparer.Ordinal);
        foreach (var query in asked)
        {
            var found = await search(scope.Value, query, PerQuery, cancellationToken).ConfigureAwait(false);
            if (found.IsFailure)
            {
                return Explain(found.Error);
            }

            foreach (var hit in found.Value)
            {
                if (!best.TryGetValue(hit.Chunk.Id, out var known) || known.Chunk.Relevance < hit.Chunk.Relevance)
                {
                    best[hit.Chunk.Id] = hit;
                }
            }
        }

        var ranked = best.Values.OrderByDescending(hit => hit.Chunk.Relevance).ThenBy(hit => hit.Chunk.Id, StringComparer.Ordinal).Take(MaximumPassages).ToList();
        return ToolOutputFormatter.Passages(Register(ranked), handles, "No passage matches.");
    }

    private Result<ChunkScope> Scope(IReadOnlyList<string>? docScope)
    {
        if (docScope is not { Count: > 0 })
        {
            return new ChunkScope(datasets) { Documents = documents };
        }

        var named = new List<DocumentId>();
        foreach (var handle in docScope)
        {
            if (handles.Find(handle) is not { } document)
            {
                return Error.Validation("tool.unknown_document", $"There is no document {handle}: use document handles (d1, d2…) a search returned.");
            }

            if (documents is not null && !documents.Contains(document))
            {
                return Error.Validation("tool.document_outside", $"Document {handle} is outside the documents this search may read.");
            }

            named.Add(document);
        }

        return new ChunkScope(datasets) { Documents = named };
    }

    private List<(SuppliedSource, ChunkHit)> Register(IReadOnlyList<ChunkHit> hits)
    {
        var registered = sources.Add([.. hits.Select(hit => hit.Chunk)]);
        return [.. registered.Zip(hits)];
    }

    private static string Explain(Error error) => error.Code switch
    {
        RetrievalErrors.InvalidPattern => $"{error.Message} Write a valid regular expression, escaping characters such as ( [ . with a backslash.",
        RetrievalErrors.DocumentNotFound => "A document in doc_scope is not one this search may read.",
        RetrievalErrors.DatasetNotFound => "The datasets cannot be read.",
        _ => $"The read failed: {error.Message}",
    };

}

/// <summary>A tool whose parameters are described by a JSON schema written for the model, rather than inferred from a method.</summary>
/// <param name="name">The tool's name.</param>
/// <param name="description">What it does.</param>
/// <param name="schema">The JSON schema of its parameters.</param>
/// <param name="invoke">What a call does.</param>
public sealed class SchemaFunction(string name, string description, string schema, Func<AIFunctionArguments, CancellationToken, Task<string>> invoke) : AIFunction
{
    private readonly JsonElement _schema = JsonDocument.Parse(schema).RootElement.Clone();

    /// <inheritdoc />
    public override string Name => name;

    /// <inheritdoc />
    public override string Description => description;

    /// <inheritdoc />
    public override JsonElement JsonSchema => _schema;

    /// <inheritdoc />
    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) =>
        await invoke(arguments, cancellationToken).ConfigureAwait(false);
}

/// <summary>Reads the arguments of a call, which arrive as JSON or as values.</summary>
public static class ToolArguments
{
    /// <summary>A text argument, or null.</summary>
    public static string? Text(AIFunctionArguments arguments, string name)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        return arguments.TryGetValue(name, out var value) ? value switch
        {
            null => null,
            string text => text,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
            JsonElement element => element.GetRawText(),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        } : null;
    }

    /// <summary>A list of texts, or null when absent; a single text counts as a list of one.</summary>
    public static IReadOnlyList<string>? Texts(AIFunctionArguments arguments, string name)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (!arguments.TryGetValue(name, out var value) || value is null)
        {
            return null;
        }

        return value switch
        {
            string text => [text],
            JsonElement { ValueKind: JsonValueKind.Array } element => [.. element.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() ?? string.Empty : item.GetRawText())],
            JsonElement { ValueKind: JsonValueKind.String } element => [element.GetString() ?? string.Empty],
            JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
            System.Collections.IEnumerable items => [.. items.Cast<object?>().Select(item => item is JsonElement { ValueKind: JsonValueKind.String } element ? element.GetString() ?? string.Empty : Convert.ToString(item, CultureInfo.InvariantCulture) ?? string.Empty)],
            _ => [Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty],
        };
    }

    /// <summary>An integer argument, or null when absent or not a whole number.</summary>
    public static int? WholeNumber(AIFunctionArguments arguments, string name)
    {
        var text = Text(arguments, name);
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    /// <summary>The metadata conditions of a call; an entry that is not an object is left out.</summary>
    public static IReadOnlyList<MetadataConditionArgument> Conditions(AIFunctionArguments arguments, string name)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (!arguments.TryGetValue(name, out var value) || value is null)
        {
            return [];
        }

        var element = value is JsonElement json ? json : JsonSerializer.SerializeToElement(value);
        if (element.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return [.. element.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).Select(item => new MetadataConditionArgument(
            Property(item, "key")?.GetString() ?? string.Empty,
            Property(item, "operator")?.GetString() ?? string.Empty,
            Property(item, "value")?.Clone()))];
    }

    private static JsonElement? Property(JsonElement item, string name) =>
        item.TryGetProperty(name, out var found) && found.ValueKind != JsonValueKind.Null ? found : null;
}
