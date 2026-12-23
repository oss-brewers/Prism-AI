namespace Prism.Agents;

/// <summary>The settings of secrets, under <c>Prism:Agents:Secrets</c> (design 09, section 7; SEC-12).</summary>
public sealed class SecretsOptions
{
    /// <summary>How long a secret fetched from the host's provider is kept before it is fetched again, so that a rotated credential takes
    /// effect without a restart. Positive, at most one day. Default: 5 minutes.</summary>
    public TimeSpan MaxAge { get; set; } = TimeSpan.FromMinutes(5);
}
