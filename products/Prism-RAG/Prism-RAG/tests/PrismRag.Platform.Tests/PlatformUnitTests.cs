using PrismRag.Abstractions.Operations;
using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Plugins;
using PrismRag.Infrastructure.Http;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Platform.Administration;
using PrismRag.Platform.Application;
using PrismRag.Platform.Contracts;
using PrismRag.Platform.Tests;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;

[assembly: PrismRagPlugin(typeof(SickQueuePlugin))]

namespace PrismRag.Platform.Tests;

/// <summary>
/// The checks of a workspace's trace export endpoint and headers (FR-ADM-009) before anything is stored: an absolute
/// HTTPS address without credentials, query or fragment and off the private networks, unless the deployment allows
/// them; at most twenty headers, each a token name the exporter does not set itself, with a value on one line.
/// </summary>
[Trait("Category", "Unit")]
public sealed class TraceExportCheckTests
{
    private static readonly Dictionary<string, string> _noHeaders = [];

    [Theory]
    [InlineData("https://collector.example.test/v1")]
    [InlineData("  https://collector.example.test  ")]
    [InlineData("https://203.0.113.10:4318")]
    public void Check__accepts_a_public_https_address(string endpoint) =>
        TraceExportService.Check(endpoint, _noHeaders, new OutboundHttpOptions()).Should().BeNull();

    [Theory]
    [InlineData(null)]
    [InlineData("collector.example.test")]
    [InlineData("https://user:pass@collector.example.test")]
    [InlineData("https://collector.example.test/?token=x")]
    [InlineData("https://collector.example.test/#part")]
    [InlineData("http://collector.example.test")]
    [InlineData("ftp://collector.example.test")]
    [InlineData("https://localhost:4318")]
    [InlineData("https://10.1.2.3:4318")]
    public void Check__refuses_an_address_that_is_not_absolute_https_public_and_plain(string? endpoint)
    {
        var refused = TraceExportService.Check(endpoint, _noHeaders, new OutboundHttpOptions());

        refused!.Code.Should().Be(TraceExportErrorCodes.Invalid);
        refused.Errors.Should().ContainSingle().Which.Key.Should().Be("endpoint");
    }

    [Fact]
    public void Check__refuses_an_address_longer_than_the_limit() =>
        TraceExportService.Check("https://collector.example.test/" + new string('a', TraceExportService.MaximumEndpointLength), _noHeaders, new OutboundHttpOptions())!.Errors.Should().ContainSingle();

    [Fact]
    public void Check__lets_a_closed_deployment_reach_http_and_private_addresses__or_one_allowed_host()
    {
        var closed = new OutboundHttpOptions { AllowPrivateNetworks = true };
        var allowed = new OutboundHttpOptions();
        allowed.AllowedHosts.Add("Collector.Internal");

        TraceExportService.Check("http://10.1.2.3:4318", _noHeaders, closed).Should().BeNull();
        TraceExportService.Check("http://collector.internal:4318", _noHeaders, allowed).Should().BeNull();
        TraceExportService.Check("http://other.internal:4318", _noHeaders, allowed).Should().NotBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("Bad Name")]
    [InlineData("Host")]
    [InlineData("content-type")]
    public void Check__refuses_a_header_name_that_is_not_a_token_or_is_the_exporter_s_own(string name)
    {
        var refused = TraceExportService.Check("https://collector.example.test", new Dictionary<string, string> { [name] = "value" }, new OutboundHttpOptions());

        refused!.Errors.Should().ContainSingle().Which.Key.Should().Be("headers");
    }

    [Fact]
    public void Check__refuses_a_header_name_longer_than_a_hundred_characters() =>
        TraceExportService.Check("https://collector.example.test", new Dictionary<string, string> { [new string('x', 101)] = "value" }, new OutboundHttpOptions())!.Errors.Should().ContainSingle();

    [Theory]
    [InlineData("")]
    [InlineData("two\r\nlines")]
    [InlineData("nul\0byte")]
    [InlineData(TraceExportHeaders.Mask)]
    public void Check__refuses_a_header_value_that_is_empty_on_two_lines_or_the_mask__naming_the_header_only(string value)
    {
        var refused = TraceExportService.Check("https://collector.example.test", new Dictionary<string, string> { ["x-api-key"] = value }, new OutboundHttpOptions());

        refused!.Errors.Should().ContainSingle().Which.Key.Should().Be("headers.x-api-key");
    }

