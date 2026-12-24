using Microsoft.Extensions.DependencyInjection;
using PrismRag.Compilation.Application;
using PrismRag.Compilation.Contracts;
using PrismRag.Compilation.Domain;
using PrismRag.Compilation.Infrastructure;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Tests;

[Trait("Category", "Component")]
public sealed class CompilationStatusTests
{
    private static Task<Result<CompilationStatusDto>> StatusAsync(CompilationHarness harness, DatasetId? dataset = null) =>
        harness.InAsync(services => services.GetRequiredService<IQueryHandler<CompilationStatusQuery, CompilationStatusDto>>().HandleAsync(new CompilationStatusQuery(dataset ?? harness.Dataset), TestContext.Current.CancellationToken));

    private static Task<Result<RegenerateArtifactsResponse>> RegenerateAsync(CompilationHarness harness, RegenerateArtifactsRequest request) =>
        harness.InAsync(services => services.GetRequiredService<ICommandHandler<RegenerateArtifactsCommand, RegenerateArtifactsResponse>>().HandleAsync(new RegenerateArtifactsCommand(harness.Dataset, request), TestContext.Current.CancellationToken));

    private static Task RunAsync(CompilationHarness harness, string kind, Guid group, string status, string? error = null, int minutesAgo = 0) =>
        harness.InAsync(async services =>
        {
            var context = services.GetRequiredService<CompilationDbContext>();
            var at = harness.Clock.GetUtcNow().AddMinutes(-minutesAgo);
            context.Runs.Add(new CompileRun { Id = IdFactory.System.NewGuid(), WorkspaceId = harness.Workspace, DatasetId = harness.Dataset, Kind = kind, TemplateGroupId = group, Status = status, Error = error, StartedAt = at, FinishedAt = status == CompileRunStates.Running ? null : at });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        });

    [Fact]
    public async Task The_status__reflects_the_backlog_and_the_runs()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var group = await harness.GroupAsync(null, ArtifactKinds.PageIndex, ArtifactKinds.Wiki);
        var empty = await StatusAsync(harness);
        await RunAsync(harness, ArtifactKinds.PageIndex, group, CompileRunStates.Succeeded, minutesAgo: 5);
        await RunAsync(harness, ArtifactKinds.Wiki, group, CompileRunStates.Succeeded, minutesAgo: 10);
        await RunAsync(harness, ArtifactKinds.Wiki, group, CompileRunStates.Failed, "The model timed out.", minutesAgo: 2);
        await RunAsync(harness, ArtifactKinds.Graph, group, CompileRunStates.Running);
        await harness.EnqueueAsync(group, DocumentId.New(), kind: ArtifactKinds.Timeline);
        await harness.EnqueueAsync(group, DocumentId.New(), kind: ArtifactKinds.Timeline);

        var status = (await StatusAsync(harness)).Value;

