namespace Prism.Studio.Catalogue;

/// <summary>What a node type may require, as the deployment and the current workspace have it (T5.3; design 03, section 3).</summary>
/// <param name="Deployment">What the deployment has: a context plane, sandboxes, memories. A type that requires something else is absent.</param>
/// <param name="Workspace">What the workspace's policy lets it use, within the deployment's. A type that requires something else is
/// disabled, and a draft that uses it is warned (<c>CNV-302</c>).</param>
/// <param name="Bindings">The workspace's context bindings.</param>
public sealed record CapabilitySet(IReadOnlySet<string> Deployment, IReadOnlySet<string> Workspace, IReadOnlyList<string> Bindings);

/// <summary>Reads the capabilities of the deployment and of the current workspace.</summary>
public interface ICapabilityReader
{
    /// <summary>The capabilities, for the workspace of the request.</summary>
    ValueTask<CapabilitySet> ReadAsync(CancellationToken ct);
}
