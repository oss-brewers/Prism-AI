using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Prism.Studio.Canvas;

namespace Prism.Studio.Design.Designs;

/// <summary>A person, by id and name.</summary>
/// <param name="Id">Their id.</param>
/// <param name="Name">Their name.</param>
public sealed record PersonView(string Id, string Name);

/// <summary>A solution (L09, section 2.1).</summary>
public sealed record SolutionView(Guid Id, string Slug, string Name, int Designs, int Apps, DateTimeOffset UpdatedAt, PersonView UpdatedBy)
{
    /// <summary>What it is for.</summary>
    public string? Description { get; init; }

    /// <summary>Who sees it: <c>private</c> or <c>workspace</c>.</summary>
    public string Sharing { get; init; } = "private";
}

/// <summary>A design of a solution.</summary>
public sealed record DesignView(Guid Id, string Slug, string Name, CanvasKind Kind, string Solution, long DraftRevision, DateTimeOffset UpdatedAt, PersonView UpdatedBy)
{
    /// <summary>What it is for.</summary>
    public string? Description { get; init; }

    /// <summary>Its latest published version, when it has one.</summary>
    public int? LatestVersion { get; init; }

    /// <summary>A context layer's activated version.</summary>
    public int? ActiveVersion { get; init; }
}

/// <summary>Who holds a draft's lock, until when, and whether it is the caller.</summary>
public sealed record DraftLockView(PersonView Holder, DateTimeOffset Until, bool Mine);

/// <summary>A finding as the API gives it: the catalogue's message and fix in the caller's language, with its keys' arguments.</summary>
public sealed record FindingView(string Code, string Severity, string Message)
{
    /// <summary>The node it concerns.</summary>
    public string? NodeId { get; init; }

    /// <summary>Where, as a JSON Pointer into the document as sent.</summary>
    public string? Pointer { get; init; }

    /// <summary>How to fix it.</summary>
    public string? Fix { get; init; }

    /// <summary>Another node it concerns.</summary>
    public string? RelatedNodeId { get; init; }

    /// <summary>The message's arguments.</summary>
    public IReadOnlyDictionary<string, string> Arguments { get; init; } = new Dictionary<string, string>();
}

/// <summary>The server's last findings for a draft, and the document hash they were made for.</summary>
public sealed record DraftFindingsView(string? ForHash, IReadOnlyList<FindingView> Items);

/// <summary>A design's draft (L09, section 2.1).</summary>
public sealed record DraftView(Guid DesignId, CanvasKind Kind, long Revision, string DocumentHash, JsonElement Document, DraftFindingsView Findings, PersonView UpdatedBy, DateTimeOffset UpdatedAt)
{
    /// <summary>The schema version the stored draft had, when it was upgraded as it was read; it is written back at the next save.</summary>
    public string? UpgradedFrom { get; init; }

    /// <summary>The lock, when someone holds it.</summary>
    public DraftLockView? Lock { get; init; }
}

/// <summary>An accepted save.</summary>
public sealed record DraftSavedView(long Revision, string DocumentHash, DateTimeOffset UpdatedAt);

/// <summary>A save of the history: at most one a minute, kept for 30 days.</summary>
public sealed record DraftHistoryView(long Revision, string DocumentHash, DateTimeOffset UpdatedAt, PersonView UpdatedBy);

/// <summary>One save of the history with its document (<c>GET …/draft/history/{revision}</c>): what the canvas opens, compares with the draft and
/// restores by saving it as the draft.</summary>
/// <param name="Revision">The draft's revision the save made.</param>
/// <param name="DocumentHash">The hash of the document answered.</param>
/// <param name="UpdatedAt">When it was saved.</param>
/// <param name="UpdatedBy">Who saved it.</param>
/// <param name="Kind">The design's kind.</param>
/// <param name="Document">The document as it was saved.</param>
public sealed record DraftHistoryEntryView(long Revision, string DocumentHash, DateTimeOffset UpdatedAt, PersonView UpdatedBy, CanvasKind Kind, JsonElement Document)
{
    /// <summary>The schema version the stored save had, when it was upgraded as it was read.</summary>
    public string? UpgradedFrom { get; init; }
}

/// <summary>The counts of findings by severity.</summary>
public sealed record FindingCounts(int Error, int Warning, int Info);

/// <summary>The answer of <c>draft:validate</c> (L09, section 2.2).</summary>
public sealed record ValidationResultView(string ForHash, IReadOnlyList<int> PassesRun, FindingCounts Counts, IReadOnlyList<FindingView> Findings)
{
    /// <summary>The catalogue items whose registration changed since the latest version pinned them: published again, the draft uses the newer.</summary>
    public IReadOnlyList<NewerRegistrationView> Newer { get; init; } = [];
}

