using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Testing.Plugins;

/// <summary>
/// A search store in memory with the full semantics of the port: lexical ranking over analysed tokens,
/// exact cosine similarity, the portable filter tree, fusion, rank features, regular expressions, ordered
/// scans, facets and highlighting. A capability can be masked, and the store then refuses what that
/// capability stands for, which is how the fallbacks of the platform are tested.
/// </summary>
public sealed class InMemorySearchIndexProvider : ISearchIndexProvider
{
    /// <summary>Everything the store can do when nothing is masked.</summary>
    public const SearchCapabilities AllCapabilities =
        SearchCapabilities.Lexical | SearchCapabilities.Dense | SearchCapabilities.Sparse | SearchCapabilities.ServerSideFusion
        | SearchCapabilities.RankFeatures | SearchCapabilities.Regex | SearchCapabilities.FilterPushdown | SearchCapabilities.Highlight
        | SearchCapabilities.Facets | SearchCapabilities.OrderedScan | SearchCapabilities.PartialUpdate | SearchCapabilities.ServerSideAnalysis
        | SearchCapabilities.MultiVector | SearchCapabilities.AddFields;

    private readonly ConcurrentDictionary<CollectionName, Collection> _collections = new();

    /// <summary>Creates a store.</summary>
    /// <param name="masked">The capabilities the store pretends not to have.</param>
    public InMemorySearchIndexProvider(SearchCapabilities masked = SearchCapabilities.None) => Capabilities = AllCapabilities & ~masked;

    /// <inheritdoc />
    public string Key => "memory";

    /// <inheritdoc />
    public SearchCapabilities Capabilities { get; }

    /// <summary>The number of searches the store has run, for tests that count round trips.</summary>
    public int SearchCount => _collections.Values.Sum(collection => collection.SearchCount);

    /// <inheritdoc />
    public Task EnsureCollectionAsync(CollectionSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        cancellationToken.ThrowIfCancellationRequested();

        _collections.AddOrUpdate(
            spec.Name,
            _ => new Collection(this, spec),
            (_, existing) =>
            {
                existing.Extend(spec);
                return existing;
            });
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DropCollectionAsync(CollectionName name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _collections.TryRemove(name, out _);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public ISearchIndex GetIndex(CollectionName name) => new Handle(this, name);

    /// <inheritdoc />
    public Task<IReadOnlyList<CollectionName>> ListCollectionsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<CollectionName>>([.. _collections.Keys.OrderBy(name => name.Value, StringComparer.Ordinal)]);
    }

    /// <inheritdoc />
    public Task<CollectionStats> GetStatsAsync(CollectionName name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new CollectionStats(Find(name).Count));
    }

    internal void Require(SearchCapabilities capability)
    {
        if (!Capabilities.HasFlag(capability))
        {
            throw new CapabilityNotSupportedException(Key, capability.ToString());
        }
    }

    private Collection Find(CollectionName name) =>
        _collections.TryGetValue(name, out var collection)
            ? collection
            : throw CollectionNotFoundException.For(name.ToString());

    /// <summary>An index over a collection that is looked up on every call, so that a handle taken early sees a collection ensured later.</summary>
    private sealed class Handle(InMemorySearchIndexProvider provider, CollectionName name) : ISearchIndex
    {
        private Collection Collection => provider.Find(name);

        public Task UpsertAsync(IReadOnlyList<IndexRecord> records, CancellationToken cancellationToken) => Collection.UpsertAsync(records, cancellationToken);

        public Task<long> DeleteAsync(IndexScope scope, Filter filter, CancellationToken cancellationToken) => Collection.DeleteAsync(scope, filter, cancellationToken);

        public Task<long> PatchAsync(IndexScope scope, Filter filter, RecordPatch patch, CancellationToken cancellationToken) =>
            Collection.PatchAsync(scope, filter, patch, cancellationToken);

        public Task<IndexRecord?> GetAsync(IndexScope scope, string recordId, FieldSelection fields, CancellationToken cancellationToken) =>
            Collection.GetAsync(scope, recordId, fields, cancellationToken);

