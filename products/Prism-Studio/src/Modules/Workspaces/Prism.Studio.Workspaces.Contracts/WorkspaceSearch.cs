namespace Prism.Studio.Workspaces;

/// <summary>The kinds of object the search of a workspace finds (L10, section 8): the resource kinds of L08, section 3, and a run.</summary>
public static class SearchKinds
{
    /// <summary>The kinds.</summary>
    public const string Solution = "solution", Design = "design", App = "app", Tool = "tool", McpServer = "mcp_server", Skill = "skill", Prompt = "prompt", Run = "run";

    /// <summary>Every kind, in the order that results of one rank are listed.</summary>
    public static IReadOnlyList<string> All { get; } = [Solution, Design, App, Tool, McpServer, Skill, Prompt, Run];
}

/// <summary>An object that a found object belongs to, or that it is of: a design's solution, an app's design and solution, a run's app. Each of
/// its parts is given when the source knows it.</summary>
public sealed record SearchReference
{
    /// <summary>Its identifier.</summary>
    public string? Id { get; init; }

    /// <summary>Its slug, by which the web client addresses it.</summary>
    public string? Slug { get; init; }

    /// <summary>Its name.</summary>
    public string? Name { get; init; }
}

/// <summary>An object of a workspace that a search found, with what the web client needs to show it and to build its address (L10, section 8):
/// a solution at <c>solutions/{slug}</c>, a design at <c>solutions/{solution.slug}/designs/{slug}</c>, an app at <c>apps/{slug}</c>, a catalogue
/// item at its list's <c>{slug}</c>, a run at <c>runs/{id}</c>.</summary>
/// <param name="Kind">One of <see cref="SearchKinds"/>.</param>
/// <param name="Id">Its identifier.</param>
/// <param name="Name">Its name; a run's is its identifier.</param>
public sealed record SearchHit(string Kind, string Id, string Name)
{
    /// <summary>Its slug; a run has none.</summary>
    public string? Slug { get; init; }

    /// <summary>What it is for, when it says.</summary>
    public string? Description { get; init; }

    /// <summary>What it is within its kind: a design's kind (<c>agent</c>, <c>team</c>, <c>flow</c>, <c>context</c>), an app's (<c>chat</c>,
    /// <c>api</c>, …), a tool's source, a run's status.</summary>
    public string? Type { get; init; }

    /// <summary>The solution a design or an app is in.</summary>
    public SearchReference? Solution { get; init; }

    /// <summary>The design an app serves.</summary>
    public SearchReference? Design { get; init; }

    /// <summary>The app a run is of.</summary>
    public SearchReference? App { get; init; }

    /// <summary>When it last changed, when the source knows.</summary>
    public DateTimeOffset? UpdatedAt { get; init; }
}

/// <summary>What is searched for: the text, the kinds wanted, and the most objects of one kind a source answers.</summary>
/// <param name="Text">The text, trimmed.</param>
/// <param name="Kinds">The kinds wanted; every kind when empty.</param>
/// <param name="Limit">The most objects of one kind a source answers.</param>
public sealed record WorkspaceSearch(string Text, IReadOnlySet<string> Kinds, int Limit)
{
    /// <summary>The ranks, best first: the name or the slug is the text; begins with it; has a word that begins with it; contains it; or every
    /// word of the text is somewhere in the name, the slug or the description.</summary>
    public const int Exact = 0, Prefix = 1, WordPrefix = 2, Contains = 3, Mentions = 4;

    /// <summary>The words of the text, in lower case.</summary>
    public IReadOnlyList<string> Terms { get; } = [.. Text.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    /// <summary>Whether a kind is wanted.</summary>
    public bool Wants(string kind) => Kinds.Count == 0 || Kinds.Contains(kind);

    /// <summary>How well an object matches (<see cref="Exact"/> to <see cref="Mentions"/>, lower is better), whatever the case; null when it
    /// does not match.</summary>
    public int? Rank(string name, string? slug, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        var text = Text;
        if (text.Length == 0)
        {
            return null;
        }

        const StringComparison Any = StringComparison.OrdinalIgnoreCase;
        if (name.Equals(text, Any) || (slug?.Equals(text, Any) ?? false))
        {
            return Exact;
        }

        if (name.StartsWith(text, Any) || (slug?.StartsWith(text, Any) ?? false))
        {
            return Prefix;
        }

        if (Words(name).Concat(Words(slug)).Any(word => word.StartsWith(text, Any)))
        {
            return WordPrefix;
        }

        if (name.Contains(text, Any) || (slug?.Contains(text, Any) ?? false))
        {
            return Contains;
        }

        return Terms.Count > 0 && Terms.All(term => name.Contains(term, Any) || (slug?.Contains(term, Any) ?? false) || (description?.Contains(term, Any) ?? false))
            ? Mentions
            : null;
    }

    private static string[] Words(string? text) =>
        text is null ? [] : text.Split([' ', '-', '_', '.', '/', ':'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>A module's part of the search of a workspace (L10, section 8): each module finds its own objects, through the services and the checks
/// of its own list routes, so that the search reads no module's tables past its checks and finds nothing its caller may not read.</summary>
public interface IWorkspaceSearchSource
{
    /// <summary>The kinds of object the source finds.</summary>
    IReadOnlyList<string> Kinds { get; }

    /// <summary>The objects of the wanted kinds that match the text and that the ambient caller may read, at most <see cref="WorkspaceSearch.Limit"/>
    /// of each kind; nothing for a caller its lists refuse.</summary>
    ValueTask<IReadOnlyList<SearchHit>> FindAsync(WorkspaceSearch search, CancellationToken ct);
}
