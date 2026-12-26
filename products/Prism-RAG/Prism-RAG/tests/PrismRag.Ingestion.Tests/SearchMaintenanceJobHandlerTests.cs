using PrismRag.Abstractions.Operations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Errors;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Infrastructure;
using PrismRag.Ingestion.Maintenance;
using PrismRag.Knowledge.Contracts;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Tests;

/// <summary>An operation tracker that keeps what it was told.</summary>
internal sealed class RecordingOperations : IOperationTracker
{
    public List<(Guid Operation, string Code)> Failed { get; } = [];

    public List<Guid> Completed { get; } = [];

    public Task<Guid> StartAsync(string kind, string? resource, CancellationToken cancellationToken) => Task.FromResult(Guid.CreateVersion7());

    public Task ReportAsync(Guid operation, int percent, string? message, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task CompleteAsync(Guid operation, string? result, CancellationToken cancellationToken)
    {
        Completed.Add(operation);
        return Task.CompletedTask;
    }

    public Task FailAsync(Guid operation, Error error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(error);
        Failed.Add((operation, error.Code));
        return Task.CompletedTask;
    }
}

/// <summary>A catalogue of no datasets.</summary>
internal sealed class EmptyDatasets : IDatasetCatalog
{
    public Task<IReadOnlyList<SearchableDataset>> ReadableAsync(IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<SearchableDataset>>([]);

    public Task<IReadOnlyList<SearchableDataset>> ReadableByNameAsync(IReadOnlyCollection<string> names, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<SearchableDataset>>([]);

    public Task<IReadOnlyDictionary<DocumentId, string>> DocumentNamesAsync(IReadOnlyCollection<DocumentId> documents, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyDictionary<DocumentId, string>>(new Dictionary<DocumentId, string>());

    public Task<IReadOnlyList<SearchableDataset>> AllAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<SearchableDataset>>([]);
}

/// <summary>A catalogue that is away, as a store that stopped is.</summary>
internal sealed class AwayDatasets : IDatasetCatalog
{
    private static TransientPortException Away => new("The search store cannot be reached.");

    public Task<IReadOnlyList<SearchableDataset>> ReadableAsync(IReadOnlyCollection<DatasetId> datasets, CancellationToken cancellationToken) => throw Away;

    public Task<IReadOnlyList<SearchableDataset>> ReadableByNameAsync(IReadOnlyCollection<string> names, CancellationToken cancellationToken) => throw Away;

    public Task<IReadOnlyDictionary<DocumentId, string>> DocumentNamesAsync(IReadOnlyCollection<DocumentId> documents, CancellationToken cancellationToken) => throw Away;

    public Task<IReadOnlyList<SearchableDataset>> AllAsync(CancellationToken cancellationToken) => throw Away;
}

[Trait("Category", "Component")]
public sealed class SearchMaintenanceJobHandlerTests
{
    private readonly RecordingOperations _operations = new();

    private Task<IngestionHarness> HarnessAsync() =>
        IngestionHarness.CreateAsync(configure: services => services.AddSingleton<IOperationTracker>(_operations).AddSingleton<IDatasetCatalog, EmptyDatasets>());

    private static async Task<SearchOperation> AddAsync(IngestionHarness harness, string kind, string request, DateTimeOffset? finishedAt = null)
    {
        var row = new SearchOperation
        {
            Id = Guid.CreateVersion7(),
            WorkspaceId = harness.Workspace,
            Kind = kind,
            DatasetId = kind == SearchOperationKinds.Reembed ? harness.Dataset : null,
            Request = request,
            CreatedAt = TimeProvider.System.GetUtcNow(),
            FinishedAt = finishedAt,
        };
        await harness.InAsync(async services =>
        {
            var context = services.GetRequiredService<IngestionDbContext>();
            context.Set<SearchOperation>().Add(row);
            return await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
        return row;
    }

    private static Task<JobOutcome> HandleAsync(IngestionHarness harness, Guid operation, int attempt = 1) =>
        harness.InAsync(services => services.GetRequiredService<SearchMaintenanceJobHandler>().HandleAsync(
            new SearchMaintenanceJob(harness.Workspace, operation),
            new JobContext(SearchMaintenanceJob.Envelope(harness.Workspace, operation, IdFactory.System), attempt, 3),
            TestContext.Current.CancellationToken));

    private static Task<SearchOperation> ReadAsync(IngestionHarness harness, Guid operation) =>
        harness.InAsync(services => services.GetRequiredService<IngestionDbContext>().Set<SearchOperation>().AsNoTracking().SingleAsync(row => row.Id == operation, TestContext.Current.CancellationToken));

    [Fact]
    public async Task An_operation_that_is_not_there_or_has_ended__completes_without_running_again()
    {
        await using var harness = await HarnessAsync();
        var ended = await AddAsync(harness, SearchOperationKinds.Migrate, "{}", TimeProvider.System.GetUtcNow());

        (await HandleAsync(harness, Guid.CreateVersion7())).Should().Be(JobOutcome.Completed);
        (await HandleAsync(harness, ended.Id)).Should().Be(JobOutcome.Completed);
        _operations.Failed.Should().BeEmpty();
        _operations.Completed.Should().BeEmpty();
    }

    [Fact]
    public async Task An_operation_of_a_kind_not_known__fails_and_ends()
    {
        await using var harness = await HarnessAsync();
        var row = await AddAsync(harness, "search.unknown", "{}");

        var outcome = await HandleAsync(harness, row.Id);
        var after = await ReadAsync(harness, row.Id);

        outcome.Should().BeOfType<FailedJobOutcome>().Which.Reason.Should().Contain("search.unknown");
        _operations.Failed.Should().ContainSingle().Which.Should().Be((row.Id, "search.maintenance_failed"));
        after.FinishedAt.Should().NotBeNull();
        after.FailedAt.Should().BeNull();
    }

    [Fact]
    public async Task A_reembedding_whose_model_cannot_be_read__fails_and_keeps_its_row_to_be_carried_on()
    {
        await using var harness = await HarnessAsync();
        var row = await AddAsync(harness, SearchOperationKinds.Reembed, """{"model":"not a model reference"}""");

        var outcome = await HandleAsync(harness, row.Id);
        var after = await ReadAsync(harness, row.Id);

        outcome.Should().BeOfType<FailedJobOutcome>();
        _operations.Failed.Should().ContainSingle();
        after.FailedAt.Should().NotBeNull();
        after.FinishedAt.Should().BeNull("a failed re-embedding is carried on when it is asked for again");
    }

    [Fact]
    public async Task A_store_that_stays_away__is_tried_again__and_ends_the_operation_at_the_last_attempt()
    {
        await using var harness = await IngestionHarness.CreateAsync(configure: services => services.AddSingleton<IOperationTracker>(_operations).AddSingleton<IDatasetCatalog, AwayDatasets>());
        var row = await AddAsync(harness, SearchOperationKinds.Rebuild, "{}");

        await FluentActions.Awaiting(() => HandleAsync(harness, row.Id, attempt: 2)).Should().ThrowAsync<TransientPortException>("the queue tries it again");
        var meanwhile = (await ReadAsync(harness, row.Id)).FinishedAt;
        var failedMeanwhile = _operations.Failed.Count;
        var outcome = await HandleAsync(harness, row.Id, attempt: 3);

        (meanwhile, failedMeanwhile).Should().Be((null, 0));
        outcome.Should().BeOfType<FailedJobOutcome>().Which.Reason.Should().Contain("cannot be reached");
        _operations.Failed.Should().ContainSingle("an operation nothing works on any more is not shown as running").Which.Operation.Should().Be(row.Id);
        (await ReadAsync(harness, row.Id)).FinishedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task A_reembedding_given_up__can_be_carried_on()
    {
        await using var harness = await IngestionHarness.CreateAsync(configure: services => services.AddSingleton<IOperationTracker>(_operations).AddSingleton<IDatasetCatalog, AwayDatasets>().AddSingleton<IPlatformModelResolver>(new SearchMaintenanceUnitTests.Models()));
        var row = await AddAsync(harness, SearchOperationKinds.Reembed, """{"model":"away@main@scripted"}""");

        var outcome = await HandleAsync(harness, row.Id, attempt: 3);
        var after = await ReadAsync(harness, row.Id);

        outcome.Should().BeOfType<FailedJobOutcome>();
        (after.FailedAt is not null, after.FinishedAt).Should().Be((true, null), "asking again starts it anew, where a running one would be the answer for ever");
    }

    [Fact]
    public async Task An_operation_whose_request_cannot_be_read__fails()
    {
        await using var harness = await HarnessAsync();
        var row = await AddAsync(harness, SearchOperationKinds.Migrate, "null");

        var outcome = await HandleAsync(harness, row.Id);

        outcome.Should().BeOfType<FailedJobOutcome>().Which.Reason.Should().Contain("cannot be read");
    }
}
