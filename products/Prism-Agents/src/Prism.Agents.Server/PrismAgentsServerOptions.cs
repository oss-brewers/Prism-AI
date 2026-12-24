namespace Prism.Agents.Server;

/// <summary>The limits of the routes that <see cref="PrismAgentsEndpoints.MapPrismAgents"/> maps (design 11, section 9). Each is checked when the
/// routes are mapped; a value out of range stops the mapping with the name of the setting.</summary>
public sealed class PrismAgentsServerOptions
{
    /// <summary>The default limit of a request's body: one mebibyte.</summary>
    public const long DefaultMaxRequestBodyBytes = 1024 * 1024;

    /// <summary>The largest body a request may carry; a larger one is refused with <c>request.too_large</c> before it is read. One mebibyte by default.</summary>
    public long MaxRequestBodyBytes { get; set; } = DefaultMaxRequestBodyBytes;

    /// <summary>How many event streams one caller of one tenant may hold open at once; one more is refused with <c>request.stream_limit</c>,
    /// which a client may retry once a stream has closed. Eight by default.</summary>
    public int MaxStreamsPerCaller { get; set; } = 8;

    /// <summary>How often an event stream that has nothing to send writes a comment line, so that no proxy closes it: every 15 seconds by
    /// default, as design 11, section 9 says.</summary>
    public TimeSpan KeepAliveInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>The longest <c>Idempotency-Key</c> a start may carry, in characters: 200 by default.</summary>
    public int MaxIdempotencyKeyLength { get; set; } = 200;

    /// <summary>Whether <c>/health/live</c> and <c>/health/ready</c> are mapped at the root of the application, open to every caller, when the
    /// host has added health checks (<c>AddPrismAgentsServer</c> adds Prism-Agents' own). True by default.</summary>
    public bool MapHealthChecks { get; set; } = true;

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(MaxRequestBodyBytes, 0, nameof(MaxRequestBodyBytes));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(MaxStreamsPerCaller, 0, nameof(MaxStreamsPerCaller));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(KeepAliveInterval, TimeSpan.Zero, nameof(KeepAliveInterval));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(MaxIdempotencyKeyLength, 0, nameof(MaxIdempotencyKeyLength));
    }
}
