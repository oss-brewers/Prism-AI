using PrismRag.Abstractions.Operations;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Plugins;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Platform.Administration;
using PrismRag.Platform.Infrastructure;
using PrismRag.Platform.Tests;
using PrismRag.SharedKernel;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;

[assembly: PrismRagPlugin(typeof(DegradedQueuePlugin))]
[assembly: PrismRagPlugin(typeof(ConfiguredTestPlugin))]

namespace PrismRag.Platform.Tests;

/// <summary>A queue plugin whose health check says it is degraded, for the system status.</summary>
public sealed class DegradedQueuePlugin : IPrismRagPlugin
{
    public const string PluginId = "tests.degraded-queue";

    public const string ProviderKey = "degraded";

    /// <inheritdoc />
    public PluginManifest Manifest { get; } = new()
    {
        Id = PluginId,
        DisplayName = "Degraded test queue",
        Version = new Version(1, 0, 0),
        ContractVersion = ContractVersion.Current,
        Implements = [PortId.JobQueue],
    };

    /// <inheritdoc />
    public void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddJobQueue<InMemoryJobQueue>(ProviderKey).AddHealthCheck<DegradedQueueCheck>("degraded-queue");
    }
}

/// <summary>Says the queue answers slowly.</summary>
public sealed class DegradedQueueCheck : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(HealthCheckResult.Degraded("The queue answers slowly."));
}

/// <summary>A plugin with a setting it cannot do without, for the plugin inventory.</summary>
public sealed class ConfiguredTestPlugin : IPrismRagPlugin
{
    public const string PluginId = "tests.configured";

    /// <inheritdoc />
    public PluginManifest Manifest { get; } = new()
    {
        Id = PluginId,
        DisplayName = "Configured test plugin",
        Version = new Version(1, 0, 0),
        ContractVersion = ContractVersion.Current,
        Implements = [PortId.FusionStrategy],
        OptionsType = typeof(ConfiguredTestSettings),
    };

    /// <inheritdoc />
    public void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddFusionStrategy<NoFusion>();
    }
}

/// <summary>The settings of <see cref="ConfiguredTestPlugin"/>.</summary>
public sealed class ConfiguredTestSettings
{
    [Required]
    public string? Endpoint { get; set; }
}

/// <summary>A fusion that is never used.</summary>
public sealed class NoFusion : Abstractions.Retrieval.IFusionStrategy
{
    public string Id => "tests-none";

    public IReadOnlyList<Abstractions.Retrieval.FusedHit> Fuse(IReadOnlyList<Abstractions.Retrieval.RankedList> lists, Abstractions.Search.FusionSpec spec) => [];
}

/// <summary>Dependencies that say what the test tells them.</summary>
internal sealed class ScriptedDependencies(params DependencyStatus[] statuses) : IDependencyHealth
{
    public Task<IReadOnlyList<DependencyStatus>> CheckAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<DependencyStatus>>(statuses);
}

/// <summary>Work in flight the test counts.</summary>
internal sealed class ScriptedCounter(params ActiveWorkCount[] counts) : IActiveWorkCounter
{
    public Task<IReadOnlyList<ActiveWorkCount>> CountAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ActiveWorkCount>>(counts);
}

/// <summary>A logger provider whose loggers write nothing but let the factory's filters decide what is enabled.</summary>
internal sealed class SilentLoggerProvider : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new Silent();

    public void Dispose()
    {
    }

    private sealed class Silent : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
        }
    }
}

