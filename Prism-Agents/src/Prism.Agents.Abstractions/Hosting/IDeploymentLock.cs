namespace Prism.Agents.Hosting;

/// <summary>A lock of the whole deployment by name, so that one process at a time runs a background service of the framework, such as retention
/// (design 02, section 10). The in-memory default is a lock of the process; the PostgreSQL stores take a session advisory lock in the shared
/// database, which the database releases when the process holding it goes.</summary>
public interface IDeploymentLock
{
    /// <summary>Takes the lock, without waiting.</summary>
    /// <param name="name">The lock's name.</param>
    /// <param name="ct">Cancels the attempt.</param>
    /// <returns>The lock, held until it is disposed; null when another process holds it.</returns>
    ValueTask<IAsyncDisposable?> TryAcquireAsync(string name, CancellationToken ct);
}
