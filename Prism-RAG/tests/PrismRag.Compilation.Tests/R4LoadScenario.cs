using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Compilation.Application;
using PrismRag.Compilation.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Tests;

/// <summary>
/// The compile backlog of the R4 load scenario (WP-8.11): 10,000 changed documents of a dataset are queued within the
/// budget, one row each, and claimed by a compiler as one burst once the dataset is quiet.
/// </summary>
[Trait("Category", "Perf")]
public sealed class R4LoadScenario
{
    /// <summary>The changed documents.</summary>
    public const int Documents = 10_000;

    private static readonly TimeSpan _queueBudget = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan _claimBudget = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_backlog_of_10000_documents__is_queued_and_claimed_as_one_burst_within_its_budget()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var group = await harness.GroupAsync(null, ArtifactKinds.Wiki);

        var started = Stopwatch.StartNew();
        await Parallel.ForEachAsync(Enumerable.Range(0, Documents), new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = TestContext.Current.CancellationToken }, async (_, _) =>
            await harness.EnqueueAsync(group, DocumentId.New()));
        var queued = started.Elapsed;
        harness.Clock.Advance(TimeSpan.FromMinutes(2));

        started.Restart();
        var claim = await harness.InAsync(services => services.GetRequiredService<BacklogStore>().ClaimAsync("load", harness.Clock.GetUtcNow(), TimeSpan.FromSeconds(60), TimeSpan.FromMinutes(5), [], TestContext.Current.CancellationToken));
        var claimed = started.Elapsed;

        TestContext.Current.SendDiagnosticMessage($"R4 backlog: {Documents} documents queued in {queued.TotalSeconds:0.0} s and claimed in {claimed.TotalSeconds:0.0} s.");
        (await harness.CountAsync("SELECT count(*) FROM compile_backlog")).Should().Be(Documents);
        claim.Should().NotBeNull();
        claim!.Items.Should().HaveCount(Documents, "the burst is claimed as one");
        queued.Should().BeLessThan(_queueBudget);
        claimed.Should().BeLessThan(_claimBudget);
    }
}
