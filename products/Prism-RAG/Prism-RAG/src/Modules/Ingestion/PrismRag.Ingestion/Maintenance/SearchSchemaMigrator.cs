using System.Globalization;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Infrastructure;

namespace PrismRag.Ingestion.Maintenance;

/// <summary>
/// The cursors of a migration of the schema, kept as the cursors of a migration between stores are (table
/// <c>search_migrations</c>), under keys of their own: <c>schema:{collection}:copy</c> and <c>schema:{collection}:back</c>.
/// </summary>
internal interface ISearchMigrationCursors
{
    /// <summary>The cursor of the key, or null.</summary>
    Task<SearchMigration?> FindAsync(string key, CancellationToken cancellationToken);

    /// <summary>A new cursor of the key, saved.</summary>
    Task<SearchMigration> StartAsync(string key, CancellationToken cancellationToken);

    /// <summary>Saves what changed in the cursors handed out.</summary>
    Task SaveAsync(CancellationToken cancellationToken);

    /// <summary>Removes the cursor of the key, if there is one.</summary>
    Task RemoveAsync(string key, CancellationToken cancellationToken);
}

/// <summary>The cursors in the module's database.</summary>
internal sealed class SearchMigrationCursors(IngestionDbContext context, TimeProvider clock) : ISearchMigrationCursors
{
    public Task<SearchMigration?> FindAsync(string key, CancellationToken cancellationToken) =>
        context.Set<SearchMigration>().FirstOrDefaultAsync(migration => migration.Target == key, cancellationToken);

    public async Task<SearchMigration> StartAsync(string key, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var cursor = new SearchMigration { Target = key, StartedAt = now, UpdatedAt = now };
        context.Set<SearchMigration>().Add(cursor);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return cursor;
    }

    public Task SaveAsync(CancellationToken cancellationToken) => context.SaveChangesAsync(cancellationToken);

