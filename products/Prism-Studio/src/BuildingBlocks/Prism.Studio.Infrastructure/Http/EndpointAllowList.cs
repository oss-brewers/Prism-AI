namespace Prism.Studio.Infrastructure.Http;

/// <summary>The operator's list of the addresses a context binding over HTTP may name (T10.1; L06, section 1): the Catalogue module refuses a binding
/// outside it, and the context plane refuses to call one, so that a workspace cannot turn Studio into a client of any address.</summary>
public static class EndpointAllowList
{
    /// <summary>The configuration key of the list: absolute addresses, each allowing itself and every address under its path.</summary>
    public const string ContextKey = "Prism:Studio:Planes:Context:AllowedEndpoints";

    /// <summary>Whether an address is well formed for a binding: absolute, <c>http</c> or <c>https</c>, with no user information, query or fragment.</summary>
    public static bool IsWellFormed(Uri? endpoint) =>
        endpoint is { IsAbsoluteUri: true } && (endpoint.Scheme == Uri.UriSchemeHttps || endpoint.Scheme == Uri.UriSchemeHttp)
        && string.IsNullOrEmpty(endpoint.UserInfo) && string.IsNullOrEmpty(endpoint.Query) && string.IsNullOrEmpty(endpoint.Fragment);

    /// <summary>Whether an address is on the list: the same scheme, host and port as an entry, and a path at or under the entry's.</summary>
    public static bool IsAllowed(Uri? endpoint, IEnumerable<string>? allowed)
    {
        if (!IsWellFormed(endpoint) || allowed is null)
        {
            return false;
        }

        foreach (var entry in allowed)
        {
            if (!Uri.TryCreate(entry?.Trim(), UriKind.Absolute, out var root) || !IsWellFormed(root))
            {
                continue;
            }

            if (string.Equals(root.Scheme, endpoint!.Scheme, StringComparison.OrdinalIgnoreCase)
                && string.Equals(root.IdnHost, endpoint.IdnHost, StringComparison.OrdinalIgnoreCase)
                && root.Port == endpoint.Port
                && Under(endpoint.AbsolutePath, root.AbsolutePath))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Under(string path, string root)
    {
        var prefix = root.TrimEnd('/');
        return prefix.Length == 0 || path.Equals(prefix, StringComparison.Ordinal) || path.StartsWith(prefix + "/", StringComparison.Ordinal);
    }
}
