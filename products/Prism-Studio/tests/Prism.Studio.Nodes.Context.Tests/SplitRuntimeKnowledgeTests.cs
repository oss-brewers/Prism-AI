using Microsoft.Extensions.Logging.Abstractions;
using Prism.Studio.Nodes.Context.Knowledge;
using Prism.Studio.Planes;
using AgentRunId = Prism.Agents.RunId;
using TenantId = Prism.Agents.Tenancy.TenantId;

namespace Prism.Studio.Nodes.Context.Tests;

/// <summary>T10.5 in a split runtime, which asks the apps part who a run acts for and records the run's passages there (HttpRunIdentities,
/// HttpRunPassages): an apps part that cannot answer who the run acts for is knowledge that could not be had, so that the design's
/// <c>onFailure</c> decides and nothing is retrieved as no one; one that cannot record the passages leaves the answer with them, uncited.</summary>
public sealed class SplitRuntimeKnowledgeTests
{
    private static readonly KnowledgeBinding Knowledge = new("main", null, ["ds_handbook"], KnowledgeFailureMode.Continue);
    private static readonly RetrievalCall Call = new(new TenantId("acme"), new AgentRunId("run_1"), null, null, "knowledge", "knowledge");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static PlaneException Unavailable() => new(StudioErrors.Create(StudioErrors.PlaneUnavailable, "The apps part is unavailable to the runtime."));

    private sealed class AppsPartDown : IRunIdentities, IRunPassages
    {
        public ValueTask<RunIdentity?> FindAsync(WorkspaceId workspace, RunId run, CancellationToken ct) => throw Unavailable();

        public ValueTask AddAsync(WorkspaceId workspace, RunId run, IReadOnlyList<RunPassage> passages, CancellationToken ct) => throw Unavailable();

        public ValueTask<IReadOnlyList<RunPassage>> ListAsync(WorkspaceId workspace, RunId run, CancellationToken ct) => throw Unavailable();
    }

    [Fact]
    public async Task Who_the_run_acts_for_unanswered_is_knowledge_unavailable_and_nothing_is_retrieved()
    {
        var plane = new RecordingPlane(KnowledgeRig.Plane());
        var down = new AppsPartDown();
        var runtime = new KnowledgeRuntime(plane, down, NullLogger<KnowledgeRuntime>.Instance, down);

        var failed = await FluentActions.Awaiting(async () => await runtime.RetrieveAsync(Knowledge, "How much annual leave do I get?", null, Call, Ct))
            .Should().ThrowAsync<KnowledgeUnavailableException>();
        failed.Which.InnerException.Should().BeOfType<PlaneException>();
        plane.Retrievals.Should().BeEmpty("a retrieval never runs as no one");
    }

    [Fact]
    public async Task Passages_that_cannot_be_recorded_leave_the_answer_with_them_uncited()
    {
        var plane = KnowledgeRig.Plane();
        var runtime = new KnowledgeRuntime(plane, new AppsPartDown(), NullLogger<KnowledgeRuntime>.Instance,
            new FixedIdentities(new RunIdentity(new Principal(KnowledgeRig.Acme, "user:ana", PrincipalKind.User).WithPermissions(KnowledgeRuntime.ReaderPermissions))));

        var found = await runtime.RetrieveAsync(Knowledge, "How much annual leave do I get?", null, Call, Ct);

        found.Passages.Should().NotBeEmpty();
        found.Sources.Should().HaveSameCount(found.Passages);
    }
}
