using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Knowledge;
using Prism.Agents.Tools;

namespace Prism.Agents.PrismRag;

/// <summary>One retrieval tool as the tool pipeline invokes it (design 07, section 6.5): the dataset scope is checked before any call, the call is
/// made as the run's user over the REST API, the passages are numbered in the run's source registry, and the result is JSON the model reads
/// inside the call's data block. A failure of Prism-RAG is the call's error, which the model reads and may try again after (design 07, section
/// 6.8).</summary>
internal sealed class PrismRagToolFunction(PrismRagRuntime runtime, PrismRagRetrievalOptions options, ToolDescriptor descriptor) : AIFunction
{
    // The most pages a listing reads through for search_metadata and read_chunks.
    private const int MaxPages = 10;

    public override string Name => descriptor.Name;

    public override string Description => descriptor.Description;

    public override JsonElement JsonSchema => descriptor.ParameterSchema;

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var context = ToolContext.From(arguments)
            ?? throw new InvalidOperationException($"The tool '{Name}' is invoked by the tool pipeline, which binds the call's context; it had none.");
        var connection = await runtime.ConnectionAsync(context.Tenant, cancellationToken)
            ?? throw new ToolException("Knowledge is not connected for this tenant: the knowledge tools cannot be used.", AgentErrorCodes.KnowledgeUnavailable);
        var scope = connection.Scope(options.Datasets);
        var registry = context.Services.GetService<ISourceRegistries>() is { } registries ? await registries.OpenAsync(context.Tenant, context.Run, context.Step, cancellationToken) : null;

        // The scope is judged on the arguments before anything is sent, whatever the model asks for (CTX-6).
        var datasets = Name is PrismRagToolProvider.Retrieve or PrismRagToolProvider.SearchMetadata
            ? Datasets(Strings(arguments, "dataset_ids"), scope)
            : Name == PrismRagToolProvider.ListDocuments ? Datasets([Text(arguments, "dataset_id") ?? string.Empty], scope) : scope;
        SourceDocument? document = null;
        if (Name == PrismRagToolProvider.ReadChunks)
        {
            document = Known(registry, Text(arguments, "document_id"), scope);
            datasets = [document.Dataset];
        }

        var documents = Name == PrismRagToolProvider.Retrieve ? Strings(arguments, "document_ids") : [];
        foreach (var named in documents)
        {
            Known(registry, named, scope);
        }

        JsonElement? conditions = null;
        if (Name == PrismRagToolProvider.SearchMetadata)
        {
            conditions = Conditions(arguments);
        }