    [Fact]
    public void Check__refuses_a_header_value_longer_than_the_limit__and_more_headers_than_allowed()
    {
        var tooLong = TraceExportService.Check("https://collector.example.test", new Dictionary<string, string> { ["x-long"] = new string('v', TraceExportService.MaximumHeaderLength + 1) }, new OutboundHttpOptions());
        var tooMany = TraceExportService.Check("https://collector.example.test", Enumerable.Range(0, TraceExportHeaders.MaximumCount + 1).ToDictionary(index => $"x-h{index}", _ => "v"), new OutboundHttpOptions());

        tooLong!.Errors.Should().ContainSingle();
        tooMany!.Errors.Should().ContainSingle().Which.Key.Should().Be("headers");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("""{ "Endpoint": "" }""")]
    [InlineData("null")]
    public void Parse__a_row_it_cannot_read__is_nothing(string json) =>
        TraceExportService.Parse(json).Should().BeNull();

    [Fact]
    public async Task A_path_naming_another_workspace_than_the_request_s__is_refused_before_anything_is_read()
    {
        var acting = WorkspaceId.New();
        var named = WorkspaceId.New();

        // Nothing but the request's workspace is given: the refusal comes before the database, the secrets or the registry.
        var service = new TraceExportService(null!, null!, new Acting(acting), null!, null!, Microsoft.Extensions.Options.Options.Create(new OutboundHttpOptions()), TimeProvider.System);

        var read = await service.GetAsync(named, TestContext.Current.CancellationToken);
        var set = await service.SetAsync(named, new SetTraceExportRequest("https://collector.example.test", null), TestContext.Current.CancellationToken);
        var deleted = await service.DeleteAsync(named, TestContext.Current.CancellationToken);
        var tested = await service.TestAsync(named, TestContext.Current.CancellationToken);

        new[] { read.Error, set.Error, deleted.Error, tested.Error }.Should().AllSatisfy(error => error.Code.Should().Be(TraceExportErrorCodes.WorkspaceMismatch));
    }

    private sealed class Acting(WorkspaceId workspace) : PrismRag.Abstractions.Access.IWorkspaceContext
    {
        public WorkspaceId? Current => workspace;

        public UserId? User => null;

        public WorkspaceRole? Role => null;

        public bool IsSystem => false;
    }
}

/// <summary>The archive of a workspace export (NFR-PRIV-004): paths made safe for any file system, and names that come twice kept with a suffix.</summary>
[Trait("Category", "Unit")]
public sealed class ZipExportWriterTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("datasets/report.pdf", "datasets/report.pdf")]
    [InlineData("\\datasets\\\\report.pdf", "datasets/report.pdf")]
    [InlineData("a:b*c?d\"e<f>g|h\u0001i.txt", "a_b_c_d_e_f_g_h_i.txt")]
    public void Normalize__keeps_relative_segments__and_replaces_characters_a_file_system_refuses(string path, string expected) =>
        ZipExportWriter.Normalize(path).Should().Be(expected);

    [Theory]
    [InlineData("///")]
    [InlineData("datasets/../secrets")]
    [InlineData("./manifest.json")]
    public void Normalize__refuses_a_path_without_segments_or_with_a_step_up(string path) =>
        FluentActions.Invoking(() => ZipExportWriter.Normalize(path)).Should().Throw<ArgumentException>();

    [Fact]
    public async Task Writes__every_kind_of_entry__and_keeps_names_that_come_twice_with_a_suffix()
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var writer = new ZipExportWriter(archive);
            await writer.WriteJsonAsync("files/a.json", new { name = "first" }, Cancellation);
            await writer.WriteJsonAsync("files/a.json", null!, Cancellation);
            await writer.WriteJsonAsync("files/a.json", 3, Cancellation);
            await writer.WriteJsonLinesAsync("files/README", Lines(), Cancellation);
            using var content = new MemoryStream(Encoding.UTF8.GetBytes("plain text"));
            await writer.WriteFileAsync("files/README", content, Cancellation);
            using var dotted = new MemoryStream([1]);
            await writer.WriteFileAsync("files.d/notes", dotted, Cancellation);
            using var again = new MemoryStream([2]);
            await writer.WriteFileAsync("files.d/notes", again, Cancellation);
        }

        buffer.Position = 0;
        using var read = new ZipArchive(buffer, ZipArchiveMode.Read);
        read.Entries.Select(entry => entry.FullName).Should().Equal("files/a.json", "files/a (2).json", "files/a (3).json", "files/README", "files/README (2)", "files.d/notes", "files.d/notes (2)");
        using var lines = new StreamReader(await read.GetEntry("files/README")!.OpenAsync(Cancellation));
        (await lines.ReadToEndAsync(Cancellation)).Should().Be("{\"n\":1}\n{\"n\":2}\n");
        using var nothing = new StreamReader(await read.GetEntry("files/a (2).json")!.OpenAsync(Cancellation));
        (await nothing.ReadToEndAsync(Cancellation)).Should().Be("null");
    }

    private static async IAsyncEnumerable<object> Lines()
    {
        await Task.Yield();
        yield return new { n = 1 };
        yield return new { n = 2 };
    }
}

