namespace Prism.Agents.Tenancy;

/// <summary>Where a tenant has its runs' lifecycle events delivered (design 11, section 9, "Lifecycle deliveries"; SYS-FUNC-126): the server
/// package's optional handler posts each event to <see cref="Url"/>, signed with the secret that <see cref="SigningSecret"/> names, through the
/// guarded HTTP client (SEC-11). Nothing is delivered while <see cref="Url"/> is null, or where the host did not add the handler. Equal by value.</summary>
public sealed record LifecycleDeliverySettings
{
    /// <summary>The absolute <c>https</c> (or, where the guard allows plain text, <c>http</c>) address that receives the deliveries; none when null.
    /// It passes the outbound guard at every delivery: a private address is refused unless the deployment allows its host.</summary>
    public Uri? Url { get; init; }

    /// <summary>A reference to the secret that signs each delivery (HMAC-SHA256), read in the tenant's own scope through the host's secret provider;
    /// never the secret. Required with <see cref="Url"/>.</summary>
    public string? SigningSecret { get; init; }
}
