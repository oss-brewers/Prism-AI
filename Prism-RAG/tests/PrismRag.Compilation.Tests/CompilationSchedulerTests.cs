using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using PrismRag.Compilation.Application;
using PrismRag.Compilation.Contracts;
using PrismRag.Compilation.Domain;
using PrismRag.Compilation.Infrastructure;

namespace PrismRag.Compilation.Tests;

[Trait("Category", "Component")]
public sealed class CompilationSchedulerTests
{
    private static readonly TimeSpan _quiet = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan _backoff = TimeSpan.FromSeconds(30);

    private static CompilationScheduler Scheduler(CompilationHarness harness, int perWorker = 2, int perWorkspace = 1) =>
        new(
            harness.Provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new CompilationSchedulerOptions { QuietPeriod = _quiet, Backoff = _backoff, PerWorker = perWorker, PerWorkspace = perWorkspace, PollInterval = TimeSpan.FromSeconds(5) }),
            harness.Clock,
            NullLogger<CompilationScheduler>.Instance);

    private static Task<bool> StartAsync(CompilationScheduler scheduler) => scheduler.TryStartAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task It_waits_the_quiet_period__and_compiles_a_burst_in_one_run()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var group = await harness.GroupAsync(null, ArtifactKinds.Wiki);
        var documents = new[] { harness.IndexedDocument("Solar", "Panels turn light into power."), harness.IndexedDocument("Wind", "Turbines turn wind into power."), harness.IndexedDocument("Water", "Dams hold water.") };
        foreach (var document in documents)
        {
            await harness.EnqueueAsync(group, document);
            harness.Clock.Advance(TimeSpan.FromSeconds(10));
        }

        var scheduler = Scheduler(harness);
        var early = await StartAsync(scheduler);
        harness.Clock.Advance(_quiet);
        var started = await StartAsync(scheduler);
        await scheduler.IdleAsync(TestContext.Current.CancellationToken);

        early.Should().BeFalse("the last change is not a quiet period old");
        started.Should().BeTrue();
        harness.DatasetCompiler.Plans.Should().ContainSingle().Which!.Changed.Should().BeEquivalentTo(documents);
        (await harness.CountAsync("SELECT count(*) FROM artifacts WHERE kind = 'wiki'")).Should().Be(3);
        (await harness.CountAsync("SELECT count(*) FROM compile_backlog")).Should().Be(0);
        (await harness.CountAsync("SELECT count(*) FROM compile_runs WHERE status = 'succeeded' AND counters::jsonb ->> 'documents' = '3' AND finished_at IS NOT NULL")).Should().Be(1);
        (await harness.CountAsync("SELECT count(*) FROM artifact_edges WHERE relation = 'follows'")).Should().Be(2, "the run's edges are stored between its artifacts");
        harness.DatasetCompiler.Stored.Should().Equal(0);
        scheduler.Active.Should().Be(0);
    }

    [Fact]
    public async Task The_pool__keeps_to_its_runs_per_worker_and_per_workspace()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        harness.DatasetCompiler.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var group = await harness.GroupAsync(null, ArtifactKinds.Wiki);
        var (_, second) = harness.OtherDataset(harness.Workspace);
        var (otherWorkspace, otherDataset) = harness.OtherDataset();
        var otherGroup = await harness.GroupAsync(otherWorkspace, ArtifactKinds.Wiki);
        await harness.EnqueueAsync(group, null, reason: BacklogReasons.Manual);
        harness.Clock.Advance(TimeSpan.FromSeconds(1));
        await harness.EnqueueAsync(group, null, reason: BacklogReasons.Manual, dataset: second);
        harness.Clock.Advance(TimeSpan.FromSeconds(1));
        await harness.EnqueueAsync(otherGroup, null, reason: BacklogReasons.Manual, workspace: otherWorkspace, dataset: otherDataset);
        harness.Clock.Advance(_quiet);
        var scheduler = Scheduler(harness);

        var first = await StartAsync(scheduler);
        var secondStart = await StartAsync(scheduler);
        var third = await StartAsync(scheduler);
        var active = scheduler.Active;
        for (var wait = 0; wait < 400 && harness.DatasetCompiler.Plans.Count < 2; wait++)
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        harness.DatasetCompiler.Gate.SetResult();
        await scheduler.IdleAsync(TestContext.Current.CancellationToken);
        var last = await StartAsync(scheduler);
        await scheduler.IdleAsync(TestContext.Current.CancellationToken);

        (first, secondStart, third, active).Should().Be((true, true, false, 2), "the second dataset of the busy workspace waits, and the pool is full");
        harness.DatasetCompiler.MostAtOnce.Should().Be(2);
        last.Should().BeTrue("the workspace is free again");
        harness.DatasetCompiler.Plans.Should().HaveCount(3).And.OnlyContain(plan => plan!.Regenerate);
        (await harness.CountAsync("SELECT count(*) FROM compile_backlog")).Should().Be(0);
    }

    [Fact]
    public async Task A_failed_run__releases_its_changes_for_a_retry_after_the_backoff()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        harness.DatasetCompiler.Fails = true;
        var group = await harness.GroupAsync(null, ArtifactKinds.Wiki);
        await harness.EnqueueAsync(group, harness.IndexedDocument("Solar", "Panels."));
        harness.Clock.Advance(_quiet);
        var scheduler = Scheduler(harness);

        (await StartAsync(scheduler)).Should().BeTrue();
        await scheduler.IdleAsync(TestContext.Current.CancellationToken);
        var during = await StartAsync(scheduler);
        harness.DatasetCompiler.Fails = false;
        harness.Clock.Advance(_backoff + TimeSpan.FromSeconds(1));
        var retried = await StartAsync(scheduler);
        await scheduler.IdleAsync(TestContext.Current.CancellationToken);

        during.Should().BeFalse("the changes wait out the backoff");
        retried.Should().BeTrue();
        (await harness.CountAsync("SELECT count(*) FROM compile_runs WHERE status = 'failed' AND error LIKE '%stub dataset compiler failed%'")).Should().Be(1);
        (await harness.CountAsync("SELECT count(*) FROM compile_runs WHERE status = 'succeeded'")).Should().Be(1);
        (await harness.CountAsync("SELECT count(*) FROM compile_backlog")).Should().Be(0);
    }

    [Fact]
    public async Task Two_schedulers__never_compile_the_same_dataset_and_kind_at_once()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        harness.DatasetCompiler.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var group = await harness.GroupAsync(null, ArtifactKinds.Wiki);
        await harness.EnqueueAsync(group, harness.IndexedDocument("Solar", "Panels."));
        harness.Clock.Advance(_quiet);
        var one = Scheduler(harness);
        var two = Scheduler(harness, perWorkspace: 2);

        var first = await StartAsync(one);
        var second = await StartAsync(two);
        harness.DatasetCompiler.Gate.SetResult();
        await one.IdleAsync(TestContext.Current.CancellationToken);

        (first, second).Should().Be((true, false));
        one.Replica.Should().NotBe(two.Replica);
        harness.DatasetCompiler.Plans.Should().ContainSingle();
    }

    [Fact]
    public async Task A_template_group_without_the_kind__fails_the_run()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var group = await harness.GroupAsync(null, ArtifactKinds.PageIndex);
        await harness.EnqueueAsync(group, harness.IndexedDocument("Solar", "Panels."));
        harness.Clock.Advance(_quiet);
        var scheduler = Scheduler(harness);

        (await StartAsync(scheduler)).Should().BeTrue();
        await scheduler.IdleAsync(TestContext.Current.CancellationToken);

        harness.DatasetCompiler.Plans.Should().BeEmpty();
        var run = await harness.InAsync(services => services.GetRequiredService<CompilationDbContext>().Runs.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken));
        run.Status.Should().Be("failed");
        run.Error.Should().Contain("no wiki template");
    }

    [Fact]
    public async Task A_document_scope_kind_regenerated__is_compiled_document_by_document()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var group = await harness.GroupAsync(null, ArtifactKinds.PageIndex);
        harness.IndexedDocument("Solar", "Panels turn light into power.", "Batteries store it.");
        harness.IndexedDocument("Wind", "Turbines turn wind into power.");
        harness.IndexedDocument("Empty");
        harness.IndexedDocument("Long", [.. Enumerable.Range(0, 501).Select(index => $"Sentence {index}.")]);
        await harness.EnqueueAsync(group, null, kind: ArtifactKinds.PageIndex, reason: BacklogReasons.Manual);
        harness.Clock.Advance(_quiet);
        var scheduler = Scheduler(harness);

        (await StartAsync(scheduler)).Should().BeTrue();
        await scheduler.IdleAsync(TestContext.Current.CancellationToken);

        harness.DocumentCompiler.Settings.Should().HaveCount(4);
        (await harness.CountAsync("SELECT count(*) FROM artifacts WHERE kind = 'page_index' AND document_id IS NOT NULL AND updated_reason = 'manual'")).Should().Be(3, "the empty document has no sections");
        (await harness.CountAsync("SELECT count(*) FROM artifacts WHERE title = 'Long' AND jsonb_array_length(sources) = 501")).Should().Be(1, "a document's chunks are read page by page");
    }

    [Fact]
    public async Task Running_as_a_service__it_polls_for_work_and_stops()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var group = await harness.GroupAsync(null, ArtifactKinds.Wiki);
        await harness.EnqueueAsync(group, harness.IndexedDocument("Solar", "Panels."));
        harness.Clock.Advance(_quiet);
        using var scheduler = Scheduler(harness);

        await scheduler.StartAsync(TestContext.Current.CancellationToken);
        for (var attempt = 0; attempt < 200 && harness.DatasetCompiler.Plans.IsEmpty; attempt++)
        {
            harness.Clock.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        await scheduler.StopAsync(TestContext.Current.CancellationToken);

        harness.DatasetCompiler.Plans.Should().ContainSingle();
    }

    [Fact]
    public void The_settings__are_checked()
    {
        new CompilationSchedulerOptions().Problem().Should().BeNull();
        new CompilationSchedulerOptions { QuietPeriod = TimeSpan.FromSeconds(-1) }.Problem().Should().Contain("QuietPeriod");
        new CompilationSchedulerOptions { Lease = TimeSpan.Zero }.Problem().Should().Contain("Lease");
        new CompilationSchedulerOptions { PerWorkspace = 0 }.Problem().Should().Contain("PerWorkspace");
    }

    [Fact]
    public async Task A_kind_no_compiler_makes__fails_the_run()
    {
        await using var harness = await CompilationHarness.CreateAsync(withDatasetCompiler: false);
        var group = await harness.GroupAsync(null, ArtifactKinds.PageIndex);
        await harness.InAsync(async services =>
        {
            var context = services.GetRequiredService<CompilationDbContext>();
            context.Templates.Add(new Template { Id = SharedKernel.Ids.IdFactory.System.NewGuid(), WorkspaceId = harness.Workspace, GroupId = group, Kind = ArtifactKinds.Wiki });
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
        await harness.EnqueueAsync(group, harness.IndexedDocument("Solar", "Panels."));
        harness.Clock.Advance(_quiet);
        var scheduler = Scheduler(harness);

        (await StartAsync(scheduler)).Should().BeTrue();
        await scheduler.IdleAsync(TestContext.Current.CancellationToken);

        (await harness.CountAsync("SELECT count(*) FROM compile_runs WHERE status = 'failed' AND error LIKE 'No compiler of wiki%'")).Should().Be(1);
    }

    [Fact]
    public async Task Artifacts_the_store_cannot_keep__fail_the_run__which_is_recorded__and_release_the_changes()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        harness.DatasetCompiler.KeyPrefix = new string('k', 600);
        var group = await harness.GroupAsync(null, ArtifactKinds.Wiki);
        await harness.EnqueueAsync(group, harness.IndexedDocument("Solar", "Panels."));
        harness.Clock.Advance(_quiet);
        var scheduler = Scheduler(harness);

        (await StartAsync(scheduler)).Should().BeTrue();
        await scheduler.IdleAsync(TestContext.Current.CancellationToken);

        var run = await harness.InAsync(services => services.GetRequiredService<CompilationDbContext>().Runs.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken));
        (run.Status, run.FinishedAt is null).Should().Be(("failed", false));
        run.Error.Should().Contain("could not be stored");
        (await harness.CountAsync("SELECT count(*) FROM compile_backlog WHERE attempts = 1 AND claimed_by IS NULL")).Should().Be(1);
        (await harness.CountAsync("SELECT count(*) FROM artifacts")).Should().Be(0);
    }

    [Fact]
    public async Task A_long_run__renews_its_claim()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        harness.DatasetCompiler.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var group = await harness.GroupAsync(null, ArtifactKinds.Wiki);
        await harness.EnqueueAsync(group, harness.IndexedDocument("Solar", "Panels."));
        harness.Clock.Advance(_quiet);
        var scheduler = Scheduler(harness);
        (await StartAsync(scheduler)).Should().BeTrue();
        for (var wait = 0; wait < 400 && harness.DatasetCompiler.Plans.IsEmpty; wait++)
        {
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        var claimed = harness.Clock.GetUtcNow() + TimeSpan.FromMinutes(5);
        harness.Clock.Advance(TimeSpan.FromMinutes(2));
        var renewed = false;
        for (var wait = 0; wait < 400 && !renewed; wait++)
        {
            renewed = await harness.CountAsync($"SELECT count(*) FROM compile_backlog WHERE claimed_until > '{claimed:O}'") == 1;
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        harness.DatasetCompiler.Gate.SetResult();
        await scheduler.IdleAsync(TestContext.Current.CancellationToken);

        renewed.Should().BeTrue("the claim is renewed at a third of its lease while the run goes on");
    }

    [Fact]
    public async Task A_failure_to_reach_the_store__is_logged_and_released__and_the_loop_goes_on()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var group = await harness.GroupAsync(null, ArtifactKinds.Wiki);
        await harness.EnqueueAsync(group, harness.IndexedDocument("Solar", "Panels."));
        harness.Clock.Advance(_quiet);
        var scopes = new FailingScopes(harness.Provider.GetRequiredService<IServiceScopeFactory>(), failOn: [2]);
        var scheduler = new CompilationScheduler(scopes, Options.Create(new CompilationSchedulerOptions { QuietPeriod = _quiet, Backoff = _backoff }), harness.Clock, NullLogger<CompilationScheduler>.Instance);

        (await StartAsync(scheduler)).Should().BeTrue();
        await scheduler.IdleAsync(TestContext.Current.CancellationToken);

        harness.DatasetCompiler.Plans.Should().BeEmpty();
        (await harness.CountAsync("SELECT count(*) FROM compile_backlog WHERE attempts = 1 AND claimed_by IS NULL")).Should().Be(1, "the run that could not start released its changes");

        var looping = new FailingScopes(harness.Provider.GetRequiredService<IServiceScopeFactory>(), failOn: [1]);
        using var service = new CompilationScheduler(looping, Options.Create(new CompilationSchedulerOptions { PollInterval = TimeSpan.FromSeconds(5) }), harness.Clock, NullLogger<CompilationScheduler>.Instance);
        await service.StartAsync(TestContext.Current.CancellationToken);
        for (var wait = 0; wait < 400 && looping.Calls < 2; wait++)
        {
            harness.Clock.Advance(TimeSpan.FromSeconds(5));
            await Task.Delay(25, TestContext.Current.CancellationToken);
        }

        await service.StopAsync(TestContext.Current.CancellationToken);
        looping.Calls.Should().BeGreaterThan(1, "a failed look for work is tried again at the next poll");
    }

    [Fact]
    public async Task A_host_without_the_compilation_role__runs_no_scheduler()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var roles = PrismRag.Infrastructure.Hosting.HostRoleOptions.FromConfiguration(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), PrismRag.Infrastructure.Hosting.HostKind.Api);
        using var scheduler = new CompilationScheduler(harness.Provider.GetRequiredService<IServiceScopeFactory>(), Options.Create(new CompilationSchedulerOptions()), harness.Clock, NullLogger<CompilationScheduler>.Instance, new PrismRag.Infrastructure.Hosting.RoleGate(roles));

        await scheduler.StartAsync(TestContext.Current.CancellationToken);

        await scheduler.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        harness.DatasetCompiler.Plans.Should().BeEmpty();
        await scheduler.StopAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>A scope factory that fails on the calls given, counting from one, as a store out of reach would.</summary>
    private sealed class FailingScopes(IServiceScopeFactory inner, int[] failOn) : IServiceScopeFactory
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public IServiceScope CreateScope() =>
            failOn.Contains(Interlocked.Increment(ref _calls)) ? throw new InvalidOperationException("The store is out of reach.") : inner.CreateScope();
    }
}
