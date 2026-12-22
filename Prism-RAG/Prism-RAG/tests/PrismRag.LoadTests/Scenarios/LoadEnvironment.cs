using System.Globalization;
using PrismRag.LoadTests.Harness;

namespace PrismRag.LoadTests.Scenarios;

/// <summary>The scenarios share one deployment and one ingested corpus, and run one after the other.</summary>
[CollectionDefinition(Name)]
public sealed class LoadCollection : ICollectionFixture<LoadEnvironment>
{
    public const string Name = "Load";
}

/// <summary>
/// The deployment a run drives and its administrator's session, started once for every scenario of the run, with the
/// reference corpus of the profile ingested once into a workspace of its own, the first time a scenario asks for it.
/// </summary>
public sealed class LoadEnvironment : IAsyncLifetime
{
    private readonly SemaphoreSlim _preparing = new(1, 1);
    private ILoadDeployment? _deployment;
    private LoadSession? _session;
    private ReferenceWorkspace? _reference;

    /// <summary>The run's profile.</summary>
    public LoadProfile Profile { get; } = LoadProfile.FromEnvironment();

    /// <summary>The deployment.</summary>
    public ILoadDeployment Deployment => _deployment ?? throw new InvalidOperationException("The environment was not started.");

    /// <summary>The administrator's session.</summary>
    public LoadSession Session => _session ?? throw new InvalidOperationException("The environment was not started.");

    /// <summary>Where the reports go.</summary>
    public string Reports => LoadReport.Folder(Profile);

    /// <summary>The clock of the run.</summary>
    public static TimeProvider Time => TimeProvider.System;

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        _deployment = await LoadDeployments.StartAsync(Profile, CancellationToken.None);
        _session = await LoadSession.OpenAsync(_deployment, CancellationToken.None);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_session is not null)
        {
            await _session.DisposeAsync();
        }

        if (_deployment is not null)
        {
            await _deployment.DisposeAsync();
        }

        _preparing.Dispose();
    }

    /// <summary>
    /// The workspace of the profile's reference corpus, with the corpus ingested and an assistant on it. A deployment
    /// that holds the corpus from an earlier run (a dataset of its name with every document ingested) is used as it is.
    /// </summary>
    public async Task<ReferenceWorkspace> ReferenceAsync(CancellationToken cancellationToken)
    {
        await _preparing.WaitAsync(cancellationToken);
        try
        {
            if (_reference is null)
            {
                var corpus = Profile.Corpus;
                var workspace = await Session.WorkspaceAsync($"load {corpus.Name}", cancellationToken);
                var dataset = await workspace.DatasetAsync($"load {corpus.Name}", cancellationToken);
                var state = await workspace.StateAsync(dataset, cancellationToken);
                var started = Time.GetTimestamp();
                if (state.Succeeded == 0)
                {
                    await workspace.UploadAsync(dataset, ReferenceCorpus.Generate(corpus), cancellationToken, operation: "prepare.upload");
                }

                state = await workspace.IngestedAsync(dataset, corpus.Documents, IngestionLimit(corpus.Documents), cancellationToken);
                var assistant = await workspace.AssistantAsync($"load {corpus.Name}", dataset, cancellationToken);
                _reference = new ReferenceWorkspace(workspace, dataset, assistant, state, Time.GetElapsedTime(started));
            }

            return _reference;
        }
        finally
        {
            _preparing.Release();
        }
    }

    /// <summary>
    /// Runs a closed-loop phase: the warm-up, whose operations are recorded under <c>warm-up</c>, then the measured
    /// phase for the profile's time; the step is given the operation name to record under.
    /// </summary>
    public async Task<TimeSpan> RunAsync(int users, Func<string?, int, long, CancellationToken, Task> step, CancellationToken cancellationToken, TimeSpan? duration = null)
    {
        ArgumentNullException.ThrowIfNull(step);
        await LoadDriver.RunClosedLoopAsync(users, LoadPhase.ForDuration(Profile.WarmUp), (user, iteration, token) => step("warm-up", user, iteration, token), Time, cancellationToken);
        var started = Time.GetTimestamp();
        await LoadDriver.RunClosedLoopAsync(users, LoadPhase.ForDuration(duration ?? Profile.MeasureFor), (user, iteration, token) => step(null, user, iteration, token), Time, cancellationToken);
        return Time.GetElapsedTime(started);
    }

    /// <summary>Writes the report, then fails the scenario on any enforced gate that failed.</summary>
    public async Task FinishAsync(LoadReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        var path = await report.WriteAsync(Reports, cancellationToken);
        var output = TestContext.Current.TestOutputHelper;
        output?.WriteLine($"Report: {path}");
        foreach (var result in report.Results)
        {
            output?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{result.Gate.Requirement} {result.Gate.Name}: {result.Measured:0.###} {result.Gate.Unit} (target {result.Gate.Target}) {(result.Passed ? "pass" : result.Enforced ? "FAIL" : "fail, reported")}"));
        }

        foreach (var (name, value) in report.Notes)
        {
            output?.WriteLine($"  {name} = {Convert.ToString(value, CultureInfo.InvariantCulture)}");
        }

        report.Failures.Should().BeEmpty("every enforced gate of the {0} profile holds", Profile.Name);
    }

    // The corpus ingests at a few documents a second on one worker; the limit leaves room for a slow machine.
    private static TimeSpan IngestionLimit(int documents) => TimeSpan.FromMinutes(Math.Max(10, documents / 30.0));
}

/// <summary>The reference corpus as ingested: its workspace, dataset and assistant, and how long it took.</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="Dataset">The dataset.</param>
/// <param name="Assistant">An assistant on the dataset, in Naive mode.</param>
/// <param name="State">The dataset's documents and chunks.</param>
/// <param name="Prepared">How long it took to make ready; nothing much for a corpus ingested before.</param>
public sealed record ReferenceWorkspace(LoadWorkspace Workspace, string Dataset, string Assistant, IngestionState State, TimeSpan Prepared);
