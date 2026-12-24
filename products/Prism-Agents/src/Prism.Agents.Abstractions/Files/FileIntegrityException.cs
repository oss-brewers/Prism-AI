namespace Prism.Agents.Files;

/// <summary>A stored file failed its checksum, or lacks a chunk (design 10, section 15; ART-1): code <c>file.corrupt</c>. Thrown by the stream a
/// file store opened, when the last byte has been read or a chunk is missing; the message names the file and never its content. A consumer that
/// copied the file somewhere removes what it copied.</summary>
public sealed class FileIntegrityException : AgentException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="file">The file.</param>
    /// <param name="reason">What failed, such as <c>failed its checksum</c>.</param>
    public FileIntegrityException(FileId file, string reason)
        : base(AgentErrorCatalogue.Create(AgentErrorCodes.FileCorrupt, $"The file '{file}' {reason}."))
    {
        File = file;
    }

    /// <summary>The file.</summary>
    public FileId File { get; }
}