        var question = Name == PrismRagToolProvider.Retrieve ? Text(arguments, "question") ?? throw Invalid("Give the question to retrieve passages for.") : null;
        var facts = new RetrievalFacts
        {
            Tenant = context.Tenant,
            Run = context.Run,
            Step = context.Step,
            Agent = context.Agent,
            User = context.User?.Id,
            Origin = Name,
            Datasets = datasets,
            Query = question,
        };
        var capture = await runtime.CapturesAsync(context.Tenant, cancellationToken);
        var span = runtime.StartSpan(facts, capture);
        var started = runtime.Time.GetTimestamp();
        PrismRagIdentityKind? identity = null;
        try
        {
            using var call = await runtime.OpenAsync(connection, context.Run, context.User?.Id, options.AllowServiceIdentity, connection.Timeout ?? options.Timeout, cancellationToken);
            identity = call.Identity;
            var (result, passages) = Name switch
            {
                PrismRagToolProvider.Retrieve => await RetrieveAsync(call, registry, context, question!, datasets, documents, Int(arguments, "top_n"), cancellationToken),
                PrismRagToolProvider.ReadChunks => await ReadChunksAsync(call, registry, context, document!, Int(arguments, "offset") ?? 0, Int(arguments, "count") ?? 10, cancellationToken),
                PrismRagToolProvider.ListDatasets => (await ListDatasetsAsync(call, scope, cancellationToken), 0),
                PrismRagToolProvider.ListDocuments => (await ListDocumentsAsync(call, registry, context, datasets[0], arguments, cancellationToken), 0),
                _ => (await SearchMetadataAsync(call, registry, context, datasets, conditions!.Value, cancellationToken), 0),
            };
            await runtime.EndAsync(facts, span, started, identity, passages, null, capture ? result.GetRawText() : null, cancellationToken);
            return result;
        }
        catch (KnowledgeUnavailableException failure)
        {
            runtime.LogFailure(facts, failure);
            await runtime.EndAsync(facts, span, started, identity, 0, failure, null, cancellationToken);
            throw new ToolException(failure.Error.Message, AgentErrorCodes.KnowledgeUnavailable, failure);
        }
    }

    private async Task<(JsonElement, int)> RetrieveAsync(PrismRagCall call, ISourceRegistry? registry, ToolContext context, string question, IReadOnlyList<string> datasets,
        IReadOnlyList<string> documents, int? topN, CancellationToken ct)
    {
        var found = await call.Api.RetrieveAsync(PrismRagRequests.Retrieval(question, datasets, options, topN is { } n ? Math.Clamp(n, 1, 50) : options.TopN ?? 8, documents), ct);
        var kept = found.Where(p => datasets.Contains(p.Dataset, StringComparer.Ordinal)).ToList();
        var sources = await RegisterAsync(registry, context, [.. kept.Select(PrismRagContextProvider.Passage)], [], ct);
        var max = runtime.Options.Value.MaxPassageCharacters;
        var rows = new JsonArray();
        for (var i = 0; i < kept.Count; i++)
        {
            rows.Add(new JsonObject
            {
                ["number"] = sources[i].Number,
                ["document_id"] = kept[i].Document,
                ["document"] = kept[i].DocumentName,
                ["dataset_id"] = kept[i].Dataset,
                ["pages"] = new JsonArray([.. kept[i].Pages.Select(p => (JsonNode)p)]),
                ["score"] = Math.Round(kept[i].Score, 4),
                ["text"] = KnowledgeFormatter.Cut(kept[i].Text, max),
            });
        }

        return (Json(new JsonObject { ["passages"] = rows, ["cite_as"] = "[n]" }), kept.Count);
    }

    private async Task<(JsonElement, int)> ReadChunksAsync(PrismRagCall call, ISourceRegistry? registry, ToolContext context, SourceDocument document, int offset, int count,
        CancellationToken ct)
    {
        offset = Math.Max(0, offset);
        count = Math.Clamp(count, 1, 50);
        var chunks = new List<ChunkRow>();
        string? cursor = null;
        for (var page = 0; page < MaxPages && chunks.Count < offset + count; page++)
        {
            var rows = await call.Api.ListChunksAsync(document.Dataset, document.Document, cursor, Math.Min(200, offset + count), ct);
            chunks.AddRange(rows.Items);
            if ((cursor = rows.NextCursor) is null)
            {
                break;
            }
        }

        var read = chunks.OrderBy(c => c.Ordinal).Skip(offset).Take(count).ToList();
        var sources = await RegisterAsync(registry, context, [.. read.Select(c => new SourcePassage(document.Dataset, document.Document, c.Id) { Pages = c.Pages })], [], ct);
        var max = runtime.Options.Value.MaxPassageCharacters;
        var result = new JsonArray();
        for (var i = 0; i < read.Count; i++)
        {
            result.Add(new JsonObject
            {
                ["number"] = sources[i].Number,
                ["ordinal"] = read[i].Ordinal,
                ["pages"] = new JsonArray([.. read[i].Pages.Select(p => (JsonNode)p)]),
                ["text"] = KnowledgeFormatter.Cut(read[i].Text, max),
            });
        }

        return (Json(new JsonObject { ["document_id"] = document.Document, ["chunks"] = result, ["cite_as"] = "[n]" }), read.Count);
    }

    private static async Task<JsonElement> ListDatasetsAsync(PrismRagCall call, IReadOnlyList<string> scope, CancellationToken ct)
    {
        var rows = new JsonArray();
        string? cursor = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var page = 0; page < MaxPages; page++)
        {
            var listed = await call.Api.ListDatasetsAsync(null, cursor, 200, ct);
            foreach (var d in listed.Items.Where(d => scope.Contains(d.Id, StringComparer.Ordinal) && seen.Add(d.Id)))
            {
                rows.Add(new JsonObject
                {
                    ["dataset_id"] = d.Id,
                    ["name"] = d.Name,
                    ["description"] = d.Description,
                    ["language"] = d.Language,
                    ["documents"] = d.Documents,
                    ["chunks"] = d.Chunks,
                });
            }

            if ((cursor = listed.NextCursor) is null || seen.Count == scope.Count)
            {
                break;
            }
        }

        return Json(new JsonObject { ["datasets"] = rows });
    }

    private async Task<JsonElement> ListDocumentsAsync(PrismRagCall call, ISourceRegistry? registry, ToolContext context, string dataset, AIFunctionArguments arguments,
        CancellationToken ct)
    {
        var listed = await call.Api.ListDocumentsAsync(dataset, Text(arguments, "name"), Text(arguments, "status"), Text(arguments, "cursor"), Math.Clamp(Int(arguments, "limit") ?? 20, 1, 100), ct);
        await RegisterAsync(registry, context, [], [.. listed.Items.Select(d => new SourceDocument(dataset, d.Id))], ct);
        var rows = new JsonArray([.. listed.Items.Select(d => (JsonNode)new JsonObject
        {
            ["document_id"] = d.Id, ["name"] = d.Name, ["status"] = d.Status, ["size_bytes"] = d.SizeBytes, ["chunks"] = d.Chunks,
            ["created_at"] = d.CreatedAt?.ToString("O", CultureInfo.InvariantCulture),
        })]);
        return Json(new JsonObject { ["dataset_id"] = dataset, ["documents"] = rows, ["next_cursor"] = listed.NextCursor });
    }

    private async Task<JsonElement> SearchMetadataAsync(PrismRagCall call, ISourceRegistry? registry, ToolContext context, IReadOnlyList<string> datasets, JsonElement conditions,
        CancellationToken ct)
    {
        var matched = new List<DocumentRow>();
        foreach (var dataset in datasets)
        {
            string? cursor = null;
            for (var page = 0; page < MaxPages; page++)
            {
                var listed = await call.Api.ListDocumentsAsync(dataset, null, null, cursor, 200, ct);
                matched.AddRange(listed.Items.Where(d => PrismRagRequests.Matches(d.Metadata, conditions)));
                if ((cursor = listed.NextCursor) is null)
                {
                    break;
                }
            }
        }

        await RegisterAsync(registry, context, [], [.. matched.Select(d => new SourceDocument(d.Dataset, d.Id))], ct);
        var rows = new JsonArray([.. matched.Select(d => (JsonNode)new JsonObject { ["document_id"] = d.Id, ["name"] = d.Name, ["dataset_id"] = d.Dataset, ["chunks"] = d.Chunks })]);
        return Json(new JsonObject { ["documents"] = rows });
    }

    private async ValueTask<IReadOnlyList<SourceReference>> RegisterAsync(ISourceRegistry? registry, ToolContext context, IReadOnlyList<SourcePassage> passages,
        IReadOnlyList<SourceDocument> documents, CancellationToken ct) =>
        registry is not null
            ? await registry.RegisterAsync(Name, context.CallId, passages, documents, ct)
            : [.. passages.Select((p, i) => new SourceReference(i + 1, p.Dataset, p.Document, p.DocumentName, p.Chunk, p.Pages, p.Positions, p.Score, p.Url) { Origin = Name })];

    // The datasets an argument names, each within the scope; every dataset of the scope when it names none.
    private static IReadOnlyList<string> Datasets(IReadOnlyList<string> named, IReadOnlyList<string> scope)
    {
        if (scope.Count == 0)
        {
            throw Invalid("No dataset may be searched for this tenant.");
        }

        if (named.Count == 0)
        {
            return scope;
        }

        var outside = named.Where(d => !scope.Contains(d, StringComparer.Ordinal)).Distinct(StringComparer.Ordinal).ToList();
        return outside.Count == 0
            ? [.. named.Distinct(StringComparer.Ordinal)]
            : throw Invalid($"The dataset{(outside.Count == 1 ? string.Empty : "s")} {string.Join(", ", outside.Select(d => $"'{d}'"))} {(outside.Count == 1 ? "is" : "are")} outside your scope. You may search: {string.Join(", ", scope)}.");
    }

    // A document the run was shown from a dataset of the scope; any other is refused (design 07, section 6.5).
    private static SourceDocument Known(ISourceRegistry? registry, string? document, IReadOnlyList<string> scope) =>
        !string.IsNullOrWhiteSpace(document) && registry?.FindDocument(document) is { } known && scope.Contains(known.Dataset, StringComparer.Ordinal)
            ? known
            : throw Invalid($"The document '{document}' was not shown to you from a dataset you may search; find it first with retrieve, list_documents or search_metadata.");

    private static JsonElement Conditions(AIFunctionArguments arguments)
    {
        var conditions = arguments.TryGetValue("conditions", out var value) ? Element(value) : null;
        var logic = Text(arguments, "logic") ?? "and";
        if (conditions is not { ValueKind: JsonValueKind.Array } list || list.GetArrayLength() == 0)
        {
            throw Invalid("Give at least one condition on the documents' metadata.");
        }

        var filter = JsonSerializer.SerializeToElement(new { conditions = list, logic });
        return PrismRagRequests.ConditionProblem(filter) is { } problem ? throw Invalid(problem) : filter;
    }

    private static ToolException Invalid(string message) => new(message, AgentErrorCodes.ToolArgumentsInvalid);

    private static JsonElement Json(JsonNode node) => JsonSerializer.SerializeToElement(node);

    private static JsonElement? Element(object? value) => value switch
    {
        null => null,
        JsonElement e => e,
        JsonNode n => JsonSerializer.SerializeToElement(n),
        _ => JsonSerializer.SerializeToElement(value, value.GetType()),
    };

    private static string? Text(AIFunctionArguments arguments, string name) =>
        arguments.TryGetValue(name, out var value) && Element(value) is { ValueKind: JsonValueKind.String } e ? e.GetString() : null;

    private static int? Int(AIFunctionArguments arguments, string name) =>
        arguments.TryGetValue(name, out var value) && Element(value) is { ValueKind: JsonValueKind.Number } e && e.TryGetInt32(out var n) ? n : null;

    private static IReadOnlyList<string> Strings(AIFunctionArguments arguments, string name) =>
        arguments.TryGetValue(name, out var value) && Element(value) is { ValueKind: JsonValueKind.Array } e
            ? [.. e.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)]
            : [];
}
