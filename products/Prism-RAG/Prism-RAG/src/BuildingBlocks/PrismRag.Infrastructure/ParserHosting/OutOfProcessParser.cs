using System.Security.Cryptography;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;

namespace PrismRag.Infrastructure.ParserHosting;

/// <summary>
/// A parser that runs in the parser host, made to look like any other (design document 05, section 5.3). It copies the
/// source into a private folder, has a leased process parse it there, reads the parsed document the process wrote and
/// uploads the images it stored, and removes the folder whatever happened. A process that fails on a file fails the parse
/// as transient the first time and as permanent the second (FR-PARSE-040); a failure the parser reports itself keeps its
/// kind.
/// </summary>
/// <param name="parser">The parser, as this host loaded it: its descriptor and its choice of files.</param>
/// <param name="pool">The processes.</param>
/// <param name="blobs">Where the images go.</param>
/// <param name="poison">The inputs that made a process fail before.</param>
/// <param name="options">The limits and the temporary folder.</param>
public sealed class OutOfProcessParser(IDocumentParser parser, ParserHostPool pool, IBlobStore blobs, PoisonInputTracker poison, ParserHostOptions options) : IDocumentParser
{
    /// <summary>The name of the source in the private folder, before its extension.</summary>
    public const string SourceName = "source";

    /// <summary>The folder, inside the private folder, that the process writes its results to.</summary>
    public const string OutputName = "out";

    /// <inheritdoc />
    public ParserDescriptor Descriptor => parser.Descriptor;

    /// <inheritdoc />
    public bool CanParse(SourceFileInfo file, ParserOptions options) => parser.CanParse(file, options);

    /// <inheritdoc />
    public async Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);
        var directory = PrivateDirectory.Create(options.TemporaryDirectory);
        try
        {
            var source = Path.Combine(directory, string.IsNullOrEmpty(request.File.Extension) ? SourceName : $"{SourceName}.{request.File.Extension}");
            var hash = await CopyAsync(request, source, cancellationToken).ConfigureAwait(false);
            var output = Directory.CreateDirectory(Path.Combine(directory, OutputName)).FullName;
            var message = new ParseMessage
            {
                ParserId = parser.Descriptor.Id,
                Workspace = request.Workspace.ToString(),
                Document = request.Document.ToString(),
                File = new ParserHostFile(request.File.FileName, request.File.Extension, request.File.Length, request.File.MediaType, hash),
                SourcePath = source,
                OutputDirectory = output,
                Options = new ParserHostParseOptions(
                    request.Options.Settings,
                    request.Options.Language,
                    Math.Min(request.Options.MaximumPages ?? int.MaxValue, options.MaximumPages),
                    request.Options.RemoveHeadersAndFooters),
            };

            var result = await RunAsync(message, hash, progress, cancellationToken).ConfigureAwait(false);
            return await CollectAsync(result, request, output, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await PrivateDirectory.DeleteAsync(directory, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<string> CopyAsync(ParseRequest request, string path, CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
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

        return request.File.Hash?.ToHex() ?? Convert.ToHexStringLower(hash.GetHashAndReset());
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

    private async Task<ResultMessage> RunAsync(ParseMessage message, string hash, IProgress<StageProgress> progress, CancellationToken cancellationToken)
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
                reply = await lease.Child.SendAsync(message, new ProgressRelay(progress), cancellationToken).ConfigureAwait(false);
            }
            catch (ParserHostFaultException fault)
            {
                lease.MarkFaulted();
                return poison.RecordFault(hash) >= 2
                    ? throw new PermanentPortException($"The file could not be parsed: the parser host failed on it twice. {fault.Message}", fault)
                    : throw new TransientPortException($"The parser host failed while it parsed the file; the file is tried again. {fault.Message}", fault);
            }

            return reply switch
            {
                ResultMessage result => result,
                ErrorMessage { Kind: ParserHostErrorKind.Transient } error => throw new TransientPortException(error.Message),
                ErrorMessage { Kind: ParserHostErrorKind.Cancelled } => throw new OperationCanceledException("The parser host stopped the parse.", cancellationToken),
                ErrorMessage error => throw new PermanentPortException(error.Message),
                _ => throw new PermanentPortException("The parser host gave an answer that is not a result."),
            };
        }
    }

    private async Task<ParsedDocument> CollectAsync(ResultMessage result, ParseRequest request, string output, CancellationToken cancellationToken)
    {
        if (result.ResultFile is null)
        {
            throw new PermanentPortException("The parser host returned no parsed document.");
        }

        ParsedDocument parsed;
        try
        {
            parsed = ParsedDocumentSerializer.Deserialize(await File.ReadAllBytesAsync(Inside(output, result.ResultFile), cancellationToken).ConfigureAwait(false));
        }
        catch (JsonException exception)
        {
            throw new PermanentPortException($"The parser host wrote a parsed document that cannot be read: {exception.Message}", exception);
        }

        var document = BlobPrefix.ForDocument(request.Workspace, request.Document);
        foreach (var blob in result.Blobs)
        {
            if (!BlobKey.TryParse(blob.Key, out var key) || !document.Contains(key))
            {
                throw new PermanentPortException($"The parser host stored a blob under '{blob.Key}', outside the document.");
            }

            var content = File.OpenRead(Inside(output, blob.File));
            await using (content.ConfigureAwait(false))
            {
                await blobs.PutAsync(key, content, new BlobPutOptions { ContentType = blob.ContentType }, cancellationToken).ConfigureAwait(false);
            }
        }

        return parsed;
    }

    // The reports arrive on the thread that reads the process's replies and are given on as they come.
    private sealed class ProgressRelay(IProgress<StageProgress> progress) : IProgress<ProgressMessage>
    {
        public void Report(ProgressMessage value) => progress.Report(new StageProgress(value.Stage, value.Fraction, value.Message));
    }
}

/// <summary>The private folders of parser host operations: readable by this user alone, and removed after each operation.</summary>
public static class PrivateDirectory
{
    /// <summary>The start of the name of every such folder.</summary>
    public const string Prefix = "prismrag-parserhost-";

    /// <summary>Creates a folder under the root, or under the system's temporary folder when the root is null.</summary>
    public static string Create(string? root)
    {
        var parent = root ?? Path.GetTempPath();
        Directory.CreateDirectory(parent);
        var path = Path.Combine(parent, Prefix + Guid.CreateVersion7().ToString("N"));
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
        }
        else
        {
            Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    /// <summary>
    /// Removes a folder and everything in it. A process that was just stopped can hold a file a little longer, so a
    /// failure is tried again a few times.
    /// </summary>
    /// <param name="path">The folder.</param>
    /// <param name="cancellationToken">Stops the retries; a folder is normally removed whatever happened, so callers pass none.</param>
    /// <returns>False when the folder could not be removed.</returns>
    public static async Task<bool> DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }

                return true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (attempt == 10)
                {
                    return false;
                }

                await Task.Delay(TimeSpan.FromMilliseconds(100 * attempt), cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