        public Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken) => Collection.SearchAsync(request, cancellationToken);

        public IAsyncEnumerable<IndexRecord> ScanAsync(ScanRequest request, CancellationToken cancellationToken) => Collection.ScanAsync(request, cancellationToken);

        public Task<IReadOnlyList<FacetBucket>> FacetAsync(FacetRequest request, CancellationToken cancellationToken) => Collection.FacetAsync(request, cancellationToken);

        public Task<IReadOnlyList<ScopeRecordCount>> CountScopesAsync(TenantId? tenant, CancellationToken cancellationToken) => Collection.CountScopesAsync(tenant, cancellationToken);
    }

    /// <summary>One stored record with the tokens of its text fields, analysed on first use.</summary>
    internal sealed class Entry(IndexRecord record)
    {
        private readonly ConcurrentDictionary<string, string[]> _tokens = new(StringComparer.Ordinal);

        public IndexRecord Record { get; } = record;

        public string[] Tokens(string field) => _tokens.GetOrAdd(field, name => [.. InMemorySearchRanking.Analyse(RecordFields.Text(Record, name))]);
    }

    /// <summary>The records of one collection.</summary>
    internal sealed class Collection(InMemorySearchIndexProvider provider, CollectionSpec spec) : ISearchIndex
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<(TenantId Workspace, string Id), Entry> _entries = [];
        private CollectionSpec _spec = spec;
        private int _searches;

        public long Count
        {
            get
            {
                lock (_gate)
                {
                    return _entries.Count;
                }
            }
        }

        public int SearchCount => _searches;

        public void Extend(CollectionSpec other)
        {
            lock (_gate)
            {
                foreach (var field in other.Fields)
                {
                    var existing = _spec.FindField(field.Name);
                    if (existing is not null && existing != field)
                    {
                        throw new PermanentPortException(
                            $"The field '{field.Name}' of the collection '{_spec.Name}' exists with another definition. A collection changes only by gaining fields.");
                    }

                    // A store that pretends it cannot add fields in place refuses, as one whose collections are fixed at creation would.
                    if (existing is null && !provider.Capabilities.HasFlag(SearchCapabilities.AddFields))
                    {
                        throw new CapabilityNotSupportedException(provider.Key, nameof(SearchCapabilities.AddFields));
                    }
                }

                _spec = new CollectionSpec(_spec.Name, [.. _spec.Fields, .. other.Fields.Where(field => _spec.FindField(field.Name) is null)]);
            }
        }

        public Task UpsertAsync(IReadOnlyList<IndexRecord> records, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(records);
            cancellationToken.ThrowIfCancellationRequested();

            lock (_gate)
            {
                var dimensions = _spec.FindField(IndexFields.Vector)?.Dimensions;
                foreach (var record in records)
                {
                    if (string.IsNullOrEmpty(record.Id) || record.Workspace.IsEmpty || record.Dataset.IsEmpty)
                    {
                        throw new PermanentPortException("A record needs an id, a workspace and a dataset.");
                    }

                    if (dimensions is { } expected && !record.Vector.IsEmpty && record.Vector.Length != expected)
                    {
                        throw new PermanentPortException(
                            $"The record '{record.Id}' has a vector of {record.Vector.Length} dimensions; the collection '{_spec.Name}' holds vectors of {expected}.");
                    }
                }

                foreach (var record in records)
                {
                    _entries[(record.Workspace, record.Id)] = new Entry(record);
                }
            }

            return Task.CompletedTask;
        }

        public Task<long> DeleteAsync(IndexScope scope, Filter filter, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(scope);
            ArgumentNullException.ThrowIfNull(filter);
            cancellationToken.ThrowIfCancellationRequested();

            lock (_gate)
            {
                var doomed = InScope(scope, filter, includeUnavailable: true).ToArray();
                foreach (var entry in doomed)
                {
                    _entries.Remove((entry.Record.Workspace, entry.Record.Id));
                }

                return Task.FromResult((long)doomed.Length);
            }
        }

        public Task<long> PatchAsync(IndexScope scope, Filter filter, RecordPatch patch, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(scope);
            ArgumentNullException.ThrowIfNull(filter);
            ArgumentNullException.ThrowIfNull(patch);
            cancellationToken.ThrowIfCancellationRequested();
            provider.Require(SearchCapabilities.PartialUpdate);

            lock (_gate)
            {
                var targets = InScope(scope, filter, includeUnavailable: true).ToArray();
                foreach (var entry in targets)
                {
                    var fields = new Dictionary<string, object?>(entry.Record.Fields, StringComparer.Ordinal);
                    foreach (var (name, value) in patch.Set)
                    {
                        fields[name] = value;
                    }

                    foreach (var name in patch.Remove)
                    {
                        fields.Remove(name);
                    }

                    _entries[(entry.Record.Workspace, entry.Record.Id)] = new Entry(entry.Record with { Fields = fields });
                }

                return Task.FromResult((long)targets.Length);
            }
        }

        public Task<IndexRecord?> GetAsync(IndexScope scope, string recordId, FieldSelection fields, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(scope);
            ArgumentNullException.ThrowIfNull(fields);
            cancellationToken.ThrowIfCancellationRequested();

            lock (_gate)
            {
                return Task.FromResult(
                    _entries.TryGetValue((scope.Workspace, recordId), out var entry) && scope.Datasets.Contains(entry.Record.Dataset)
                        ? Project(entry.Record, fields)
                        : null);
            }
        }

        public Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();

            var outcome = request.Validate();
            if (!outcome.IsValid)
            {
                throw new PermanentPortException($"The search request is not valid. {string.Join(" ", outcome.Issues.Select(issue => issue.Message))}");
            }

            Interlocked.Increment(ref _searches);

            Entry[] scope;
            Entry[] candidates;
            lock (_gate)
            {
                scope = [.. InScope(request.Scope, null, includeUnavailable: true)];
                candidates = [.. scope.Where(entry => Passes(entry, request.Filter, request.IncludeUnavailable))];
            }

            var ranked = InMemorySearchRanking.Rank(provider, request, scope, candidates);
            var page = ranked.Skip(request.Offset).Take(request.Limit)
                .Select(hit => hit with { Record = Project(hit.Record, request.Fields) })
                .ToArray();
            return Task.FromResult(new SearchResponse(page, ranked.Count));
        }

        public async IAsyncEnumerable<IndexRecord> ScanAsync(ScanRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            if (request.OrderBy.Count > 0)
            {
                provider.Require(SearchCapabilities.OrderedScan);
            }

            IndexRecord[] records;
            lock (_gate)
            {
                IEnumerable<IndexRecord> ordered = InScope(request.Scope, request.Filter, request.IncludeUnavailable)
                    .Select(entry => entry.Record)
                    .Order(new RecordOrder(request.OrderBy));
                records = [.. request.Limit is { } limit ? ordered.Take((int)Math.Min(limit, int.MaxValue)) : ordered];
            }

            foreach (var record in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await Task.Yield();
                yield return Project(record, request.Fields);
            }
        }

        public Task<IReadOnlyList<FacetBucket>> FacetAsync(FacetRequest request, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(request);
            cancellationToken.ThrowIfCancellationRequested();
            provider.Require(SearchCapabilities.Facets);

            lock (_gate)
            {
                var records = InScope(request.Scope, request.Filter, request.IncludeUnavailable).Select(entry => entry.Record);
                return Task.FromResult(InMemorySearchRanking.Facets(records, request.Field, request.MaximumBuckets));
            }
        }

        public Task<IReadOnlyList<ScopeRecordCount>> CountScopesAsync(TenantId? tenant, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate)
            {
                return Task.FromResult<IReadOnlyList<ScopeRecordCount>>(
                [
                    .. _entries.Values.Select(entry => entry.Record)
                        .Where(record => tenant is not { } only || record.Workspace == only)
                        .GroupBy(record => (record.Workspace, record.Dataset))
                        .Select(group => new ScopeRecordCount(group.Key.Workspace, group.Key.Dataset, group.LongCount()))
                        .OrderBy(count => count.Tenant.Value, StringComparer.Ordinal)
                        .ThenBy(count => count.Dataset.Value),
                ]);
            }
        }

        private static bool Passes(Entry entry, Filter? filter, bool includeUnavailable) =>
            (includeUnavailable || !Equals(RecordFields.Get(entry.Record, IndexFields.Available), false))
            && (filter is null || filter.Accept(new FilterEvaluator(entry.Record)));

        private static IndexRecord Project(IndexRecord record, FieldSelection selection)
        {
            var fields = selection.IsEverything
                ? record.Fields
                : record.Fields.Where(pair => selection.Fields.Contains(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);

            return selection.IncludeVectors
                ? record with { Fields = fields }
                : record with { Fields = fields, Vector = default, Sparse = null, NamedVectors = new Dictionary<string, ReadOnlyMemory<float>>() };
        }

        private IEnumerable<Entry> InScope(IndexScope scope, Filter? filter, bool includeUnavailable) =>
            _entries.Values.Where(entry =>
                entry.Record.Workspace == scope.Workspace
                && scope.Datasets.Contains(entry.Record.Dataset)
                && Passes(entry, filter, includeUnavailable));
    }

    /// <summary>Orders records by the given fields and then by id. A record without a value for a field comes last.</summary>
    private sealed class RecordOrder(IReadOnlyList<SortField> fields) : IComparer<IndexRecord>
    {
        public int Compare(IndexRecord? x, IndexRecord? y)
        {
            foreach (var field in fields)
            {
                var left = RecordFields.Get(x!, field.Field);
                var right = RecordFields.Get(y!, field.Field);
                if (left is null || right is null)
                {
                    if (left is null && right is null)
                    {
                        continue;
                    }

                    return left is null ? 1 : -1;
                }

                var compared = RecordFields.Compare(left, right) ?? 0;
                if (compared != 0)
                {
                    return field.Descending ? -compared : compared;
                }
            }

            return string.CompareOrdinal(x!.Id, y!.Id);
        }
    }
}