    public async Task RemoveAsync(string key, CancellationToken cancellationToken)
    {
        if (await FindAsync(key, cancellationToken).ConfigureAwait(false) is { } cursor)
        {
            context.Set<SearchMigration>().Remove(cursor);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Brings every collection of the platform in a store to the schema of this build (L03, section 2.1; C7.2,
/// <c>prism-rag admin search migrate --schema</c>): <c>chunks_d{n}</c> to <see cref="ChunkCollection.Spec"/> and
/// <c>memory_d{n}</c> to <see cref="MemoryCollection.Spec"/>. A store that adds fields in place
/// (<see cref="SearchCapabilities.AddFields"/>) has them added, which is all the six shipped stores need. A store that
/// refuses a field it lacks has the collection rebuilt from its own records, so that every record keeps its identifier and
/// its generation, compiled records included: they are copied with their vectors, scope by scope, into a staging collection
/// <c>next_{name}</c> of the new schema; once the copy holds as many records of each scope as the collection, the
/// collection is dropped and made again with the new schema under its own name, the copy is copied back, and the staging
/// collection is dropped. Each step is recorded in a cursor, so a migration that stopped carries on where it was. While a
/// rebuilt collection is copied back a search of it finds fewer records, and a record written to it while it is copied out
/// is lost: run it with ingestion stopped.
/// </summary>
internal sealed class SearchSchemaMigrator(ISearchIndexProvider store, ISearchMigrationCursors cursors, TimeProvider clock, Func<string, CancellationToken, Task>? report = null)
{
    /// <summary>The prefix of a staging collection.</summary>
    public const string StagingPrefix = "next_";

    /// <summary>How many records a rebuild reads and writes at a time.</summary>
    public const int CopyBatch = 500;

    /// <summary>
    /// Migrates the collections of the platform the store holds: those it lists, or, from a store that cannot list its
    /// collections, the chunk collections of the widths given.
    /// </summary>
    public async Task<SearchSchemaMigrationResult> MigrateAsync(IEnumerable<int> chunkWidths, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(chunkWidths);
        var results = new List<CollectionSchemaMigration>();
        foreach (var spec in await SpecsAsync(chunkWidths, cancellationToken).ConfigureAwait(false))
        {
            var result = await MigrateAsync(spec, cancellationToken).ConfigureAwait(false);
            results.Add(result);
            await ReportAsync($"{spec.Name}: {result.Mode}.", cancellationToken).ConfigureAwait(false);
        }

        return new SearchSchemaMigrationResult(store.Key, results);
    }

    /// <summary>Migrates one collection that exists to the spec.</summary>
    public async Task<CollectionSchemaMigration> MigrateAsync(CollectionSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var copyKey = Key(spec.Name, "copy");
        var backKey = Key(spec.Name, "back");
        var copy = await cursors.FindAsync(copyKey, cancellationToken).ConfigureAwait(false);
        var back = await cursors.FindAsync(backKey, cancellationToken).ConfigureAwait(false);

        // A rebuild that stopped is carried on, whatever the collection holds now.
        var unfinished = (copy is not null && copy.FinishedAt is null) || (back is not null && back.FinishedAt is null) || (copy?.FinishedAt is not null && back is null);
        if (!unfinished)
        {
            if (copy is not null || back is not null)
            {
                // A rebuild that finished is history: a new migration starts from the collection as it is.
                await cursors.RemoveAsync(copyKey, cancellationToken).ConfigureAwait(false);
                await cursors.RemoveAsync(backKey, cancellationToken).ConfigureAwait(false);
                copy = back = null;
            }

            try
            {
                await store.EnsureCollectionAsync(spec, cancellationToken).ConfigureAwait(false);
                return new CollectionSchemaMigration(spec.Name.Value, store.Capabilities.HasFlag(SearchCapabilities.AddFields) ? CollectionSchemaMigration.Altered : CollectionSchemaMigration.Current, 0);
            }
            catch (CapabilityNotSupportedException) when (!store.Capabilities.HasFlag(SearchCapabilities.AddFields))
            {
                // The store cannot add the fields the collection lacks: it is rebuilt.
            }
        }

        return new CollectionSchemaMigration(spec.Name.Value, CollectionSchemaMigration.Rebuilt, await RebuildAsync(spec, copy, back, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>The name of the staging collection of a collection.</summary>
    public static CollectionName Staging(CollectionName name) => new(StagingPrefix + name.Value);

    private static string Key(CollectionName name, string step) => $"schema:{name.Value}:{step}";

    private async Task<long> RebuildAsync(CollectionSpec spec, SearchMigration? copy, SearchMigration? back, CancellationToken cancellationToken)
    {
        var staging = new CollectionSpec(Staging(spec.Name), spec.Fields);
        if (back is null)
        {
            copy ??= await cursors.StartAsync(Key(spec.Name, "copy"), cancellationToken).ConfigureAwait(false);
            if (copy.FinishedAt is null)
            {
                await store.EnsureCollectionAsync(staging, cancellationToken).ConfigureAwait(false);
                await CopyAsync(spec.Name, staging.Name, copy, cancellationToken).ConfigureAwait(false);
                await SameScopesAsync(spec.Name, staging.Name, cancellationToken).ConfigureAwait(false);
                copy.FinishedAt = clock.GetUtcNow();
                await cursors.SaveAsync(cancellationToken).ConfigureAwait(false);
            }

            // The switch: the collection is made again with the new schema under its own name.
            await store.DropCollectionAsync(spec.Name, cancellationToken).ConfigureAwait(false);
            await store.EnsureCollectionAsync(spec, cancellationToken).ConfigureAwait(false);
            back = await cursors.StartAsync(Key(spec.Name, "back"), cancellationToken).ConfigureAwait(false);
            await ReportAsync($"{spec.Name}: copied to {staging.Name} and made again with the new schema.", cancellationToken).ConfigureAwait(false);
        }

        await store.EnsureCollectionAsync(spec, cancellationToken).ConfigureAwait(false);
        var records = await CopyAsync(staging.Name, spec.Name, back, cancellationToken).ConfigureAwait(false);
        await SameScopesAsync(staging.Name, spec.Name, cancellationToken).ConfigureAwait(false);
        await store.DropCollectionAsync(staging.Name, cancellationToken).ConfigureAwait(false);
        back.FinishedAt = clock.GetUtcNow();
        await cursors.SaveAsync(cancellationToken).ConfigureAwait(false);
        return records;
    }

    // Copies the records of every scope of the source the cursor has not seen, with their vectors and every field, a scope
    // at a time; the cursor is saved after each. Answers the records the source holds in all, the scopes copied before included.
    private async Task<long> CopyAsync(CollectionName source, CollectionName target, SearchMigration cursor, CancellationToken cancellationToken)
    {
        var from = store.GetIndex(source);
        var to = store.GetIndex(target);
        var scopes = await from.CountScopesAsync(null, cancellationToken).ConfigureAwait(false);
        foreach (var scope in scopes.Where(scope => !cursor.Completed.Contains(scope.Dataset.Value)))
        {
            var batch = new List<IndexRecord>(CopyBatch);
            var scan = new ScanRequest(new IndexScope(scope.Tenant, scope.Dataset)) { Fields = FieldSelection.All, IncludeUnavailable = true, BatchSize = CopyBatch };
            await foreach (var record in from.ScanAsync(scan, cancellationToken).ConfigureAwait(false))
            {
                batch.Add(record);
                if (batch.Count == CopyBatch)
                {
                    await to.UpsertAsync(batch, cancellationToken).ConfigureAwait(false);
                    batch.Clear();
                }
            }

            await to.UpsertAsync(batch, cancellationToken).ConfigureAwait(false);
            cursor.Completed = [.. cursor.Completed, scope.Dataset.Value];
            cursor.UpdatedAt = clock.GetUtcNow();
            await cursors.SaveAsync(cancellationToken).ConfigureAwait(false);
        }

        return scopes.Sum(scope => scope.Records);
    }

    // The target holds as many records of each scope as the source; a rebuild goes no further until it does.
    private async Task SameScopesAsync(CollectionName source, CollectionName target, CancellationToken cancellationToken)
    {
        var expected = (await store.GetIndex(source).CountScopesAsync(null, cancellationToken).ConfigureAwait(false)).ToDictionary(scope => (scope.Tenant, scope.Dataset), scope => scope.Records);
        var actual = (await store.GetIndex(target).CountScopesAsync(null, cancellationToken).ConfigureAwait(false)).ToDictionary(scope => (scope.Tenant, scope.Dataset), scope => scope.Records);
        var differing = expected.Where(scope => actual.GetValueOrDefault(scope.Key) != scope.Value).Select(scope => scope.Key.Dataset).ToList();
        if (differing.Count > 0)
        {
            throw new PermanentPortException(string.Create(
                CultureInfo.InvariantCulture,
                $"The collection '{target}' holds another number of records than '{source}' for {differing.Count} datasets, such as {differing[0]}; the migration of the schema stops here. Stop ingestion and run it again: it carries on where it was."));
        }
    }

    // The collections to migrate, each with the spec of its family; the staging copies are carried on through their collection.
    private async Task<IReadOnlyList<CollectionSpec>> SpecsAsync(IEnumerable<int> chunkWidths, CancellationToken cancellationToken)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var name in await store.ListCollectionsAsync(cancellationToken).ConfigureAwait(false))
            {
                names.Add(name.Value.StartsWith(StagingPrefix, StringComparison.Ordinal) ? name.Value[StagingPrefix.Length..] : name.Value);
            }
        }
        catch (CapabilityNotSupportedException)
        {
            foreach (var dimensions in chunkWidths.Distinct())
            {
                if (await ExistsAsync(CollectionName.Chunks(dimensions), cancellationToken).ConfigureAwait(false))
                {
                    names.Add(CollectionName.Chunks(dimensions).Value);
                }
            }
        }

        var specs = new List<CollectionSpec>();
        foreach (var name in names)
        {
            if (Width(name, "chunks_d") is { } chunks)
            {
                specs.Add(ChunkCollection.Spec(chunks));
            }
            else if (Width(name, "memory_d") is { } memory)
            {
                specs.Add(MemoryCollection.Spec(memory));
            }
        }

        return specs;
    }

    private static int? Width(string name, string prefix) =>
        name.StartsWith(prefix, StringComparison.Ordinal) && int.TryParse(name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var width) && width > 0 ? width : null;

    private async Task<bool> ExistsAsync(CollectionName name, CancellationToken cancellationToken)
    {
        try
        {
            await store.GetStatsAsync(name, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (PermanentPortException)
        {
            return false;
        }
    }

    private Task ReportAsync(string message, CancellationToken cancellationToken) => report?.Invoke(message, cancellationToken) ?? Task.CompletedTask;
}