/// <summary>
/// The system status of FR-ADM-002 (WP-9.2) on a database with a fake clock: hosts from their heartbeats, missing after
/// 30 seconds without one; the dependencies as their checks report them; the figures of every served queue.
/// </summary>
[Collection(PlatformDatabaseCollection.Name)]
public sealed class SystemStatusServiceTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Stopped_worker__is_shown_missing_within_30_seconds__and_a_live_host_running()
    {
        await using var platform = PlatformHarness.ForDatabase(await PlatformHarness.MigratedDatabaseAsync(server), services => services.AddSingleton<IDependencyHealth>(new ScriptedDependencies()));
        var writer = platform.Services.GetRequiredService<IHostHeartbeatWriter>();
        var status = platform.Services.GetRequiredService<SystemStatusService>();
        var started = platform.Time.GetUtcNow();
        await writer.WriteAsync(new HostHeartbeat("api-1:10", HostKind.Api, ["api"], "1.2.3", started), Cancellation);
        await writer.WriteAsync(new HostHeartbeat("worker-1:20", HostKind.Worker, ["ingestion", "scheduler"], "1.2.3", started), Cancellation);

        // The worker's heartbeat stops; the API host's goes on every 15 seconds.
        platform.Time.Advance(TimeSpan.FromSeconds(15));
        await writer.WriteAsync(new HostHeartbeat("api-1:10", HostKind.Api, ["api"], "1.2.3", platform.Time.GetUtcNow()), Cancellation);
        platform.Time.Advance(TimeSpan.FromSeconds(15));
        await writer.WriteAsync(new HostHeartbeat("api-1:10", HostKind.Api, ["api"], "1.2.3", platform.Time.GetUtcNow()), Cancellation);
        var atThirty = await status.GetAsync(Cancellation);
        platform.Time.Advance(TimeSpan.FromSeconds(1));
        var afterThirty = await status.GetAsync(Cancellation);

        atThirty.Hosts.Should().OnlyContain(host => host.State == "running", "30 seconds without a heartbeat is not yet missing");
        afterThirty.Hosts.Should().BeEquivalentTo(
            new object[]
            {
                new { HostId = "api-1:10", Kind = "api", Roles = new[] { "api" }, Version = "1.2.3", StartedAt = started, State = "running" },
                new { HostId = "worker-1:20", Kind = "worker", Roles = new[] { "ingestion", "scheduler" }, Version = "1.2.3", StartedAt = started, LastSeenAt = started, State = "missing" },
            },
            options => options.WithStrictOrdering());
        afterThirty.State.Should().Be("degraded", "a missing host degrades the deployment");
    }

    [Fact]
    public async Task Host_not_heard_from_for_a_day__is_forgotten()
    {
        await using var platform = PlatformHarness.ForDatabase(await PlatformHarness.MigratedDatabaseAsync(server), services => services.AddSingleton<IDependencyHealth>(new ScriptedDependencies()));
        var writer = platform.Services.GetRequiredService<IHostHeartbeatWriter>();
        await writer.WriteAsync(new HostHeartbeat("old:1", HostKind.Worker, ["ingestion"], "1.0.0", platform.Time.GetUtcNow()), Cancellation);

        platform.Time.Advance(TimeSpan.FromDays(1) + TimeSpan.FromMinutes(1));
        await writer.WriteAsync(new HostHeartbeat("new:2", HostKind.Worker, ["ingestion"], "1.1.0", platform.Time.GetUtcNow()), Cancellation);

        (await platform.Services.GetRequiredService<SystemStatusService>().GetAsync(Cancellation)).Hosts.Select(host => host.HostId).Should().Equal("new:2");
        (await platform.CountAsync("SELECT count(*) FROM host_heartbeats")).Should().Be(1);
    }

    [Fact]
    public async Task Degraded_dependency__is_reported_with_its_description__beside_a_healthy_database()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Rag:Plugins:Load:Enabled:0"] = DegradedQueuePlugin.PluginId,
            ["Prism:Rag:Plugins:JobQueue:Provider"] = DegradedQueuePlugin.ProviderKey,
        }).Build();
        var database = await PlatformHarness.MigratedDatabaseAsync(server);
        await using var platform = PlatformHarness.ForDatabase(database, services =>
        {
            var registry = PluginHost.Load(services, configuration, new HostingEnvironment { EnvironmentName = "Test", ContentRootPath = AppContext.BaseDirectory }, PluginCatalog.FromAssemblies(typeof(DegradedQueuePlugin).Assembly), PluginLoadOptions.FromConfiguration(configuration));
            services.AddSingleton(registry);
            services.AddSingleton(PortSelectionOptions.FromConfiguration(configuration));
        });

        var status = await platform.Services.GetRequiredService<SystemStatusService>().GetAsync(Cancellation);

        status.Dependencies.Should().BeEquivalentTo(
            new object[]
            {
                new { Name = "database", Provider = (string?)null, State = "healthy", Description = (string?)null },
                new { Name = "JobQueue", Provider = DegradedQueuePlugin.PluginId, State = "degraded", Description = "The queue answers slowly." },
            },
            options => options.WithStrictOrdering());
        status.State.Should().Be("degraded");
        platform.Services.GetRequiredService<PluginRegistry>().Find(DegradedQueuePlugin.PluginId)!.Health!.State.Should().Be(Abstractions.Operations.HealthState.Degraded, "the inventory shows the same health");
    }

    [Fact]
    public async Task Unhealthy_dependency__makes_the_deployment_unhealthy()
    {
        await using var platform = PlatformHarness.ForDatabase(
            await PlatformHarness.MigratedDatabaseAsync(server),
            services => services.AddSingleton<IDependencyHealth>(new ScriptedDependencies(new DependencyStatus("SearchIndex", "search.test", "unhealthy", "Refused.", 1), new DependencyStatus("BlobStore", "storage.test", "degraded", "Slow.", 1))));

        (await platform.Services.GetRequiredService<SystemStatusService>().GetAsync(Cancellation)).State.Should().Be("unhealthy");
    }

    [Fact]
    public async Task Queue_metrics__are_the_queues_own__for_every_queue_a_running_host_serves()
    {
        var jobs = new JobWorkerOptions();
        jobs.Queues["ingestion"] = new JobQueueOptions { Concurrency = 2 };
        await using var platform = PlatformHarness.ForDatabase(await PlatformHarness.MigratedDatabaseAsync(server), services =>
        {
            services.AddSingleton<IDependencyHealth>(new ScriptedDependencies());
            services.AddSingleton<IJobQueue>(provider => new InMemoryJobQueue(provider.GetRequiredService<TimeProvider>()));
            services.AddSingleton(jobs);
            services.AddSingleton<IActiveWorkCounter>(new ScriptedCounter(new ActiveWorkCount("runs.agent", "running", 3)));
        });
        var timed = (InMemoryJobQueue)platform.Services.GetRequiredService<IJobQueue>();
        foreach (var id in new[] { "a", "b", "c" })
        {
            await timed.EnqueueAsync(Job("ingestion", id), null, Cancellation);
        }

        await timed.EnqueueAsync(Job("ingestion", "d"), new EnqueueOptions { Delay = TimeSpan.FromHours(1) }, Cancellation);
        await timed.EnqueueAsync(Job("memory", "e"), null, Cancellation);
        var leased = await timed.LeaseAsync(new LeaseRequest("ingestion", 2, TimeSpan.FromMinutes(5)), Cancellation);
        await timed.DeadLetterAsync(leased[1].Token, "Gave up after 5 attempt(s): the parser crashed", Cancellation);

        // Another host serves the memory queue.
        await platform.Services.GetRequiredService<IHostHeartbeatWriter>().WriteAsync(new HostHeartbeat("worker-2:5", HostKind.Worker, ["runs"], "1.2.3", platform.Time.GetUtcNow()), Cancellation);
        await platform.OwnerExecuteAsync("UPDATE host_heartbeats SET stats = '{\"queues\":{\"memory\":1}}' WHERE host_id = 'worker-2:5'");
        platform.Time.Advance(TimeSpan.FromSeconds(10));
        var status = await platform.Services.GetRequiredService<SystemStatusService>().GetAsync(Cancellation);

        status.Queues.Should().BeEquivalentTo(
            [
                new QueueStatus("ingestion", Ready: 1, Leased: 1, Delayed: 1, DeadLettered: 1, OldestReadySeconds: 10, Error: null),
                new QueueStatus("memory", Ready: 1, Leased: 0, Delayed: 0, DeadLettered: 0, OldestReadySeconds: 10, Error: null),
            ],
            options => options.WithStrictOrdering());
        status.Active.Should().Equal(new ActiveWorkStatus("jobs", "leased", 1), new ActiveWorkStatus("runs.agent", "running", 3));
        status.Hosts.Single().Queues.Should().Equal(new Dictionary<string, int> { ["memory"] = 1 });
    }

    [Fact]
    public async Task Queue_whose_workers_are_all_missing__is_still_shown_with_its_depth_and_age()
    {
        // Journey J7 found the queue left out once its only workers had stopped, its waiting jobs with it.
        await using var platform = PlatformHarness.ForDatabase(await PlatformHarness.MigratedDatabaseAsync(server), services =>
        {
            services.AddSingleton<IDependencyHealth>(new ScriptedDependencies());
            services.AddSingleton<IJobQueue>(provider => new InMemoryJobQueue(provider.GetRequiredService<TimeProvider>()));
        });
        await platform.Services.GetRequiredService<IJobQueue>().EnqueueAsync(Job("ingestion", "a"), null, Cancellation);
        await platform.Services.GetRequiredService<IHostHeartbeatWriter>().WriteAsync(new HostHeartbeat("worker-1:7", HostKind.Worker, ["ingestion"], "1.2.3", platform.Time.GetUtcNow()), Cancellation);
        await platform.OwnerExecuteAsync("UPDATE host_heartbeats SET stats = '{\"queues\":{\"ingestion\":2}}' WHERE host_id = 'worker-1:7'");
        platform.Time.Advance(TimeSpan.FromMinutes(10));

        var status = await platform.Services.GetRequiredService<SystemStatusService>().GetAsync(Cancellation);

        status.Hosts.Single().State.Should().Be("missing");
        status.Queues.Should().ContainSingle().Which.Should().Be(new QueueStatus("ingestion", Ready: 1, Leased: 0, Delayed: 0, DeadLettered: 0, OldestReadySeconds: 600, Error: null));
    }

    [Fact]
    public async Task Heartbeat__records_the_queues_the_host_serves_with_their_concurrency_now()
    {
        var jobs = new JobWorkerOptions();
        jobs.Queues["ingestion"] = new JobQueueOptions { Concurrency = 2 };
        jobs.Queues["memory"] = new JobQueueOptions { Concurrency = 1 };
        var metrics = new JobMetrics();
        metrics.Limit("ingestion", 6);
        await using var platform = PlatformHarness.ForDatabase(await PlatformHarness.MigratedDatabaseAsync(server), services =>
        {
            services.AddSingleton<IDependencyHealth>(new ScriptedDependencies());
            services.AddSingleton(jobs);
            services.AddSingleton(metrics);
        });

        await platform.Services.GetRequiredService<IHostHeartbeatWriter>().WriteAsync(new HostHeartbeat("worker-3:7", HostKind.Worker, ["ingestion"], "1.2.3", platform.Time.GetUtcNow()), Cancellation);

        (await platform.Services.GetRequiredService<SystemStatusService>().GetAsync(Cancellation)).Hosts.Single().Queues
            .Should().Equal(new Dictionary<string, int> { ["ingestion"] = 6, ["memory"] = 1 });
        metrics.Dispose();
    }

    private static JobEnvelope Job(string queue, string id) => new() { JobId = id, Queue = queue, JobType = "tests.job" };
}

