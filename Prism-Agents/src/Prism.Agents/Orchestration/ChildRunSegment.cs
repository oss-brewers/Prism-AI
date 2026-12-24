using Prism.Agents.Events;
using Prism.Agents.Hosting;

namespace Prism.Agents.Orchestration;

/// <summary>The segment a child run is advanced with: its parent's (design 04, section 10.2). A child has no status of its own in the run host;
/// it runs inside its parent's step, under the host that holds the parent, so its commits carry the parent's host instance, it is stopped when
/// the parent is, and its events go to the parent's host, where they are stored with the tree's and each names its own run (ORC-6).</summary>
/// <param name="parent">The segment of the parent's step.</param>
internal sealed class ChildRunSegment(IRunSegment parent) : IRunSegment
{
    public string HostInstance => parent.HostInstance;

    public bool StopRequested => parent.StopRequested;

    public IReadOnlyList<RequestAnswer> Answers => parent.Answers;

    public ValueTask EmitAsync(RunEvent runEvent, CancellationToken ct) => parent.EmitAsync(runEvent, ct);
}