/// <summary>Reads the fields of a record the way a filter, a sort or a query names them.</summary>
internal static class RecordFields
{
    /// <summary>
    /// The value of a field. The scope fields and the id are read from the record itself, and a dotted name
    /// such as <c>metadata.author</c> reaches into a nested map.
    /// </summary>
    public static object? Get(IndexRecord record, string field)
    {
        switch (field)
        {
            case IndexFields.Id:
                return record.Id;
            case IndexFields.TenantId:
                return record.Workspace.ToString();
            case IndexFields.DatasetId:
                return record.Dataset.ToString();
            case IndexFields.DocumentId:
                return record.Document?.ToString();
            case IndexFields.Generation:
                return (long)record.Generation;
        }

        if (record.Fields.TryGetValue(field, out var direct))
        {
            return Normalise(direct);
        }

        object? current = record.Fields;
        foreach (var part in field.Split('.'))
        {
            current = current switch
            {
                IReadOnlyDictionary<string, object?> map when map.TryGetValue(part, out var next) => Normalise(next),
                IDictionary<string, object?> map when map.TryGetValue(part, out var next) => Normalise(next),
                IReadOnlyDictionary<string, string> map when map.TryGetValue(part, out var next) => next,
                _ => null,
            };

            if (current is null)
            {
                return null;
            }
        }