/// <summary>
/// The runtime settings of FR-ADM-003 (WP-9.2) on two hosts of one database: a change of the log level takes effect on
/// both within 10 seconds, and a value a setting does not take is refused.
/// </summary>
[Trait("Category", "Integration")]
[Collection(PlatformDatabaseCollection.Name)]
public sealed class RuntimeSettingsTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Log_level_change__is_effective_on_both_hosts_within_ten_seconds__and_a_reset_restores_the_configured_level()
    {
        var database = await PlatformHarness.MigratedDatabaseAsync(server);
        await using var first = PlatformHarness.ForDatabase(database, Quiet);
        await using var second = PlatformHarness.ForDatabase(database, Quiet);
        var hosts = new[] { first, second };
        foreach (var host in hosts)
        {
            await StartAsync(host);
        }

        var loggers = hosts.Select(host => host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("PrismRag.Tests")).ToArray();
        loggers.Should().OnlyContain(logger => !logger.IsEnabled(LogLevel.Debug) && logger.IsEnabled(LogLevel.Warning), "the hosts were configured at Warning");

        var changed = Stopwatch.StartNew();
        (await first.Settings.SetAsync(PlatformSettings.LogLevel, "Debug", null, Cancellation)).IsSuccess.Should().BeTrue();
        await Eventually.BecomesTrueAsync(() => Task.FromResult(loggers.All(logger => logger.IsEnabled(LogLevel.Debug))), "both hosts write debug messages", TimeSpan.FromSeconds(10), Cancellation);
        changed.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
        hosts.Should().OnlyContain(host => host.Services.GetRequiredService<RuntimeLogLevel>().Level == LogLevel.Debug);

        (await first.Settings.ResetAsync(PlatformSettings.LogLevel, Cancellation)).IsSuccess.Should().BeTrue();
        await Eventually.BecomesTrueAsync(() => Task.FromResult(loggers.All(logger => !logger.IsEnabled(LogLevel.Debug) && logger.IsEnabled(LogLevel.Warning))), "both hosts are back at their configured level", TimeSpan.FromSeconds(10), Cancellation);
        (await first.Settings.PlatformValueAsync(PlatformSettings.LogLevel.Name, Cancellation)).Should().BeNull();

        foreach (var host in hosts)
        {
            await StopAsync(host);
        }
    }

    [Fact]
    public async Task Invalid_value__is_rejected__and_the_setting_keeps_its_value()
    {
        await using var platform = PlatformHarness.ForDatabase(await PlatformHarness.MigratedDatabaseAsync(server), Quiet);

        var level = await platform.Settings.SetAsync(PlatformSettings.LogLevel, "Loud", null, Cancellation);
        var concurrency = await platform.Settings.SetAsync(JobSettings.Concurrency, new Dictionary<string, int> { ["ingestion"] = 0 }, null, Cancellation);
        var tooMany = await platform.Settings.SetAsync(JobSettings.Concurrency, new Dictionary<string, int> { ["ingestion"] = JobSettings.MaximumConcurrency + 1 }, null, Cancellation);
        var unknown = await platform.Settings.ResetAsync(new SettingKey<int>("tests.unknown", 1, SettingScope.Platform, "Not registered."), Cancellation);

        level.Error.Should().BeOfType<ValidationError>().Which.Code.Should().Be(SettingErrorCodes.Invalid);
        concurrency.Error.Code.Should().Be(SettingErrorCodes.Invalid);
        tooMany.Error.Code.Should().Be(SettingErrorCodes.Invalid);
        unknown.Error.Code.Should().Be(SettingErrorCodes.Unknown);
        (await platform.Settings.GetAsync(PlatformSettings.LogLevel, null, Cancellation)).Should().BeEmpty();
        (await platform.Settings.GetAsync(JobSettings.Concurrency, null, Cancellation)).Should().BeEmpty();
    }

    [Fact]
    public async Task Catalogue__lists_every_setting_with_its_type_group_choices_default_and_value()
    {
        await using var platform = PlatformHarness.ForDatabase(await PlatformHarness.MigratedDatabaseAsync(server), Quiet);
        await platform.Settings.SetAsync(PlatformHarness.Limit, 9, null, Cancellation);

        var catalogue = await platform.Services.GetRequiredService<RuntimeSettingsCatalog>().ListAsync(Cancellation);

        catalogue.Select(setting => setting.Name).Should().BeInAscendingOrder(StringComparer.Ordinal).And.Contain(["logging.level", "jobs.concurrency", "tests.limit"]);
        catalogue.Single(setting => setting.Name == "logging.level").Should().BeEquivalentTo(new { Group = "logging", Type = "string", Scope = "platform", Default = "\"\"", Value = (string?)null, Choices = PlatformSettings.LogLevels });
        catalogue.Single(setting => setting.Name == "jobs.concurrency").Should().BeEquivalentTo(new { Group = "jobs", Type = "json", Default = "{}", Choices = (IReadOnlyList<string>?)null });
        catalogue.Single(setting => setting.Name == "tests.limit").Should().BeEquivalentTo(new { Group = "tests", Type = "integer", Scope = "both", Default = "5", Value = "9" });
        RuntimeSettingsCatalog.TypeName(typeof(bool)).Should().Be("boolean");
        RuntimeSettingsCatalog.TypeName(typeof(long)).Should().Be("integer");
        RuntimeSettingsCatalog.GroupOf("plain").Should().Be("plain");
    }

    // The hosts write warnings and worse, as a deployment configured them; the job settings are those of a worker.
    private static void Quiet(IServiceCollection services)
    {
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Warning).AddProvider(new SilentLoggerProvider()));
        services.AddSetting(JobSettings.Concurrency);
    }

    private static async Task StartAsync(PlatformHarness host)
    {
        var listener = host.Services.GetServices<IHostedService>().OfType<SettingsChangeListener>().Single();
        await listener.StartAsync(Cancellation);
        await listener.Listening.WaitAsync(TimeSpan.FromSeconds(30), Cancellation);
        var applier = host.Services.GetRequiredService<RuntimeLogLevelApplier>();
        await applier.StartAsync(Cancellation);
        await applier.Applied.WaitAsync(TimeSpan.FromSeconds(30), Cancellation);
    }

    private static async Task StopAsync(PlatformHarness host)
    {
        await host.Services.GetRequiredService<RuntimeLogLevelApplier>().StopAsync(Cancellation);
        await host.Services.GetServices<IHostedService>().OfType<SettingsChangeListener>().Single().StopAsync(Cancellation);
    }
}

