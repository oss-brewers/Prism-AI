namespace Prism.Agents.Storage;

/// <summary>A file of a run, opened for a caller by <c>IRunControl.OpenFileAsync</c> (design 04, section 11): its record, and its content as a
/// stream whose SHA-256 is verified as the last byte is read. Disposing it disposes the stream.</summary>
public sealed class RunFile : IAsyncDisposable, IDisposable
{
    /// <summary>Pairs a file's record with its opened content.</summary>
    /// <param name="record">The file's record.</param>
    /// <param name="content">The content, which the file now owns.</param>
    public RunFile(FileRecord record, Stream content)
    {
        Record = record ?? throw new ArgumentNullException(nameof(record));
        Content = content ?? throw new ArgumentNullException(nameof(content));
    }

    /// <summary>The file's record: its name, media type, size and SHA-256.</summary>
    public FileRecord Record { get; }

    /// <summary>The content.</summary>
    public Stream Content { get; }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => Content.DisposeAsync();

    /// <inheritdoc />
    public void Dispose() => Content.Dispose();
}
