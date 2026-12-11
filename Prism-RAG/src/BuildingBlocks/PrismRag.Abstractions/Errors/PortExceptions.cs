namespace PrismRag.Abstractions.Errors;

/// <summary>
/// The base of every exception a plugin throws from a port. Throwing one of its subclasses lets the platform
/// apply the same resilience to every provider: retry what is transient, wait when throttled, and stop at
/// once on what is permanent.
/// </summary>
public abstract class PortException : Exception
{
    /// <summary>Creates the exception.</summary>
    protected PortException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    protected PortException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and the provider's own exception as its cause.</summary>
    protected PortException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>A failure that may succeed if the same call is made again: a timeout, a dropped connection, a busy server.</summary>
public class TransientPortException : PortException
{
    /// <summary>Creates the exception.</summary>
    public TransientPortException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public TransientPortException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and the provider's own exception as its cause.</summary>
    public TransientPortException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The provider refused the call because of a rate limit or quota. It is transient, and the provider may say how long to wait.</summary>
public sealed class ThrottledPortException : TransientPortException
{
    /// <summary>Creates the exception.</summary>
    public ThrottledPortException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public ThrottledPortException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and the provider's own exception as its cause.</summary>
    public ThrottledPortException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception with the time the provider asked the caller to wait.</summary>
    public ThrottledPortException(string message, TimeSpan retryAfter, Exception? innerException = null)
        : base(message, innerException!)
    {
        RetryAfter = retryAfter;
    }

    /// <summary>How long to wait before trying again, when the provider said so.</summary>
    public TimeSpan? RetryAfter { get; }
}

/// <summary>A failure that will not go away by repeating the call: bad credentials, a missing resource, a rejected request.</summary>
public class PermanentPortException : PortException
{
    /// <summary>Creates the exception.</summary>
    public PermanentPortException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public PermanentPortException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and the provider's own exception as its cause.</summary>
    public PermanentPortException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The caller asked for something the provider has not declared it can do. The platform reads capabilities
/// before it calls, so this means a fallback is missing; it is permanent.
/// </summary>
public sealed class CapabilityNotSupportedException : PermanentPortException
{
    /// <summary>Creates the exception.</summary>
    public CapabilityNotSupportedException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public CapabilityNotSupportedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and the provider's own exception as its cause.</summary>
    public CapabilityNotSupportedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for a named capability of a named provider.</summary>
    public CapabilityNotSupportedException(string provider, string capability)
        : base($"The provider '{provider}' does not support '{capability}'.")
    {
        Provider = provider;
        Capability = capability;
    }

    /// <summary>The provider that was asked.</summary>
    public string? Provider { get; }

    /// <summary>The capability it lacks.</summary>
    public string? Capability { get; }
}

/// <summary>
/// A search store was asked for a collection it does not hold: nothing of its dimension has been indexed yet, or it was
/// dropped. It is permanent for the call; a reader treats the collection as empty, a writer ensures it first.
/// </summary>
public sealed class CollectionNotFoundException : PermanentPortException
{
    /// <summary>Creates the exception.</summary>
    public CollectionNotFoundException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public CollectionNotFoundException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and the provider's own exception as its cause.</summary>
    public CollectionNotFoundException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for a named collection, with the provider's own exception as its cause if there is one.</summary>
    public static CollectionNotFoundException For(string collection, Exception? innerException = null)
    {
        var message = $"The collection '{collection}' does not exist. Ensure it before it is used.";
        return innerException is null ? new(message) { Collection = collection } : new(message, innerException) { Collection = collection };
    }

    /// <summary>The collection that was asked for, when the provider knows it.</summary>
    public string? Collection { get; private init; }
}

/// <summary>The provider refused the credentials: a key that is wrong, expired or without the right. It is permanent.</summary>
public sealed class AuthenticationPortException : PermanentPortException
{
    /// <summary>Creates the exception.</summary>
    public AuthenticationPortException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public AuthenticationPortException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and the provider's own exception as its cause.</summary>
    public AuthenticationPortException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The provider did not answer in time. It is transient: the same call may succeed.</summary>
public sealed class TimeoutPortException : TransientPortException
{
    /// <summary>Creates the exception.</summary>
    public TimeoutPortException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public TimeoutPortException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and the provider's own exception as its cause.</summary>
    public TimeoutPortException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