/// <summary>The plugin inventory of FR-ADM-005 (WP-9.2): a plugin that is present but misconfigured shows its validation error.</summary>
[Trait("Category", "Unit")]
public sealed class PluginInventoryTests
{
    [Fact]
    public void Misconfigured_plugin__shows_the_validation_error_naming_its_setting__and_a_configured_one_is_valid()
    {
        var missing = Inventory(new Dictionary<string, string?>());
        var configured = Inventory(new Dictionary<string, string?> { [$"Prism:Rag:Plugins:Catalogue:{ConfiguredTestPlugin.PluginId}:Endpoint"] = "https://parser.internal" });

        missing.Single(plugin => plugin.Id == ConfiguredTestPlugin.PluginId).Should().BeEquivalentTo(new
        {
            Status = "disabled",
            Kind = "catalogue",
            Configuration = "invalid",
            Implements = new[] { "FusionStrategy" },
        });
        missing.Single(plugin => plugin.Id == ConfiguredTestPlugin.PluginId).ConfigurationErrors.Should().ContainSingle()
            .Which.Should().Contain($"Prism:Rag:Plugins:Catalogue:{ConfiguredTestPlugin.PluginId}:Endpoint");
        configured.Single(plugin => plugin.Id == ConfiguredTestPlugin.PluginId).Should().BeEquivalentTo(new { Configuration = "valid", ConfigurationErrors = Array.Empty<string>() });
    }

