namespace Prism.Agents.Sandbox.Container;

/// <summary>One acquisition of a session's container sandbox (design 10, section 3; SBX-4): what <see cref="ContainerSandboxProvider.AcquireAsync"/>
/// returns. Disposing of it gives the sandbox back to the provider, which keeps it for the session; <see cref="IsNew"/> is false when the
/// sandbox was kept from an earlier acquisition, with the files and the interpreter's state of earlier executions.</summary>
internal sealed class ContainerSandboxLease(ContainerSandboxProvider provider, ContainerSandbox sandbox, bool isNew) : ISandbox
{
    private int _released;

    /// <summary>The session's sandbox.</summary>
    public ContainerSandbox Sandbox => sandbox;

    /// <inheritdoc />
    public string Id => sandbox.Id;

    /// <inheritdoc />
    public SandboxIsolation Isolation => sandbox.Isolation;

    /// <inheritdoc />
    public string ImageDigest => sandbox.ImageDigest;

    /// <inheritdoc />
    public bool IsNew => isNew;

    /// <summary>The name of the sandbox's volume.</summary>
    public string Volume => sandbox.Volume;

    /// <inheritdoc />
    public ValueTask CopyInAsync(string name, Stream content, long length, CancellationToken ct)
    {
        Check();
        return sandbox.CopyInAsync(name, content, length, ct);
    }

    /// <inheritdoc />
    public ValueTask<SandboxExecution> ExecuteAsync(SandboxRequest request, CancellationToken ct)
    {
        Check();
        return sandbox.ExecuteAsync(request, ct);
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<SandboxFileInfo>> ListOutputAsync(CancellationToken ct)
    {
        Check();
        return sandbox.ListOutputAsync(ct);
    }

    /// <inheritdoc />
    public ValueTask<Stream> CopyOutAsync(string name, CancellationToken ct)
    {
        Check();
        return sandbox.CopyOutAsync(name, ct);
    }

    /// <summary>Gives the sandbox back to the provider, which keeps it for the session, or removes it when the session has ended.</summary>
    /// <returns>A task that completes when it is given back.</returns>
    public ValueTask DisposeAsync() => Interlocked.Exchange(ref _released, 1) == 1 ? ValueTask.CompletedTask : provider.ReleaseAsync(sandbox);

    private void Check() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _released) == 1 || sandbox.Disposed, this);
}