/// <summary>
/// The quotas and retention of a host without a database (FR-ADM-007, FR-ADM-012): every admission passes, nothing is
/// counted or measured, and nothing is swept or purged.
/// </summary>
[Trait("Category", "Unit")]
public sealed class PlatformWithoutDatabaseTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Quotas__admit_everything__and_show_every_quota_without_limits()
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var quotas = new QuotaService(services.GetRequiredService<IServiceScopeFactory>(), new NoSettings(), [], TimeProvider.System, NullLogger<QuotaService>.Instance);
        var workspace = WorkspaceId.New();

        var admitted = await quotas.AdmitAsync(workspace, QuotaAdmissionPoint.Upload, new QuotaDemand(StorageBytes: long.MaxValue, Documents: 1), Cancellation);
        var shown = await quotas.GetAsync(workspace, Cancellation);
        var measured = await quotas.UsedAsync(workspace, QuotaKind.Storage, Cancellation);

        admitted.IsSuccess.Should().BeTrue();
        shown.Quotas.Should().HaveCount(QuotaKinds.All.Count).And.AllSatisfy(quota => quota.Should().BeEquivalentTo(new { Used = 0L, SoftLimit = (long?)null, HardLimit = (long?)null, State = "ok", Overridden = false }));
        measured.Should().Be(0, "no module measures storage here");
    }

    [Fact]
    public async Task Temporary_blobs__without_a_blob_store__have_no_workspace_to_look_at_and_nothing_to_purge()
    {
        var purger = new TemporaryBlobPurger();

        (await purger.WorkspacesWithDataBeforeAsync(DateTimeOffset.UnixEpoch, Cancellation)).Should().BeEmpty();
        (await purger.PurgeAsync(WorkspaceId.New(), DateTimeOffset.UnixEpoch, Cancellation)).Should().Be(0);
        (await new TemporaryBlobPurger(new InMemoryBlobStore()).WorkspacesWithDataBeforeAsync(DateTimeOffset.UnixEpoch, Cancellation)).Should().BeEmpty("without the workspace directory nothing is listed");
    }

    private sealed class NoSettings : ISettings
    {
        public Task<T> GetAsync<T>(SettingKey<T> key, WorkspaceId? workspace, CancellationToken cancellationToken) => Task.FromResult(key.Default);

        public Task<Result> SetAsync<T>(SettingKey<T> key, T value, WorkspaceId? workspace, CancellationToken cancellationToken) => Task.FromResult(Result.Success());
    }
}

