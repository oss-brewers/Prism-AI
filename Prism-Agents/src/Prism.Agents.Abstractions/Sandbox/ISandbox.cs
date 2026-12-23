namespace Prism.Agents.Sandbox;

/// <summary>One sandbox, which belongs to one tenant and one session (design 10, sections 1 and 3; SBX-4). Disposing of it releases it to its
/// provider, which keeps it for the session or destroys it with its files.</summary>
public interface ISandbox : IAsyncDisposable
{
    /// <summary>The sandbox's id, unique within its provider.</summary>
    string Id { get; }

    /// <summary>The isolation level as established for this sandbox, not as configured (SBX-3); what its audit record states.</summary>
    SandboxIsolation Isolation { get; }

    /// <summary>The digest of the image the sandbox runs.</summary>
    string ImageDigest { get; }

    /// <summary>False when the session's sandbox was kept from an earlier acquisition, so files and state of earlier executions are there.</summary>
    bool IsNew { get; }

    /// <summary>Copies a file into the work folder. Refused above the file limit.</summary>
    /// <param name="name">The name, relative to the work folder.</param>
    /// <param name="content">The content.</param>
    /// <param name="length">The content's length in bytes.</param>
    /// <param name="ct">Cancels the copy.</param>
    /// <returns>A task that completes when the file is in place.</returns>
    ValueTask CopyInAsync(string name, Stream content, long length, CancellationToken ct);

    /// <summary>Runs one program. A program that fails is a result, not an exception.</summary>
    /// <param name="request">The program and its inputs.</param>
    /// <param name="ct">Cancels the execution; the program is stopped.</param>
    /// <returns>What it returned.</returns>
    ValueTask<SandboxExecution> ExecuteAsync(SandboxRequest request, CancellationToken ct);

    /// <summary>Lists the files in the work folder.</summary>
    /// <param name="ct">Cancels the listing.</param>
    /// <returns>The files.</returns>
    ValueTask<IReadOnlyList<SandboxFileInfo>> ListOutputAsync(CancellationToken ct);

    /// <summary>Copies a file out of the work folder. Refused above the file limit.</summary>
    /// <param name="name">The name, relative to the work folder.</param>
    /// <param name="ct">Cancels the copy.</param>
    /// <returns>The content, which the caller disposes of.</returns>
    ValueTask<Stream> CopyOutAsync(string name, CancellationToken ct);
}
