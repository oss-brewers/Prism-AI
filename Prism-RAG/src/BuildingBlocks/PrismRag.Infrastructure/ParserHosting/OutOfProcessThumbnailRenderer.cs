using System.Security.Cryptography;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Infrastructure.ParserHosting;

/// <summary>
/// A thumbnail renderer that runs in the parser host (WP-5.5), made to look like any other: it copies the source into a
/// private folder, has a leased process render it there, reads the image the process wrote, and removes the folder
/// whatever happened. A process that fails on a file fails the rendering as transient the first time and as permanent the
/// second, as a parse does.
/// </summary>
/// <param name="renderer">The renderer, as this host loaded it: its descriptor.</param>
/// <param name="pool">The processes.</param>
/// <param name="poison">The inputs that made a process fail before.</param>
/// <param name="options">The temporary folder.</param>
public sealed class OutOfProcessThumbnailRenderer(IThumbnailRenderer renderer, ParserHostPool pool, PoisonInputTracker poison, ParserHostOptions options) : IThumbnailRenderer
{
    /// <inheritdoc />
    public ThumbnailRendererDescriptor Descriptor => renderer.Descriptor;

    /// <inheritdoc />
    public async Task<Thumbnail?> RenderAsync(ThumbnailRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var directory = PrivateDirectory.Create(options.TemporaryDirectory);
        try
        {
            var source = Path.Combine(directory, string.IsNullOrEmpty(request.File.Extension) ? OutOfProcessParser.SourceName : $"{OutOfProcessParser.SourceName}.{request.File.Extension}");
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var file = new FileStream(source, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            await using (file.ConfigureAwait(false))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await request.Content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
            }

            var digest = Convert.ToHexStringLower(hash.GetHashAndReset());
            var output = Directory.CreateDirectory(Path.Combine(directory, OutOfProcessParser.OutputName)).FullName;
            var message = new ThumbnailMessage
            {
                RendererId = renderer.Descriptor.Id,
                File = new ParserHostFile(request.File.FileName, request.File.Extension, request.File.Length, request.File.MediaType, digest),
                SourcePath = source,
                OutputDirectory = output,
                MaximumEdge = request.MaximumEdge,
            };

            var result = await RunAsync(message, digest, cancellationToken).ConfigureAwait(false);
            if (result.ResultFile is null)
            {
                return null;
            }

            ThumbnailResult described;
            try
            {
                described = JsonSerializer.Deserialize<ThumbnailResult>(await File.ReadAllBytesAsync(Inside(output, result.ResultFile), cancellationToken).ConfigureAwait(false), ParserHostProtocol.SerializerOptions)
                    ?? throw new PermanentPortException("The parser host wrote an empty thumbnail description.");
            }
            catch (JsonException exception)
            {
                throw new PermanentPortException($"The parser host wrote a thumbnail description that cannot be read: {exception.Message}", exception);
            }

            var image = await File.ReadAllBytesAsync(Inside(output, described.File), cancellationToken).ConfigureAwait(false);
            return new Thumbnail(image, described.MediaType, described.Width, described.Height);
        }
        finally
        {
            await PrivateDirectory.DeleteAsync(directory, CancellationToken.None).ConfigureAwait(false);
        }
    }

    // The path of a file the process named, which must lie inside the folder it was given.
    private static string Inside(string directory, string relative)
    {
        var path = Path.GetFullPath(relative, directory);
        var root = Path.TrimEndingDirectorySeparator(directory) + Path.DirectorySeparatorChar;
        return path.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) && File.Exists(path)
            ? path
            : throw new PermanentPortException($"The parser host named the file '{relative}', which is not one it wrote.");
    }

    private async Task<ResultMessage> RunAsync(ThumbnailMessage message, string hash, CancellationToken cancellationToken)
    {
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
                    ? throw new PermanentPortException($"The thumbnail could not be made: the parser host failed on the file twice. {fault.Message}", fault)
                    : throw new TransientPortException($"The parser host failed while it made the thumbnail; it is tried again. {fault.Message}", fault);
            }

            return reply switch
            {
                ResultMessage result => result,
                ErrorMessage { Kind: ParserHostErrorKind.Transient } error => throw new TransientPortException(error.Message),
                ErrorMessage { Kind: ParserHostErrorKind.Cancelled } => throw new OperationCanceledException("The parser host stopped the rendering.", cancellationToken),
                ErrorMessage error => throw new PermanentPortException(error.Message),
                _ => throw new PermanentPortException("The parser host gave an answer that is not a result."),
            };
        }
    }
}
