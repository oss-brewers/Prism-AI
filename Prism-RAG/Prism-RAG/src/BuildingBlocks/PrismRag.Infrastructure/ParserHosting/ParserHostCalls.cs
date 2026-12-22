using System.Security.Cryptography;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Infrastructure.ParserHosting;

/// <summary>
/// What the operations sent to the parser host share besides parsing: a leased process, the failures of a process (transient
/// the first time for an input, permanent the second), the kinds of the failures an operation reports, and the files it
/// names, which must lie inside its folder.
/// </summary>
public static class ParserHostCalls
{
    /// <summary>Sends an operation to a leased process and answers its result.</summary>
    /// <param name="pool">The processes.</param>
    /// <param name="poison">The inputs that made a process fail before.</param>
    /// <param name="message">The operation.</param>
    /// <param name="hash">The SHA-256 of the input, by which its failures are counted.</param>
    /// <param name="what">What the operation does, for the messages: "render the pages".</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public static async Task<ResultMessage> RunAsync(ParserHostPool pool, PoisonInputTracker poison, ParserHostMessage message, string hash, string what, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pool);
        ArgumentNullException.ThrowIfNull(poison);
        ParserHostLease lease;
        try
        {
            lease = await pool.LeaseAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (ParserHostFaultException fault)
        {
            throw new TransientPortException($"The parser host could not be started: {fault.Message}", fault);
        }

        await using (lease.ConfigureAwait(false))
        {
            ParserHostMessage reply;
            try
            {
                reply = await lease.Child.SendAsync(message, null, cancellationToken).ConfigureAwait(false);
            }
            catch (ParserHostFaultException fault)
            {
                lease.MarkFaulted();
                return poison.RecordFault(hash) >= 2
                    ? throw new PermanentPortException($"The parser host could not {what}: it failed on the file twice. {fault.Message}", fault)
                    : throw new TransientPortException($"The parser host failed while it tried to {what}; it is tried again. {fault.Message}", fault);
            }

            return reply switch
            {
                ResultMessage result => result,
                ErrorMessage { Kind: ParserHostErrorKind.Transient } error => throw new TransientPortException(error.Message),
                ErrorMessage { Kind: ParserHostErrorKind.Cancelled } => throw new OperationCanceledException("The parser host stopped the operation.", cancellationToken),
                ErrorMessage error => throw new PermanentPortException(error.Message),
                _ => throw new PermanentPortException("The parser host gave an answer that is not a result."),
            };
        }
    }

    /// <summary>The path of a file the process named, which must lie inside the folder it was given.</summary>
    /// <exception cref="PermanentPortException">The file lies outside the folder or does not exist.</exception>
    public static string Inside(string directory, string relative)
    {
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(relative);
        var path = Path.GetFullPath(relative, directory);
        var root = Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar;
        return path.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) && File.Exists(path)
            ? path
            : throw new PermanentPortException($"The parser host named the file '{relative}', which is not one it wrote.");
    }

    /// <summary>Copies a source into the private folder, answering the SHA-256 of its content.</summary>
    public static async Task<string> CopyAsync(Stream content, string path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await using (file.ConfigureAwait(false))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
