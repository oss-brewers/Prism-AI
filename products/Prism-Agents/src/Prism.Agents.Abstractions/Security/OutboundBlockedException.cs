namespace Prism.Agents.Security;

/// <summary>The outbound guard refused a destination (design 06, section 8). Its code is <c>outbound.blocked</c>; it is not transient, since a
/// retry cannot help. The caller that knows the tenant audits it as a refused authorisation. The message names the host and the reason, never
/// a credential or a path.</summary>
public sealed class OutboundBlockedException : AgentException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="reason">Why.</param>
    /// <param name="host">The host refused; empty when the address had none.</param>
    /// <param name="message">What a person reads.</param>
    public OutboundBlockedException(OutboundBlockReason reason, string host, string message)
        : base(AgentErrorCatalogue.Create(AgentErrorCodes.OutboundBlocked, message,
            metadata: new Dictionary<string, object?> { ["reason"] = reason.ToString(), ["host"] = host ?? throw new ArgumentNullException(nameof(host)) }))
    {
        Reason = reason;
        Host = host;
    }

    /// <summary>Why the destination was refused.</summary>
    public OutboundBlockReason Reason { get; }

    /// <summary>The host refused; empty when the address had none.</summary>
    public string Host { get; }
}