/// <summary>
/// The retention and quota settings of the platform's contracts (FR-ADM-007, FR-ADM-012): the ranges each setting
/// takes, the names of categories and kinds, and the moment before which each category's data goes.
/// </summary>
[Trait("Category", "Unit")]
public sealed class RetentionAndQuotaSettingsTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 12, 15, 30, 0, TimeSpan.Zero);

    public static TheoryData<string, int, bool> Values => new()
    {
        { RetentionPolicy.ConversationsDays.Name, 0, true },
        { RetentionPolicy.ConversationsDays.Name, 36501, false },
        { RetentionPolicy.ConversationsDays.Name, -1, false },
        { RetentionPolicy.RunHistoryDays.Name, 30, true },
        { RetentionPolicy.RunHistoryDays.Name, 36501, false },
        { RetentionPolicy.RunHistoryDays.Name, -1, false },
        { RetentionPolicy.LogsDays.Name, 0, false },
        { RetentionPolicy.LogsDays.Name, 3651, false },
        { RetentionPolicy.AuditMonths.Name, 0, true },
        { RetentionPolicy.AuditMonths.Name, 1201, false },
        { RetentionPolicy.AuditMonths.Name, -1, false },
        { RetentionPolicy.TemporaryBlobHours.Name, 0, false },
        { RetentionPolicy.TemporaryBlobHours.Name, 8761, false },
        { RetentionPolicy.SoftDeletedDays.Name, 0, true },
        { RetentionPolicy.SoftDeletedDays.Name, 3651, false },
        { RetentionPolicy.SoftDeletedDays.Name, -1, false },
        { QuotaSettings.SoftWarningPercent.Name, 0, false },
        { QuotaSettings.SoftWarningPercent.Name, 101, false },
        { QuotaSettings.SoftWarningPercent.Name, 80, true },
    };

    [Theory]
    [MemberData(nameof(Values))]
    public void A_setting__takes_only_the_values_of_its_range(string name, int value, bool accepted)
    {
        var key = RetentionPolicy.All.Concat(QuotaSettings.All).Single(candidate => candidate.Name == name);

        var problem = key.Check(value);

        (problem is null).Should().Be(accepted, problem);
    }

    [Fact]
    public void A_quota_limit__is_zero_or_more__and_a_value_of_another_type_is_refused()
    {
        QuotaSettings.DefaultFor(QuotaKind.Documents).Check(0L).Should().BeNull();
        QuotaSettings.DefaultFor(QuotaKind.Storage).Check(-1L).Should().NotBeNull();
        QuotaSettings.DefaultFor(QuotaKind.ConcurrentRuns).Check("ten").Should().Contain("Int64");
    }

    [Fact]
    public void Names__that_are_no_category_or_kind__are_not_parsed()
    {
        RetentionPolicy.TryParse("SOFTDELETED", out var category).Should().BeTrue();
        category.Should().Be(RetentionCategory.SoftDeleted);
        RetentionPolicy.TryParse("backups", out _).Should().BeFalse();
        RetentionPolicy.TryParse(null, out _).Should().BeFalse();
        QuotaKinds.TryParse("tokensPerMonth", out var kind).Should().BeTrue();
        kind.Should().Be(QuotaKind.TokensPerMonth);
        QuotaKinds.TryParse("seats", out _).Should().BeFalse();
    }

    [Fact]
    public void Cutoff__counts_back_from_now_in_the_category_s_unit__and_keeps_for_ever_at_zero()
    {
        RetentionPolicy.CutoffOf(RetentionCategory.Conversations, 30, _now).Should().Be(_now.AddDays(-30));
        RetentionPolicy.CutoffOf(RetentionCategory.Conversations, 0, _now).Should().BeNull();
        RetentionPolicy.CutoffOf(RetentionCategory.TemporaryBlobs, 24, _now).Should().Be(_now.AddHours(-24));
        RetentionPolicy.CutoffOf(RetentionCategory.SoftDeleted, 0, _now).Should().Be(_now, "a period of 0 removes deleted resources at once");
        RetentionPolicy.CutoffOf(RetentionCategory.Audit, 3, _now).Should().Be(new DateTimeOffset(2026, 10, 1, 0, 0, 0, TimeSpan.Zero));
        RetentionPolicy.CutoffOf(RetentionCategory.Audit, 0, _now).Should().BeNull("0 keeps the whole log");
    }
}

