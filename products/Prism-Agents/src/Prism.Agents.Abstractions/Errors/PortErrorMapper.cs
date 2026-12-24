namespace Prism.Agents;

/// <summary>Maps what an adapter throws to an <see cref="AgentError"/> (design 01, section 8). The exception's type decides the kind and
/// whether a retry can succeed; the port's codes decide the code. An exception that is not a port exception maps to <c>unexpected</c>, and
/// its message is not copied into the error, since it may carry what must not leave the process.</summary>
public static class PortErrorMapper
{
    /// <summary>Maps an exception thrown by an adapter of a port.</summary>
    /// <param name="exception">What the adapter threw.</param>
    /// <param name="codes">The codes of the port.</param>
    /// <returns>The error.</returns>
    public static AgentError Map(Exception exception, PortErrorCodes codes)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(codes);
        return exception switch
        {
            AgentException agent => agent.Error,
            ThrottledPortException throttled => Error(codes.RateLimited ?? codes.Unavailable, ErrorKind.RateLimited, throttled, throttled.RetryAfter),
            TimeoutPortException timeout => Error(codes.Timeout ?? codes.Unavailable, ErrorKind.DependencyFailed, timeout),
            TransientPortException transient => Error(codes.Unavailable, ErrorKind.DependencyFailed, transient),
            AuthenticationPortException authentication => Error(codes.AuthenticationFailed ?? codes.Unavailable, ErrorKind.DependencyFailed, authentication),
            CapabilityNotSupportedException capability => Error(codes.CapabilityMissing ?? codes.Unavailable, ErrorKind.Unprocessable, capability,
                metadata: new Dictionary<string, object?> { ["capability"] = capability.Capability }),
            PermanentPortException permanent => Error(codes.Rejected ?? codes.Unavailable, ErrorKind.Unprocessable, permanent),
            OperationCanceledException => AgentErrorCatalogue.Create(AgentErrorCodes.RunCancelled),
            _ => AgentErrorCatalogue.Create(AgentErrorCodes.Unexpected),
        };
    }

    private static AgentError Error(string code, ErrorKind kind, PortException exception, TimeSpan? retryAfter = null, IReadOnlyDictionary<string, object?>? metadata = null)
    {
        var descriptor = AgentErrorCatalogue.Get(code);
        return new AgentError(descriptor.Code, kind, exception.Message, exception.Retryable, retryAfter, metadata);
    }
}