        empty.Value.Kinds.Should().BeEmpty();
        status.Dataset.Should().Be(harness.Dataset);
        status.Kinds.Select(kind => (kind.Kind, kind.State, kind.Backlog)).Should().Equal(
            (ArtifactKinds.PageIndex, "idle", 0),
            (ArtifactKinds.Graph, "running", 0),
            (ArtifactKinds.Timeline, "pending", 2),
            (ArtifactKinds.Wiki, "failed", 0));
        status.Kinds[0].LastSuccessAt.Should().Be(harness.Clock.GetUtcNow().AddMinutes(-5));
        status.Kinds[3].LastError.Should().Be("The model timed out.");
        status.Kinds[3].LastSuccessAt.Should().Be(harness.Clock.GetUtcNow().AddMinutes(-10));
    }

    [Fact]
    public async Task A_claimed_backlog__shows_as_running__and_another_workspace_s_dataset_is_not_found()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var group = await harness.GroupAsync(null, ArtifactKinds.Wiki);
        await harness.EnqueueAsync(group, DocumentId.New());
        harness.Clock.Advance(TimeSpan.FromMinutes(2));
        await harness.InAsync(services => services.GetRequiredService<BacklogStore>().ClaimAsync("one", harness.Clock.GetUtcNow(), TimeSpan.FromSeconds(60), TimeSpan.FromMinutes(5), [], TestContext.Current.CancellationToken));
        var (_, otherDataset) = harness.OtherDataset();

        var status = (await StatusAsync(harness)).Value;
        var other = await StatusAsync(harness, otherDataset);

        status.Kinds.Should().ContainSingle().Which.Should().Be(new CompilationKindStatus(ArtifactKinds.Wiki, "running", 1, null, null));
        other.Error.Code.Should().Be(CompilationErrors.DatasetNotFound);
    }

    [Fact]
    public async Task A_regeneration__queues_each_kind_with_its_last_group__and_needs_a_run_to_start_from()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var group = await harness.GroupAsync(null, ArtifactKinds.PageIndex, ArtifactKinds.Wiki);
        var nothingYet = await RegenerateAsync(harness, new RegenerateArtifactsRequest());
        var badKind = await RegenerateAsync(harness, new RegenerateArtifactsRequest { Kind = "poem" });
        await RunAsync(harness, ArtifactKinds.PageIndex, group, CompileRunStates.Succeeded);
        await RunAsync(harness, ArtifactKinds.Wiki, group, CompileRunStates.Succeeded);
        var document = DocumentId.New();

        var all = await RegenerateAsync(harness, new RegenerateArtifactsRequest());
        var one = await RegenerateAsync(harness, new RegenerateArtifactsRequest { Kind = ArtifactKinds.Wiki, Document = document });

        nothingYet.Error.Code.Should().Be(CompilationErrors.Invalid);
        badKind.Error.Code.Should().Be(CompilationErrors.Invalid);
        all.Value.Enqueued.Should().Be(2);
        one.Value.Enqueued.Should().Be(1);
        (await harness.CountAsync($"SELECT count(*) FROM compile_backlog WHERE reason = 'manual' AND template_group_id = '{group}' AND document_id IS NULL")).Should().Be(2);
        (await harness.CountAsync($"SELECT count(*) FROM compile_backlog WHERE reason = 'manual' AND document_id = '{document.Value}' AND kind = 'wiki'")).Should().Be(1);
    }

    [Fact]
    public async Task A_regeneration_of_another_workspace_s_dataset__or_of_a_missing_group__is_not_found()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var (_, otherDataset) = harness.OtherDataset();
        var missing = IdFactory.System.NewGuid();

        var regenerated = await harness.InAsync(services => services.GetRequiredService<ICommandHandler<RegenerateArtifactsCommand, RegenerateArtifactsResponse>>().HandleAsync(new RegenerateArtifactsCommand(otherDataset, new RegenerateArtifactsRequest()), TestContext.Current.CancellationToken));
        var updated = await harness.InAsync(services => services.GetRequiredService<ICommandHandler<UpdateTemplateGroupCommand, TemplateGroupDto>>().HandleAsync(new UpdateTemplateGroupCommand(missing, new TemplateGroupRequest("Gone")), TestContext.Current.CancellationToken));
        var deleted = await harness.InAsync(services => services.GetRequiredService<ICommandHandler<DeleteTemplateGroupCommand, bool>>().HandleAsync(new DeleteTemplateGroupCommand(missing), TestContext.Current.CancellationToken));
        var created = await harness.InAsync(services => services.GetRequiredService<ICommandHandler<CreateTemplateGroupCommand, TemplateGroupDto>>().HandleAsync(new CreateTemplateGroupCommand(new TemplateGroupRequest("No user")), TestContext.Current.CancellationToken));

        regenerated.Error.Code.Should().Be(CompilationErrors.DatasetNotFound);
        updated.Error.Code.Should().Be(CompilationErrors.TemplateGroupNotFound);
        deleted.Error.Code.Should().Be(CompilationErrors.TemplateGroupNotFound);
        created.Error.Kind.Should().Be(ErrorKind.Forbidden, "a group is created by a user in a workspace");
    }
}