/// <summary>
/// The dependency checks of the system status (FR-ADM-002) without a database: the selected provider's plugin is as
/// healthy as its worst check, whether a check reports, fails without saying why, or throws; and a queue whose figures
/// cannot be read is shown with the reason.
/// </summary>
[Trait("Category", "Unit")]
public sealed class DependencyHealthTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Plugin__is_as_healthy_as_its_worst_check__whatever_each_check_reports_or_throws()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Rag:Plugins:Load:Enabled:0"] = SickQueuePlugin.PluginId,
            ["Prism:Rag:Plugins:JobQueue:Provider"] = SickQueuePlugin.ProviderKey,
        }).Build();
        var services = new ServiceCollection();
        var registry = PluginHost.Load(services, configuration, new HostingEnvironment { EnvironmentName = "Test", ContentRootPath = AppContext.BaseDirectory }, PluginCatalog.FromAssemblies(typeof(SickQueuePlugin).Assembly), PluginLoadOptions.FromConfiguration(configuration));
        services.AddSingleton<TimeProvider>(TimeProvider.System);
        await using var provider = services.BuildServiceProvider();
        var health = new DependencyHealth(provider, registry, PortSelectionOptions.FromConfiguration(configuration), new FakeTimeProvider());

        var statuses = await health.CheckAsync(Cancellation);

        var queue = statuses.Should().ContainSingle().Subject;
        queue.Should().BeEquivalentTo(new { Name = PortId.JobQueue.Value, Provider = SickQueuePlugin.PluginId, State = "unhealthy" });
        queue.Description.Should().Be("The queue's socket closed.", "the first unhealthy check is the worst one; the one that never answers is unhealthy after it");
        registry.Find(SickQueuePlugin.PluginId)!.Health!.State.Should().Be(Abstractions.Operations.HealthState.Unhealthy);
    }

    [Fact]
    public async Task Database__that_cannot_be_reached__is_unhealthy_with_why()
    {
        await using var platform = PlatformHarness.ForDatabase("Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none;Timeout=1;Pooling=false");
        var configuration = new ConfigurationBuilder().Build();
        var registry = PluginHost.Load(new ServiceCollection(), configuration, new HostingEnvironment { EnvironmentName = "Test", ContentRootPath = AppContext.BaseDirectory }, PluginCatalog.FromAssemblies(typeof(SickQueuePlugin).Assembly), PluginLoadOptions.FromConfiguration(configuration));
        var health = new DependencyHealth(platform.Services, registry, PortSelectionOptions.FromConfiguration(configuration), new FakeTimeProvider());

        var statuses = await health.CheckAsync(Cancellation);

        var database = statuses.Should().ContainSingle().Subject;
        database.Should().BeEquivalentTo(new { Name = "database", Provider = (string?)null, State = "unhealthy" });
        database.Description.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task System_status__without_a_database_shows_no_hosts__and_a_queue_that_cannot_be_read_with_why()
    {
        var jobs = new JobWorkerOptions();
        jobs.Queues["ingestion"] = new JobQueueOptions { Concurrency = 1 };
        await using var services = new ServiceCollection().AddSingleton(jobs).AddSingleton<IJobQueue, UnreadableQueue>().BuildServiceProvider();
        var status = new SystemStatusService(services, new ScriptedDependencies(), [], new FakeTimeProvider());

        var shown = await status.GetAsync(Cancellation);

        shown.Hosts.Should().BeEmpty();
        shown.Queues.Should().ContainSingle().Which.Should().Be(new QueueStatus("ingestion", 0, 0, 0, 0, null, "The broker is unreachable."));
        shown.State.Should().Be("degraded");
    }

    [Fact]
    public void State_names__are_the_wire_names() =>
        new[] { Abstractions.Operations.HealthState.Healthy, Abstractions.Operations.HealthState.Degraded, Abstractions.Operations.HealthState.Unhealthy }
            .Select(DependencyHealth.StateName).Should().Equal("healthy", "degraded", "unhealthy");

    /// <summary>A queue whose broker cannot be reached.</summary>
    private sealed class UnreadableQueue : IJobQueue
    {
        public QueueCapabilities Capabilities => QueueCapabilities.None;

        public Task EnqueueAsync(JobEnvelope job, EnqueueOptions? options, CancellationToken cancellationToken) => throw Unreachable();

        public Task<IReadOnlyList<LeasedJob>> LeaseAsync(LeaseRequest request, CancellationToken cancellationToken) => throw Unreachable();

        public Task RenewAsync(LeaseToken token, TimeSpan extension, CancellationToken cancellationToken) => throw Unreachable();

        public Task CompleteAsync(LeaseToken token, CancellationToken cancellationToken) => throw Unreachable();

        public Task AbandonAsync(LeaseToken token, TimeSpan? delay, string? reason, CancellationToken cancellationToken) => throw Unreachable();

        public Task DeadLetterAsync(LeaseToken token, string reason, CancellationToken cancellationToken) => throw Unreachable();

        public Task<QueueStats> GetStatsAsync(string queue, CancellationToken cancellationToken) => throw Unreachable();

        public IAsyncEnumerable<QueueSignal> WaitForWorkAsync(string queue, CancellationToken cancellationToken) => throw Unreachable();

        private static InvalidOperationException Unreachable() => new("The broker is unreachable.");
    }
}

