namespace PrismRag.Infrastructure.ParserHosting;

/// <summary>Why a parser host process was given up.</summary>
public enum ParserHostFaultReason
{
    /// <summary>It could not be started, or did not announce itself in time.</summary>
    StartFailed = 0,

    /// <summary>It exited while it ran an operation.</summary>
    Crashed = 1,

    /// <summary>It ran an operation past the time limit and was killed.</summary>
    TimeLimit = 2,

    /// <summary>It used more memory than the limit and was killed.</summary>
    MemoryLimit = 3,

    /// <summary>It wrote something that is not a message of the protocol, and was killed.</summary>
    ProtocolViolation = 4,
}

/// <summary>
/// A parser host process failed: it crashed, hung, used too much memory or broke the protocol. The process is gone; what
/// it wrote to standard error last is in <see cref="Diagnostics"/>.
/// </summary>
public sealed class ParserHostFaultException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ParserHostFaultException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public ParserHostFaultException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public ParserHostFaultException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for a reason.</summary>
    public ParserHostFaultException(ParserHostFaultReason reason, string message, string diagnostics = "", Exception? innerException = null)
        : base(message, innerException)
    {
        Reason = reason;
        Diagnostics = diagnostics;
    }

    /// <summary>Why the process was given up.</summary>
    public ParserHostFaultReason Reason { get; }

    /// <summary>The last lines the process wrote to standard error.</summary>
    public string Diagnostics { get; } = string.Empty;
}

/// <summary>One parser host process, as the pool sees it. It runs one operation at a time.</summary>
public interface IParserHostChild : IAsyncDisposable
{
    /// <summary>The process id.</summary>
    int ProcessId { get; }

    /// <summary>False once the process has exited or failed; the pool then replaces it.</summary>
    bool IsHealthy { get; }

    /// <summary>The operations it has run, other than pings.</summary>
    int RequestsServed { get; }

    /// <summary>
    /// Runs an operation and returns its <see cref="ResultMessage"/> or <see cref="ErrorMessage"/>. Progress is reported as
    /// it arrives. Cancellation is passed to the child, which is killed when it does not stop in time.
    /// </summary>
    /// <exception cref="ParserHostFaultException">The process crashed, ran past the time limit, used too much memory or broke the protocol.</exception>
    /// <exception cref="OperationCanceledException">The operation was cancelled.</exception>
    Task<ParserHostMessage> SendAsync(ParserHostMessage request, IProgress<ProgressMessage>? progress, CancellationToken cancellationToken);
}

/// <summary>Starts parser host processes.</summary>
public interface IParserHostChildFactory
{
    /// <summary>Starts a process and waits until it has announced itself.</summary>
    /// <exception cref="ParserHostFaultException">It could not be started or did not announce itself in time.</exception>
    Task<IParserHostChild> StartAsync(CancellationToken cancellationToken);
}
