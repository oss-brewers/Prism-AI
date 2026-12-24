using System.Buffers;
using System.Text.Json;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Knowledge;

/// <summary>The source registry of a run for one step (design 07, section 6.6; CTX-7). Its state is rebuilt from the run's context items: each
/// registration is one item, keyed <c>$sources:&lt;origin&gt;:&lt;key&gt;</c> at its step, holding the numbered passages as the item's sources and the
/// documents shown without a passage in its content. An item is recorded before the passages reach the model, and a repeat of a key keeps the
/// first, so the numbers are the same after a restart, on a replay and in the run's result. Numbers are given in order of registration, from 1;
/// a chunk registered before keeps its number. Safe for the concurrent calls of one step.</summary>
internal sealed class SourceRegistry : ISourceRegistry
{
    /// <summary>The prefix of the provider key of a registration's context item; no provider's key can start with it.</summary>
    public const string KeyPrefix = "$sources:";

    private readonly IContextItemStore _store;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly SortedDictionary<int, SourceReference> _byNumber = [];
    private readonly Dictionary<(string Dataset, string Document, string Chunk), int> _byChunk = [];
    private readonly Dictionary<string, SourceDocument> _documents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IReadOnlyList<SourceReference>> _registrations = new(StringComparer.Ordinal);

    private SourceRegistry(IContextItemStore store, TenantId tenant, RunId run, int step, TimeProvider time)
    {
        _store = store;
        Tenant = tenant;
        Run = run;
        StepIndex = step;
        _time = time;
    }

    /// <inheritdoc />
    public TenantId Tenant { get; }

    /// <inheritdoc />
    public RunId Run { get; }

    /// <inheritdoc />
    public int StepIndex { get; }

    /// <inheritdoc />
    public IReadOnlyList<SourceReference> Sources
    {
        get
        {
            lock (_gate)
            {
                return [.. _byNumber.Values];
            }
        }
    }

    /// <summary>The registry of a step, from the run's recorded items: registrations first, then the sources other items name.</summary>
    /// <param name="store">The context item store.</param>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="step">The step.</param>
    /// <param name="items">The run's recorded items.</param>
    /// <param name="time">The clock of the items it records.</param>
    /// <returns>The registry.</returns>
    public static SourceRegistry FromItems(IContextItemStore store, TenantId tenant, RunId run, int step, IEnumerable<ContextItemRecord> items, TimeProvider time)
    {
        var registry = new SourceRegistry(store, tenant, run, step, time);
        foreach (var item in items.OrderBy(i => i.Step).ThenBy(i => i.CreatedAt).ThenBy(i => i.ProviderKey, StringComparer.Ordinal))
        {
            var sources = item.Sources is { } json ? KnowledgeSources.FromJson(json) : [];
            lock (registry._gate)
            {
                foreach (var source in sources.Where(s => s.Number > 0))
                {
                    registry.Adopt(source);
                }

                if (item.ProviderKey.StartsWith(KeyPrefix, StringComparison.Ordinal))
                {
                    registry._registrations[RegistrationKey(item.Step, item.ProviderKey)] = sources;
                    foreach (var document in Documents(item.Content))
                    {
                        registry._documents.TryAdd(document.Document, document);
                    }
                }
            }
        }

        return registry;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SourceReference>> RegisterAsync(string origin, string key, IReadOnlyList<SourcePassage> passages,
        IReadOnlyList<SourceDocument> documents, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(origin);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(passages);
        ArgumentNullException.ThrowIfNull(documents);
        var itemKey = KeyPrefix + origin + ":" + key;
        List<SourceReference> numbered;
        lock (_gate)
        {
            if (_registrations.TryGetValue(RegistrationKey(StepIndex, itemKey), out var recorded))
            {
                // A repeat of a registration (a call run again after a restart) keeps what the first recorded.
                return Map(passages, recorded);
            }

            numbered = [];
            foreach (var passage in passages)
            {
                ArgumentNullException.ThrowIfNull(passage);
                var chunk = (passage.Dataset, passage.Document, passage.Chunk);
                if (!_byChunk.TryGetValue(chunk, out var number))
                {
                    number = _byNumber.Count == 0 ? 1 : _byNumber.Keys.Max() + 1;
                    Adopt(new SourceReference(number, passage.Dataset, passage.Document, passage.DocumentName, passage.Chunk, passage.Pages, passage.Positions,
                        passage.Score, passage.Url)
                    { Step = StepIndex, Origin = origin });
                }

                _documents.TryAdd(passage.Document, new SourceDocument(passage.Dataset, passage.Document));
                numbered.Add(_byNumber[number]);
            }

            foreach (var document in documents)
            {
                _documents.TryAdd(document.Document, document);
            }

            _registrations[RegistrationKey(StepIndex, itemKey)] = numbered;
        }

        var content = Content(origin, documents);
        await _store.RecordAsync(Tenant, Run,
            [new NewContextItem { Step = StepIndex, ProviderKey = itemKey, Cadence = ContextCadence.Step, Content = content, Sources = KnowledgeSources.ToJson(numbered), Tokens = 0, CreatedAt = _time.GetUtcNow() }],
            ct);
        return numbered;
    }

    /// <inheritdoc />
    public SourceDocument? FindDocument(string document)
    {
        lock (_gate)
        {
            return _documents.GetValueOrDefault(document);
        }
    }

    // The passages of a repeated registration with the numbers the first gave them: a passage the first did not hold is looked up by its chunk.
    private List<SourceReference> Map(IReadOnlyList<SourcePassage> passages, IReadOnlyList<SourceReference> recorded) =>
        [.. passages.Select(p => recorded.FirstOrDefault(r => r.Dataset == p.Dataset && r.Document == p.Document && r.Chunk == p.Chunk)
            ?? (_byChunk.TryGetValue((p.Dataset, p.Document, p.Chunk), out var n) ? _byNumber[n] : null))
            .OfType<SourceReference>()];

    private void Adopt(SourceReference source)
    {
        var chunk = (source.Dataset, source.Document, source.Chunk);
        if (_byChunk.ContainsKey(chunk) || _byNumber.ContainsKey(source.Number))
        {
            return;
        }

        _byChunk[chunk] = source.Number;
        _byNumber[source.Number] = source;
        _documents.TryAdd(source.Document, new SourceDocument(source.Dataset, source.Document));
    }

    private static string RegistrationKey(int step, string itemKey) => step.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" + itemKey;

    private static JsonElement Content(string origin, IReadOnlyList<SourceDocument> documents)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("format_version", 1);
            w.WriteString("kind", "sources");
            w.WriteString("origin", origin);
            w.WriteStartArray("documents");
            foreach (var d in documents)
            {
                w.WriteStartObject();
                w.WriteString("dataset", d.Dataset);
                w.WriteString("document", d.Document);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        return JsonElement.Parse(buffer.WrittenSpan);
    }

    private static IEnumerable<SourceDocument> Documents(JsonElement content)
    {
        if (content.ValueKind != JsonValueKind.Object || !content.TryGetProperty("documents", out var documents) || documents.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var d in documents.EnumerateArray())
        {
            if (d.TryGetProperty("dataset", out var dataset) && dataset.GetString() is { } ds && d.TryGetProperty("document", out var document) && document.GetString() is { } doc)
            {
                yield return new SourceDocument(ds, doc);
            }
        }
    }
}
