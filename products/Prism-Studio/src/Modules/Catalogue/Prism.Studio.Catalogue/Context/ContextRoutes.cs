using System.Collections.Frozen;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Prism.Studio.Catalogue.Context;

/// <summary>One route of Prism-RAG that forwarding may carry: its method and path template, as Prism-RAG's description gives them.</summary>
public sealed record ContextRoute(string Method, string Template, string Tag)
{
    /// <summary>Whether the route reads only: a <c>GET</c> or a <c>HEAD</c>.</summary>
    public bool Reads => Method is "GET" or "HEAD";
}

/// <summary>The allow-list of forwarding (L06, section 7.2, step 2): the route templates of Prism-RAG's published description, which the build embeds
/// from <c>products/Prism-RAG/Prism-RAG/openapi/v1.json</c>, with the administration routes left out. A path that matches none is not forwarded.</summary>
public static partial class ContextRoutes
{
    /// <summary>The name of the embedded description.</summary>
    public const string ResourceName = "Prism.Studio.Catalogue.Context.prism-rag-v1.json";

    /// <summary>The tags of the description whose routes are never forwarded: Prism-RAG's administration, its keys, its webhooks, its sharing (which
    /// Studio's grants decide) and its system information.</summary>
    public static IReadOnlySet<string> ExcludedTags { get; } = new[] { "Administration", "API keys", "Webhooks", "Access", "System" }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Paths never forwarded whatever their tag: the administration routes, and the address a sign-in provider calls back.</summary>
    public static IReadOnlyList<string> ExcludedPrefixes { get; } = ["/rag/v1/admin/", "/rag/v1/oauth/"];

    private static readonly Lazy<(IReadOnlyList<ContextRoute> Routes, IReadOnlyList<(ContextRoute Route, Regex Pattern)> Patterns, string Version)> Loaded = new(Load);

    /// <summary>The routes forwarding carries.</summary>
    public static IReadOnlyList<ContextRoute> Allowed => Loaded.Value.Routes;

    /// <summary>The API version of the embedded description.</summary>
    public static string DescriptionVersion => Loaded.Value.Version;

    /// <summary>The allowed route a request matches, or null.</summary>
    /// <param name="method">The request's method.</param>
    /// <param name="path">The path after <c>/context/{binding}</c>, as the client sent it, starting with <c>/</c>.</param>
    public static ContextRoute? Match(string method, string path)
    {
        ArgumentNullException.ThrowIfNull(method);
        if (string.IsNullOrEmpty(path) || !path.StartsWith('/') || path.Contains("/../", StringComparison.Ordinal) || path.EndsWith("/..", StringComparison.Ordinal)
            || path.Contains("//", StringComparison.Ordinal))
        {
            return null;
        }

        var wanted = string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase) ? "GET" : method.ToUpperInvariant();
        foreach (var (route, pattern) in Loaded.Value.Patterns)
        {
            if (route.Method == wanted && pattern.IsMatch(path))
            {
                return route;
            }
        }

        return null;
    }

    /// <summary>Whether a route is one forwarding never carries.</summary>
    public static bool IsExcluded(string template, IEnumerable<string> tags)
    {
        ArgumentNullException.ThrowIfNull(template);
        return ExcludedPrefixes.Any(p => template.StartsWith(p, StringComparison.Ordinal)) || tags.Any(ExcludedTags.Contains);
    }

    private static (IReadOnlyList<ContextRoute>, IReadOnlyList<(ContextRoute, Regex)>, string) Load()
    {
        using var stream = typeof(ContextRoutes).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The build embeds Prism-RAG's description as {ResourceName}; it is missing.");
        using var document = JsonDocument.Parse(stream);
        var routes = new List<ContextRoute>();
        foreach (var path in document.RootElement.GetProperty("paths").EnumerateObject())
        {
            foreach (var operation in path.Value.EnumerateObject().Where(o => o.Name is "get" or "post" or "put" or "patch" or "delete"))
            {
                var tags = operation.Value.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Array ? t.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList() : [];
                if (!IsExcluded(path.Name, tags))
                {
                    routes.Add(new ContextRoute(operation.Name.ToUpperInvariant(), path.Name, tags.FirstOrDefault() ?? string.Empty));
                }
            }
        }

        // A literal segment wins over a parameter: /templates/{kind}/builtin/{name} before /templates/{kind}/{name}/… of the same length.
        var ordered = routes.OrderByDescending(r => Parameter().Replace(r.Template, string.Empty).Length).ToList();
        var patterns = ordered.Select(r => (r, new Regex("^" + string.Concat(Parameter().Split(r.Template).Select((part, i) => i % 2 == 0 ? Regex.Escape(part) : "[^/]+")) + "$",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)))).ToList();
        var version = document.RootElement.TryGetProperty("info", out var info) && info.TryGetProperty("version", out var v) ? v.GetString() ?? string.Empty : string.Empty;
        return (routes, patterns, version);
    }

    [GeneratedRegex(@"\{([^}]+)\}")]
    private static partial Regex Parameter();
}
