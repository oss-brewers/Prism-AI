using System.Security.Claims;
using Prism.Agents.Internal;

namespace Prism.Agents.Tenancy;

/// <summary>What a tenant resolver reads (design 09, section 1).</summary>
/// <param name="Caller">The authenticated caller, as the host knows it; null where there is none.</param>
/// <param name="Services">The host's services.</param>
public sealed record TenantResolutionContext(ClaimsPrincipal? Caller, IServiceProvider Services)
{
    private readonly IReadOnlyDictionary<string, string> _headers = Empty;

    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The headers of the request the call came with, by name without regard to case; empty where there was none. Only a resolver
    /// made with <c>TenantResolvers.FromHeader</c> reads them, and the host accepts that resolver in the development environment only, because
    /// a header is not checked against the caller.</summary>
    public IReadOnlyDictionary<string, string> Headers
    {
        get => _headers;
        init => _headers = Frozen.Headers(value);
    }
}