        return current;
    }

    /// <summary>The values of a field: its elements when it holds several, itself otherwise.</summary>
    public static IEnumerable<object?> Values(object? value) =>
        value is string or null || value is not IEnumerable sequence || value is IDictionary || value is IReadOnlyDictionary<string, object?>
            ? [value]
            : sequence.Cast<object?>().Select(Normalise);

    /// <summary>The text of a field: a string as it is, several strings joined by a line break.</summary>
    public static string Text(IndexRecord record, string field) =>
        string.Join('\n', Values(Get(record, field)).OfType<string>());

    /// <summary>A number, whatever numeric type it was stored as.</summary>
    public static double? Number(object? value) => value switch
    {
        byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal => Convert.ToDouble(value, CultureInfo.InvariantCulture),
        _ => null,
    };

    /// <summary>Compares two values of the same kind, or returns null when they cannot be compared.</summary>
    public static int? Compare(object? left, object? right)
    {
        if (Number(left) is { } leftNumber && Number(right) is { } rightNumber)
        {
            return leftNumber.CompareTo(rightNumber);
        }

        return (left, right) switch
        {
            (string a, string b) => string.CompareOrdinal(a, b),
            (bool a, bool b) => a.CompareTo(b),
            (DateTimeOffset a, DateTimeOffset b) => a.CompareTo(b),
            (DateTime a, DateTimeOffset b) => new DateTimeOffset(a.ToUniversalTime()).CompareTo(b),
            (DateTimeOffset a, DateTime b) => a.CompareTo(new DateTimeOffset(b.ToUniversalTime())),
            (DateTime a, DateTime b) => a.ToUniversalTime().CompareTo(b.ToUniversalTime()),
            _ => null,
        };
    }

