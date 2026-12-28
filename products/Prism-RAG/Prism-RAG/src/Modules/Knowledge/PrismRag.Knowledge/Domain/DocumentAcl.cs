using PrismRag.Abstractions.Connectors;
using PrismRag.Abstractions.Search;

namespace PrismRag.Knowledge.Domain;

/// <summary>
/// The access list of a document whose source reports who may read it (FR-CON-011; L05, section 6; L09, section 4): the
/// source's principals as the connector gave them, and the access principals they map to, <c>user:&lt;subject&gt;</c> and
/// <c>group:&lt;group&gt;</c> as the caller's token names them. The tenant's <see cref="PrismRag.Abstractions.Hosting.IPrincipalDirectory"/>
/// maps users and groups; a principal it maps to no one grants nobody. An item shared with anyone, or with one of the
/// tenant's own domains, has no list: every reader of the dataset may read it, as one whose connector reports nothing. A
/// domain that is not the tenant's own grants nobody. A document with a list is restricted to its principals, even when
/// none of them maps, and to the readers who see the dataset whole (its owner, the tenant's owners and admins).
/// </summary>
/// <param name="Source">The source's principals, in the forms of <see cref="SourcePrincipals"/>.</param>
/// <param name="Principals">The platform principals, in the forms of <see cref="DocumentAccess"/>.</param>
/// <param name="Unmapped">How many of the source's principals map to no one.</param>
internal sealed record DocumentAcl(IReadOnlyList<string> Source, IReadOnlyList<string> Principals, int Unmapped)
{
    /// <summary>The most principals of a source a document keeps.</summary>
    public const int MaximumPrincipals = 1000;

    /// <summary>The value of the index field <see cref="IndexFields.AclPrincipals"/> for the document's records.</summary>
    public IReadOnlyList<string> IndexField => DocumentAccess.Field(Principals)!;

    /// <summary>The addresses and group names a source's principals name, for the directory to look up.</summary>
    public static (IReadOnlyList<string> Emails, IReadOnlyList<string> Groups) Names(IReadOnlyCollection<string> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var principals = Normalise(source);
        return (Named(principals, SourcePrincipals.UserPrefix), Named(principals, SourcePrincipals.GroupPrefix));

        static List<string> Named(List<string> principals, string prefix) =>
            [.. principals.Where(principal => principal.StartsWith(prefix, StringComparison.Ordinal) && principal.Length > prefix.Length).Select(principal => principal[prefix.Length..])];
    }

    /// <summary>
    /// The access list of a source's principals, with what the directory found of them; null when the item is open to every
    /// reader of the dataset: it reports no principal, or it is shared with anyone or a whole domain.
    /// </summary>
    /// <param name="source">The source's principals.</param>
    /// <param name="found">What the directory mapped them to.</param>
    /// <param name="ownDomains">The tenant's own domains, whose <c>domain:</c> principals open the document.</param>
    public static DocumentAcl? Map(IReadOnlyCollection<string> source, DirectoryMatches found, IReadOnlyCollection<string>? ownDomains = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(found);
        var principals = Normalise(source);
        var own = new HashSet<string>((ownDomains ?? []).Where(domain => !string.IsNullOrWhiteSpace(domain)).Select(domain => domain.Trim().ToLowerInvariant()), StringComparer.Ordinal);
        if (principals.Count == 0 || principals.Any(principal => IsOpen(principal, own)))
        {
            return null;
        }

        var mapped = new SortedSet<string>(StringComparer.Ordinal);
        var unmapped = 0;
        foreach (var principal in principals)
        {
            if (principal.StartsWith(SourcePrincipals.UserPrefix, StringComparison.Ordinal) && found.Users.TryGetValue(principal[SourcePrincipals.UserPrefix.Length..], out var user))
            {
                mapped.Add(DocumentAccess.User(user));
            }
            else if (principal.StartsWith(SourcePrincipals.GroupPrefix, StringComparison.Ordinal) && found.Groups.TryGetValue(principal[SourcePrincipals.GroupPrefix.Length..], out var group))
            {
                mapped.Add(DocumentAccess.Group(group));
            }
            else
            {
                unmapped++;
            }
        }

        return new DocumentAcl(principals, [.. mapped], unmapped);
    }

    /// <summary>Whether two lists give the same access, whatever the order of their source principals.</summary>
    public static bool SameAccess(DocumentAcl? left, DocumentAcl? right) =>
        left is null ? right is null : right is not null && left.Principals.SequenceEqual(right.Principals, StringComparer.Ordinal) && left.Source.SequenceEqual(right.Source, StringComparer.Ordinal);

    // A principal that opens the item to everyone the platform would let read the dataset: anyone, or a domain of the tenant's own.
    private static bool IsOpen(string principal, HashSet<string> ownDomains) =>
        principal == SourcePrincipals.Anyone
        || (principal.StartsWith(SourcePrincipals.DomainPrefix, StringComparison.Ordinal) && ownDomains.Contains(principal[SourcePrincipals.DomainPrefix.Length..]));

    // Each principal once, trimmed, in order; a user's address in lower case, as the source forms write it; at most the maximum.
    private static List<string> Normalise(IReadOnlyCollection<string> source) =>
        [.. source.Where(principal => !string.IsNullOrWhiteSpace(principal))
            .Select(principal => principal.Trim())
            .Select(principal => principal.StartsWith(SourcePrincipals.UserPrefix, StringComparison.OrdinalIgnoreCase) && principal.Length > SourcePrincipals.UserPrefix.Length ? SourcePrincipals.User(principal[SourcePrincipals.UserPrefix.Length..])
                : principal.StartsWith(SourcePrincipals.DomainPrefix, StringComparison.OrdinalIgnoreCase) && principal.Length > SourcePrincipals.DomainPrefix.Length ? SourcePrincipals.Domain(principal[SourcePrincipals.DomainPrefix.Length..])
                : principal.StartsWith(SourcePrincipals.GroupPrefix, StringComparison.OrdinalIgnoreCase) && principal.Length > SourcePrincipals.GroupPrefix.Length ? SourcePrincipals.Group(principal[SourcePrincipals.GroupPrefix.Length..])
                : string.Equals(principal, SourcePrincipals.Anyone, StringComparison.OrdinalIgnoreCase) ? SourcePrincipals.Anyone
                : principal)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Take(MaximumPrincipals)];
}

/// <summary>
/// The subjects and groups that a source's principals name, as the tenant's
/// <see cref="PrismRag.Abstractions.Hosting.IPrincipalDirectory"/> resolved them (C6.3).
/// </summary>
/// <param name="Users">The subjects, by lower-case address.</param>
/// <param name="Groups">The groups as tokens name them, by the name or provider id asked for.</param>
internal sealed record DirectoryMatches(IReadOnlyDictionary<string, string> Users, IReadOnlyDictionary<string, string> Groups)
{
    /// <summary>Nothing found.</summary>
    public static DirectoryMatches None { get; } = new(new Dictionary<string, string>(), new Dictionary<string, string>());
}