/// <summary>A queue whose health checks disagree: degraded without a word, failed with an exception or without, and one that throws.</summary>
public sealed class SickQueuePlugin : IPrismRagPlugin
{
    public const string PluginId = "tests.sick-queue";

    public const string ProviderKey = "sick";

    /// <inheritdoc />
    public PluginManifest Manifest { get; } = new()
    {
        Id = PluginId,
        DisplayName = "Sick test queue",
        Version = new Version(1, 0, 0),
        ContractVersion = ContractVersion.Current,
        Implements = [PortId.JobQueue],
    };

    /// <inheritdoc />
    public void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddJobQueue<InMemoryJobQueue>(ProviderKey)
            .AddHealthCheck<QuietlyDegradedCheck>("quietly-degraded")
            .AddHealthCheck<SocketClosedCheck>("socket-closed")
            .AddHealthCheck<SilentFailureCheck>("silent-failure")
            .AddHealthCheck<ThrowingCheck>("throwing")
            .AddHealthCheck<HealthyCheck>("healthy")
            .AddHealthCheck<SilentCheck>("silent");
    }
}

/// <summary>Degraded, without saying why.</summary>
public sealed class QuietlyDegradedCheck : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(HealthCheckResult.Degraded());
}

/// <summary>Unhealthy, with the exception that says why.</summary>
public sealed class SocketClosedCheck : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(HealthCheckResult.Unhealthy(exception: new IOException("The queue's socket closed.")));
}

/// <summary>Unhealthy, without a word.</summary>
public sealed class SilentFailureCheck : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(HealthCheckResult.Unhealthy());
}

/// <summary>Reports a healthy queue.</summary>
public sealed class HealthyCheck : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(HealthCheckResult.Healthy());
}

/// <summary>Never answers, until the caller gives up.</summary>
public sealed class SilentCheck : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        return HealthCheckResult.Healthy();
    }
}

/// <summary>Throws instead of reporting.</summary>
public sealed class ThrowingCheck : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("The check itself broke.");
}

/// <summary>A number in a provider's settings schema without bounds takes any value of its type (FR-ADM-004).</summary>
[Trait("Category", "Unit")]
public sealed class UnboundedSettingTests
{
    [Fact]
    public void A_number_without_a_minimum_or_maximum__takes_any_number__and_a_bounded_one_only_its_range()
    {
        var schema = System.Text.Json.JsonElement.Parse("""{"type":"object","properties":{"n":{"type":"number"},"floor":{"type":"integer","minimum":0},"ceiling":{"type":"integer","maximum":9}}}""");

        Infrastructure.SettingsSchemaCheck.Check(schema, Parse("""{"n":-1000000.5,"floor":12,"ceiling":-4}""")).Should().BeEmpty();
        Infrastructure.SettingsSchemaCheck.Check(schema, Parse("""{"floor":-1,"ceiling":10}""")).Select(failure => failure.Key).Should().BeEquivalentTo(["floor", "ceiling"]);
    }

    private static System.Text.Json.Nodes.JsonObject Parse(string json) => System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
}