    // A record read back from JSON holds JSON elements; they are read as the values they stand for.
    private static object? Normalise(object? value) => value is not JsonElement element
        ? value
        : element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number => element.TryGetInt64(out var integer) ? integer : element.GetDouble(),
            JsonValueKind.Array => element.EnumerateArray().Select(item => Normalise(item)).ToArray(),
            JsonValueKind.Object => element.EnumerateObject().ToDictionary(property => property.Name, property => Normalise(property.Value), StringComparer.Ordinal),
            _ => null,
        };
}

/// <summary>Evaluates a filter against one record. A field with several values passes a test when one of them does.</summary>
internal sealed class FilterEvaluator(IndexRecord record) : IFilterVisitor<bool>
{
    public bool VisitAnd(AndFilter filter) => filter.Operands.All(operand => operand.Accept(this));

    public bool VisitOr(OrFilter filter) => filter.Operands.Any(operand => operand.Accept(this));

    public bool VisitNot(NotFilter filter) => !filter.Operand.Accept(this);

    public bool VisitEquals(EqualsFilter filter) => Values(filter.Field).Any(value => Same(value, filter.Value));

    public bool VisitIn(InFilter filter) => Values(filter.Field).Any(value => filter.Values.Any(candidate => Same(value, candidate)));

    public bool VisitRange(RangeFilter filter) => Values(filter.Field).Any(value =>
        value is not null
        && Within(value, filter.From, filter.IncludeFrom, lower: true)
        && Within(value, filter.To, filter.IncludeTo, lower: false));

    public bool VisitContains(ContainsFilter filter) => Texts(filter.Field).Any(text => text.Contains(filter.Text, StringComparison.Ordinal));

    public bool VisitStartsWith(StartsWithFilter filter) => Texts(filter.Field).Any(text => text.StartsWith(filter.Text, StringComparison.Ordinal));

    public bool VisitEndsWith(EndsWithFilter filter) => Texts(filter.Field).Any(text => text.EndsWith(filter.Text, StringComparison.Ordinal));

    public bool VisitExists(ExistsFilter filter) => Values(filter.Field).Any(value => value is not null);

    private static bool Same(object? value, FilterValue expected) =>
        expected.Kind == FilterValueKind.Null ? value is null : value is not null && RecordFields.Compare(value, expected.Value) == 0;

    private static bool Within(object value, FilterValue? bound, bool inclusive, bool lower)
    {
        if (bound is not { } limit)
        {
            return true;
        }

        if (RecordFields.Compare(value, limit.Value) is not { } compared)
        {
            return false;
        }

        return lower ? (inclusive ? compared >= 0 : compared > 0) : (inclusive ? compared <= 0 : compared < 0);
    }

    private IEnumerable<object?> Values(string field) => RecordFields.Values(RecordFields.Get(record, field));

    private IEnumerable<string> Texts(string field) => Values(field).OfType<string>();
}