    [Fact]
    public void Enabled_infrastructure_plugin__shows_its_provider_selected_its_health_and_no_settings()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Rag:Plugins:Load:Enabled:0"] = DegradedQueuePlugin.PluginId,
            ["Prism:Rag:Plugins:JobQueue:Provider"] = DegradedQueuePlugin.ProviderKey,
        }).Build();
        var services = new ServiceCollection();
        var registry = PluginHost.Load(services, configuration, new HostingEnvironment { EnvironmentName = "Test", ContentRootPath = AppContext.BaseDirectory }, PluginCatalog.FromAssemblies(typeof(DegradedQueuePlugin).Assembly), PluginLoadOptions.FromConfiguration(configuration));
        registry.ReportHealth(DegradedQueuePlugin.PluginId, Abstractions.Operations.HealthReport.Degraded("The queue answers slowly."), new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero));

        var entry = new PluginInventory(registry, PortSelectionOptions.FromConfiguration(configuration), configuration).List().Single(plugin => plugin.Id == DegradedQueuePlugin.PluginId);

        entry.Should().BeEquivalentTo(new
        {
            Status = "enabled",
            Kind = "infrastructure",
            Origin = "compiled-in",
            Stability = "stable",
            Configuration = "none",
            Health = "degraded",
            HealthDescription = "The queue answers slowly.",
            Providers = new[] { new PluginProviderEntry("JobQueue", DegradedQueuePlugin.ProviderKey, Selected: true) },
        });
    }

    private static IReadOnlyList<PluginInventoryEntry> Inventory(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var registry = PluginHost.Load(new ServiceCollection(), configuration, new HostingEnvironment { EnvironmentName = "Test", ContentRootPath = AppContext.BaseDirectory }, PluginCatalog.FromAssemblies(typeof(ConfiguredTestPlugin).Assembly), PluginLoadOptions.FromConfiguration(configuration));
        return new PluginInventory(registry, PortSelectionOptions.FromConfiguration(configuration), configuration).List();
    }
}

