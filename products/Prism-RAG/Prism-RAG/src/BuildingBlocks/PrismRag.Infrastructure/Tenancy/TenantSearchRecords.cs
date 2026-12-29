using System.Text.RegularExpressions;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Tenancy;

/// <summary>A tenant's records in one collection, counted by dataset.</summary>
/// <param name="Collection">The collection.</param>
/// <param name="Scopes">The tenant's datasets in it, each with its records.</param>
public sealed record TenantCollectionRecords(CollectionName Collection, IReadOnlyList<ScopeRecordCount> Scopes)
{
    /// <summary>The records of every dataset.</summary>
    public long Records => Scopes.Sum(scope => scope.Records);
}

/// <summary>
/// Finds and removes a tenant's records in the search store whichever datasets the platform's rows still name (L03, section
/// 3; L09, section 9; C7.2): in every collection of a family (<c>chunks</c>, <c>memory</c>), a schema migration's staging
/// copy included, as the store itself counts them by dataset. A tenant's erasure removes them with its index erasers, and
/// its completeness check looks for them, so that the records of a dataset whose rows are already gone are found in every
/// provider and not only by the PostgreSQL provider's scan of its tables. A store that cannot list its collections or count
/// across datasets answers null, and the caller falls back to the datasets its rows name.
/// </summary>
public static partial class TenantSearchRecords
{
    /// <summary>The family of the chunk collections, <c>chunks_d{n}</c>.</summary>
    public const string Chunks = "chunks";

    /// <summary>The family of the memory collections, <c>memory_d{n}</c>.</summary>
    public const string Memory = "memory";

    /// <summary>True when the collection is of the family: <c>{family}_d{n}</c>, or its staging copy <c>next_{family}_d{n}</c>.</summary>
    public static bool IsOfFamily(CollectionName collection, string family)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(family);
        var match = FamilyName().Match(collection.Value);
        return match.Success && string.Equals(match.Groups["family"].Value, family, StringComparison.Ordinal);
    }

    /// <summary>The tenant's records in each collection of the family that holds some, or null when the store cannot tell.</summary>
    public static async Task<IReadOnlyList<TenantCollectionRecords>?> FindAsync(ISearchIndexProvider search, string family, TenantId tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);
        IReadOnlyList<CollectionName> collections;
        try
        {
            collections = await search.ListCollectionsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (CapabilityNotSupportedException)
        {
            return null;
        }

        var found = new List<TenantCollectionRecords>();
        foreach (var collection in collections.Where(collection => IsOfFamily(collection, family)))
        {
            IReadOnlyList<ScopeRecordCount> scopes;
            try
            {
                scopes = await search.GetIndex(collection).CountScopesAsync(tenant, cancellationToken).ConfigureAwait(false);
            }
            catch (CapabilityNotSupportedException)
            {
                return null;
            }
            catch (CollectionNotFoundException)
            {
                // Dropped since it was listed.
                continue;
            }

            var mine = scopes.Where(scope => scope.Tenant == tenant && scope.Records > 0).ToList();
            if (mine.Count > 0)
            {
                found.Add(new TenantCollectionRecords(collection, mine));
            }
        }

        return found;
    }

    /// <summary>
    /// Removes every record of the tenant in the collections of the family, dataset by dataset; answers how many went, or
    /// null when the store cannot find them this way. It can run again: what is gone is not found again.
    /// </summary>
    public static async Task<long?> EraseAsync(ISearchIndexProvider search, string family, TenantId tenant, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);
        if (await FindAsync(search, family, tenant, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return null;
        }

        long removed = 0;
        foreach (var collection in found)
        {
            var index = search.GetIndex(collection.Collection);
            foreach (var scope in collection.Scopes)
            {
                removed += await index.DeleteAsync(new IndexScope(tenant, scope.Dataset), Filter.Eq(IndexFields.DatasetId, scope.Dataset.ToString()), cancellationToken).ConfigureAwait(false);
            }
        }

        return removed;
    }

    [GeneratedRegex("^(next_)?(?<family>[a-z]+)_d[0-9]{1,6}$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex FamilyName();
}