/// <summary>A catalogue item the latest version pinned at a registration that has changed since (T8.2).</summary>
/// <param name="Kind"><c>tool</c>.</param>
/// <param name="Slug">The item.</param>
/// <param name="Pinned">The registration the version pinned.</param>
/// <param name="Current">The registration the catalogue holds now, which a new publication would pin.</param>
/// <param name="Version">The version that pinned it.</param>
public sealed record NewerRegistrationView(string Kind, string Slug, string Pinned, string Current, int Version);

/// <summary>The body of <c>POST /solutions</c>.</summary>
public sealed record SolutionBody
{
    /// <summary>The slug; made from the name when absent.</summary>
    public string? Slug { get; init; }

    /// <summary>The name.</summary>
    public string? Name { get; init; }

    /// <summary>What it is for.</summary>
    public string? Description { get; init; }
}

/// <summary>The body of <c>POST …/designs</c>.</summary>
public sealed record DesignBody
{
    /// <summary>The slug; made from the name when absent.</summary>
    public string? Slug { get; init; }

    /// <summary>The name.</summary>
    public string? Name { get; init; }

    /// <summary>The kind: agent, team, flow or context.</summary>
    public string? Kind { get; init; }
}

/// <summary>The body of a rename: a name, a description, or both.</summary>
public sealed record RenameBody
{
    /// <summary>The new name.</summary>
    public string? Name { get; init; }

    /// <summary>The new description.</summary>
    public string? Description { get; init; }
}

/// <summary>The body of <c>PUT …/draft</c>.</summary>
public sealed record DraftBody
{
    /// <summary>The hash of the draft the document was based on.</summary>
    public string? BaseHash { get; init; }

    /// <summary>The document.</summary>
    public JsonElement? Document { get; init; }
}

/// <summary>The body of <c>draft:validate</c>: the saved draft by its hash, or a document to validate without saving.</summary>
public sealed record ValidateBody
{
    /// <summary>The hash of the saved draft to validate.</summary>
    public string? BaseHash { get; init; }

    /// <summary>A document to validate without saving it.</summary>
    public JsonElement? Document { get; init; }
}

/// <summary>The body of <c>draft:lock</c>.</summary>
public sealed record LockBody
{
    /// <summary>True to take over another person's lock, which an administrator may.</summary>
    public bool? TakeOver { get; init; }
}

/// <summary>The rules of slugs (L04, section 2): lower case letters and digits in words joined by single hyphens, starting with a letter; at most
/// 24 characters for a solution and 36 for a design.</summary>
public static partial class Slugs
{
    /// <summary>The longest slug of a solution.</summary>
    public const int Solution = 24;

    /// <summary>The longest slug of a design.</summary>
    public const int Design = 36;

    /// <summary>Whether a slug is well formed and within its length.</summary>
    public static bool IsValid(string? slug, int maxLength) => slug is { Length: > 0 } s && s.Length <= maxLength && Pattern().IsMatch(s);

    /// <summary>A slug made from a name: letters and digits, single hyphens, starting with a letter, cut to the length at a word.</summary>
    public static string From(string name, int maxLength)
    {
        var builder = new StringBuilder();
        foreach (var c in name.ToLowerInvariant())
        {
            if (char.IsAsciiLetterLower(c) || (char.IsAsciiDigit(c) && builder.Length > 0))
            {
                builder.Append(c);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().Trim('-');
        if (slug.Length > maxLength)
        {
            slug = slug[..maxLength].TrimEnd('-');
        }

        return slug.Length == 0 ? "design" : slug;
    }

    [GeneratedRegex("^[a-z][a-z0-9]*(-[a-z0-9]+)*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Pattern();
}

/// <summary>The person a principal stands for, as the design tables store them: a session's person by id; another principal by an id derived
/// from its subject, so that a development key's work is attributed consistently.</summary>
internal static class People
{
    public static Guid IdOf(Principal principal) =>
        principal.Subject.StartsWith("user:", StringComparison.Ordinal) && Guid.TryParse(principal.Subject["user:".Length..], out var user)
            ? user
            : new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(principal.Subject)).AsSpan(0, 16));

    public static Guid? PersonOf(Principal principal) =>
        principal.Subject.StartsWith("user:", StringComparison.Ordinal) && Guid.TryParse(principal.Subject["user:".Length..], out var user) ? user : null;
}