/// <summary>The dead letters as the console shows them: the error and the routing values, shortened, without the trace context.</summary>
[Trait("Category", "Unit")]
public sealed class DeadLetterSummaryTests
{
    [Fact]
    public void Summary__shows_the_routing_values_in_order_without_the_trace_context__and_a_long_error_is_shortened()
    {
        var job = new JobEnvelope
        {
            JobId = "job-1",
            Queue = "ingestion",
            JobType = "ingestion.run",
            Workspace = SharedKernel.Ids.WorkspaceId.New(),
            Routing = new Dictionary<string, string> { ["run"] = "r1", [JobRouting.TraceParent] = "00-trace", ["document"] = "d1" },
        };
        var letter = new DeadLetter("42", job, 5, new string('x', 600), new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero));

        var response = Endpoints.AdministrationEndpoints.Response(letter);

        response.Should().BeEquivalentTo(new { Id = "42", Queue = "ingestion", JobType = "ingestion.run", JobId = "job-1", Workspace = job.Workspace.ToString(), Attempts = 5, PayloadSummary = "document=d1, run=r1", PayloadUnreadable = false });
        response.Error.Should().HaveLength(Endpoints.AdministrationEndpoints.SummaryLength).And.EndWith("…");
    }

    [Fact]
    public void Summary__of_a_letter_whose_payload_is_not_a_job_envelope__says_so()
    {
        // Found by the chaos suite of WP-9.9: one such letter made the whole list answer 500.
        var job = new JobEnvelope { JobId = "job-2", Queue = "ingestion", JobType = "ingestion.run" };
        var letter = new DeadLetter("43", job, 1, "The job's payload is not a job envelope.", new DateTimeOffset(2026, 12, 6, 8, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 6, 9, 0, 0, TimeSpan.Zero)) { PayloadUnreadable = true };

        var response = Endpoints.AdministrationEndpoints.Response(letter);

        response.Should().BeEquivalentTo(new { Id = "43", Queue = "ingestion", JobType = "ingestion.run", JobId = "job-2", Workspace = (string?)null, PayloadSummary = Endpoints.AdministrationEndpoints.UnreadableSummary, PayloadUnreadable = true });
    }
}
