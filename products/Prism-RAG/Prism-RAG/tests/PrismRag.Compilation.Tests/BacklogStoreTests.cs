using Microsoft.Extensions.DependencyInjection;
using PrismRag.Compilation.Application;
using PrismRag.Compilation.Contracts;
using PrismRag.Compilation.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Tests;

[Trait("Category", "Component")]
public sealed class BacklogStoreTests
{
    private static readonly TimeSpan _quiet = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan _lease = TimeSpan.FromMinutes(5);

    private static Task<BacklogClaim?> ClaimAsync(CompilationHarness harness, string replica, params string[] busy) =>
        harness.InAsync(services => services.GetRequiredService<BacklogStore>().ClaimAsync(replica, harness.Clock.GetUtcNow(), _quiet, _lease, busy, TestContext.Current.CancellationToken));

    [Fact]
    public async Task A_change__is_queued_once_per_dataset__kind_and_document()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var group = await harness.GroupAsync(null, ArtifactKinds.Wiki);
        var document = DocumentId.New();

        await harness.EnqueueAsync(group, document);
        harness.Clock.Advance(TimeSpan.FromSeconds(5));
        await harness.EnqueueAsync(group, document);
        await harness.EnqueueAsync(group, document, reason: BacklogReasons.Removed);
        await harness.EnqueueAsync(group, null, reason: BacklogReasons.Manual);
        await harness.EnqueueAsync(group, null, reason: BacklogReasons.Manual);
        await harness.EnqueueAsync(group, document, kind: ArtifactKinds.PageIndex);

        (await harness.CountAsync("SELECT count(*) FROM compile_backlog")).Should().Be(3, "one per document and kind, and one for the whole dataset");
        (await harness.CountAsync($"SELECT count(*) FROM compile_backlog WHERE document_id = '{document.Value}' AND kind = 'wiki' AND reason = 'removed' AND enqueued_at = '{harness.Clock.GetUtcNow():O}'")).Should().Be(1, "a later change brings the waiting one up to date");
    }

    [Fact]
    public async Task A_claim__waits_for_the_quiet_period_and_is_exclusive()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var group = await harness.GroupAsync(null, ArtifactKinds.Wiki);
        await harness.EnqueueAsync(group, DocumentId.New());
        await harness.EnqueueAsync(group, DocumentId.New());

        harness.Clock.Advance(TimeSpan.FromSeconds(30));
        var early = await ClaimAsync(harness, "one");
        harness.Clock.Advance(TimeSpan.FromSeconds(31));
        var claim = await ClaimAsync(harness, "one");
        var second = await ClaimAsync(harness, "two");

        early.Should().BeNull("the dataset changed less than a quiet period ago");
        claim.Should().NotBeNull();
        claim!.Items.Should().HaveCount(2, "the burst is claimed as one");
        claim.Workspace.Should().Be(harness.Workspace);
        claim.Kind.Should().Be(ArtifactKinds.Wiki);
        second.Should().BeNull("the dataset and kind are claimed already");
    }

    [Fact]
    public async Task A_released_claim__is_claimable_again_after_its_backoff__which_doubles()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var group = await harness.GroupAsync(null, ArtifactKinds.Wiki);
        await harness.EnqueueAsync(group, DocumentId.New());
        harness.Clock.Advance(_quiet);
        var backoff = TimeSpan.FromSeconds(30);

        var first = await ClaimAsync(harness, "one");
        await harness.InAsync(services => services.GetRequiredService<BacklogStore>().ReleaseAsync(first!, "one", harness.Clock.GetUtcNow(), backoff, TestContext.Current.CancellationToken));
        var during = await ClaimAsync(harness, "two");
        harness.Clock.Advance(backoff + TimeSpan.FromSeconds(1));
        var after = await ClaimAsync(harness, "two");
        await harness.InAsync(services => services.GetRequiredService<BacklogStore>().ReleaseAsync(after!, "two", harness.Clock.GetUtcNow(), backoff, TestContext.Current.CancellationToken));
        harness.Clock.Advance(backoff + TimeSpan.FromSeconds(1));
        var tooSoon = await ClaimAsync(harness, "three");
        harness.Clock.Advance(backoff);
        var third = await ClaimAsync(harness, "three");

        during.Should().BeNull();
        after!.Items.Single().Attempts.Should().Be(1);
        tooSoon.Should().BeNull("the second failure waits twice as long");
        third!.Items.Single().Attempts.Should().Be(2);
    }

    [Fact]
    public async Task A_change_during_a_run__survives_its_completion__and_an_expired_lease_frees_the_claim()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var group = await harness.GroupAsync(null, ArtifactKinds.Wiki);
        var changedAgain = DocumentId.New();
        await harness.EnqueueAsync(group, changedAgain);
        await harness.EnqueueAsync(group, DocumentId.New());
        harness.Clock.Advance(_quiet);
        var claim = await ClaimAsync(harness, "one");

        await harness.EnqueueAsync(group, changedAgain);
        await harness.InAsync(services => services.GetRequiredService<BacklogStore>().CompleteAsync(claim!, "one", TestContext.Current.CancellationToken));

        (await harness.CountAsync($"SELECT count(*) FROM compile_backlog WHERE document_id = '{changedAgain.Value}' AND claimed_by IS NULL")).Should().Be(1);
        (await harness.CountAsync("SELECT count(*) FROM compile_backlog")).Should().Be(1);

        harness.Clock.Advance(_quiet);
        var next = await ClaimAsync(harness, "one");
        await harness.InAsync(services => services.GetRequiredService<BacklogStore>().RenewAsync(next!, "one", harness.Clock.GetUtcNow() + _lease + _lease, TestContext.Current.CancellationToken));
        harness.Clock.Advance(_lease + TimeSpan.FromSeconds(1));
        var stillHeld = await ClaimAsync(harness, "two");
        harness.Clock.Advance(_lease);
        var taken = await ClaimAsync(harness, "two");

        stillHeld.Should().BeNull("the lease was renewed");
        taken!.Items.Single().DocumentId.Should().Be(changedAgain, "a claim whose lease ran out is free for another scheduler");
    }

    [Fact]
    public async Task A_busy_workspace__is_passed_over()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var group = await harness.GroupAsync(null, ArtifactKinds.Wiki);
        var (otherWorkspace, otherDataset) = harness.OtherDataset();
        var otherGroup = await harness.GroupAsync(otherWorkspace, ArtifactKinds.Wiki);
        await harness.EnqueueAsync(group, DocumentId.New());
        harness.Clock.Advance(TimeSpan.FromSeconds(1));
        await harness.EnqueueAsync(otherGroup, DocumentId.New(), workspace: otherWorkspace, dataset: otherDataset);
        harness.Clock.Advance(_quiet);

        var claim = await ClaimAsync(harness, "one", harness.Workspace.Value);

        claim!.Dataset.Should().Be(otherDataset);
    }
}
