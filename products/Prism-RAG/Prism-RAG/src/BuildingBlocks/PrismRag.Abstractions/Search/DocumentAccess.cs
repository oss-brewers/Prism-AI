using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Search;

/// <summary>
/// Document-level access in the index (FR-CON-011; design document 07, section 3.3). A chunk record of a document whose
/// source reported who may read it carries those readers in <see cref="IndexFields.AclPrincipals"/>, as platform
/// principals, with the marker <see cref="Restricted"/>; a record without the field is open to every reader of its
/// dataset. The access filter keeps a record when it is open, when the caller is one of its principals, or when the caller
/// may see every document of its dataset.
/// </summary>
public static class DocumentAccess
{
    /// <summary>
    /// The marker every restricted record carries beside its principals, so that a document whose source readers map to no
    /// platform principal is still restricted rather than open.
    /// </summary>
    public const string Restricted = "restricted";

    /// <summary>The principal of a user, by the subject their credential names.</summary>
    public static string User(string subject) => $"user:{subject}";

    /// <summary>The principal of a group, as the caller's credential names it.</summary>
    public static string Group(string group) => $"group:{group}";

    /// <summary>
    /// The value of <see cref="IndexFields.AclPrincipals"/> for a document's principals: the marker and the principals,
    /// each once and in order; none for a document open to every reader of its dataset.
    /// </summary>
    /// <param name="principals">The document's platform principals, or null for an open document.</param>
    public static string[]? Field(IReadOnlyCollection<string>? principals) =>
        principals is null ? null : [Restricted, .. principals.Where(principal => principal != Restricted).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>
    /// The filter that keeps the records a caller may read: open records, records whose principals include one of the
    /// caller's, and every record of the datasets the caller sees whole.
    /// </summary>
    /// <param name="principals">The caller's principals: their user and their groups; none for a caller who is no user.</param>
    /// <param name="unrestricted">The datasets whose every document the caller may read, such as those they own.</param>
    public static Filter Filter(IReadOnlyCollection<string> principals, IReadOnlyCollection<DatasetId> unrestricted)
    {
        ArgumentNullException.ThrowIfNull(principals);
        ArgumentNullException.ThrowIfNull(unrestricted);
        var operands = new List<Filter> { Search.Filter.Not(Search.Filter.Exists(IndexFields.AclPrincipals)) };
        var callers = principals.Where(principal => principal != Restricted).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (callers.Length > 0)
        {
            operands.Add(Search.Filter.In(IndexFields.AclPrincipals, [.. callers.Select(principal => (FilterValue)principal)]));
        }

        if (unrestricted.Count > 0)
        {
            operands.Add(Search.Filter.In(IndexFields.DatasetId, [.. unrestricted.Distinct().Select(dataset => (FilterValue)dataset.ToString())]));
        }

        return operands.Count == 1 ? operands[0] : Search.Filter.Or([.. operands]);
    }
}
