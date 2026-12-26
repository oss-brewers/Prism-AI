using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Sandbox;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Security;
using PrismRag.Abstractions.Storage;
using PrismRag.Fixtures.CompiledInPlugin;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Plugins.Sdk;

namespace PrismRag.Infrastructure.Tests.Plugins;

/// <summary>Builds a container the way a host does, from plugins and settings a test supplies.</summary>
internal static class TestHost
{
    public static readonly DateTimeOffset Now = new(2026, 11, 25, 8, 0, 0, TimeSpan.Zero);

    public static ServiceProvider Build(PluginCandidate[] plugins, params (string Key, string? Value)[] settings)
    {
        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(Now));
        services.AddPrismRagPlugins(
            Config.From([.. TestPlugins.Enable([.. plugins.Select(plugin => plugin.Manifest.Id)]), .. settings]),
            new FakeHostEnvironment(),
            PluginCatalog.FromCandidates(plugins));
        return services.BuildServiceProvider();
    }
}

[Trait("Category", "Unit")]
public sealed class PortResolverTests
{
    [Fact]
    public void Resolve__the_configured_provider__is_returned()
    {
        using var provider = TestHost.Build([TestPlugins.Blob()], ("Prism:Rag:Plugins:BlobStore:Provider", "fake"));
        var resolver = provider.GetRequiredService<PortResolver<IBlobStore>>();

        resolver.Port.Should().Be(PortId.BlobStore);
        resolver.ProviderKey.Should().Be("fake");
        resolver.Resolve().Should().BeOfType<FakeBlobStore>();
        resolver.TryResolve(out var store).Should().BeTrue();
        store.Should().BeSameAs(resolver.Resolve());
        provider.GetRequiredService<IBlobStore>().Should().BeSameAs(store, "application code asks for the port itself");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("memory")]
    [InlineData("none")]
    public void The_cache__without_a_provider__is_not_registered__so_each_host_keeps_its_caches_in_its_own_memory(string? selected)
    {
        var cache = TestPlugins.Candidate(TestPlugins.Manifest("test.cache", PortId.Cache), builder =>
        {
            builder.Services.AddOptions<Microsoft.Extensions.Caching.Memory.MemoryDistributedCacheOptions>();
            builder.AddProvider<Microsoft.Extensions.Caching.Distributed.IDistributedCache, Microsoft.Extensions.Caching.Distributed.MemoryDistributedCache>(PortId.Cache, "fake");
        });
        using var provider = selected is null ? TestHost.Build([cache]) : TestHost.Build([cache], ("Prism:Rag:Plugins:Cache:Provider", selected));

        provider.GetService<Microsoft.Extensions.Caching.Distributed.IDistributedCache>().Should().BeNull();
        PortSelectionOptions.IsRequired(PortId.Cache).Should().BeFalse();
    }

    [Fact]
    public void The_cache__with_a_provider__is_the_selected_one()
    {
        var cache = TestPlugins.Candidate(TestPlugins.Manifest("test.cache", PortId.Cache), builder =>
        {
            builder.Services.AddOptions<Microsoft.Extensions.Caching.Memory.MemoryDistributedCacheOptions>();
            builder.AddProvider<Microsoft.Extensions.Caching.Distributed.IDistributedCache, Microsoft.Extensions.Caching.Distributed.MemoryDistributedCache>(PortId.Cache, "fake");
        });
        using var provider = TestHost.Build([cache], ("Prism:Rag:Plugins:Cache:Provider", "fake"));

        provider.GetRequiredService<Microsoft.Extensions.Caching.Distributed.IDistributedCache>().Should().BeOfType<Microsoft.Extensions.Caching.Distributed.MemoryDistributedCache>();
    }

    [Fact]
    public void Resolve__a_port_of_another_contract_assembly__the_workflow_host__resolves_to_the_selected_provider()
    {
        using var provider = TestHost.Build([TestPlugins.WorkflowHost(), TestPlugins.WorkflowHost("test.workflow-two", "other")], ("Prism:Rag:Plugins:WorkflowHost:Provider", "fake"));

        provider.GetRequiredService<PortResolver<IWorkflowHost>>().Port.Should().Be(PortId.WorkflowHost);
        provider.GetRequiredService<IWorkflowHost>().Should().BeOfType<FakeWorkflowHost>();
        provider.GetRequiredService<PluginRegistry>().PortOf(typeof(IWorkflowHost)).Should().Be(PortId.WorkflowHost);
        provider.GetRequiredService<PluginRegistry>().PortOf(typeof(string)).Should().BeNull();
    }

    [Theory]
    [InlineData(null, "is not set")]
    [InlineData("missing", "is 'missing', but no enabled plugin registers a WorkflowHost provider under that key")]
    public void Resolve__a_workflow_host_not_selected_or_unknown__fails_naming_the_setting(string? key, string message)
    {
        using var provider = TestHost.Build([TestPlugins.WorkflowHost()], ("Prism:Rag:Plugins:WorkflowHost:Provider", key));

        var act = () => provider.GetRequiredService<IWorkflowHost>();

        var exception = act.Should().Throw<PluginLoadException>().Which;
        exception.Setting.Should().Be("Prism:Rag:Plugins:WorkflowHost:Provider");
        exception.Message.Should().Contain(message).And.Contain("The available keys are: fake.");
    }

    [Fact]
    public async Task Validate__a_host_without_a_workflow_host_provider__fails_to_start_naming_the_setting()
    {
        using var provider = TestHost.Build(TestPlugins.AllRequired(), TestPlugins.SelectAllRequired(("Prism:Rag:Plugins:WorkflowHost:Provider", null)));
        var validator = provider.GetRequiredService<PluginStartupValidator>();

        var act = () => validator.StartingAsync(CancellationToken.None);

        (await act.Should().ThrowAsync<PluginLoadException>()).Which.Setting.Should().Be("Prism:Rag:Plugins:WorkflowHost:Provider");
    }

    [Fact]
    public void A_catalogue_port__has_no_providers_under_keys()
    {
        var act = () => TestHost.Build([TestPlugins.Candidate(TestPlugins.Manifest("test.catalogue", PortId.Chunker), builder => builder.AddProvider<IChunker, FakeChunker>(PortId.Chunker, "fake"))], TestPlugins.Enable("test.catalogue"));

        act.Should().Throw<PluginLoadException>().WithInnerException<ArgumentException>().WithMessage("*catalogue port*");
    }

    [Fact]
    public void Resolve__no_provider_setting__fails_with_the_setting_path_and_the_available_keys()
    {
        using var provider = TestHost.Build([TestPlugins.Blob(key: "memory"), TestPlugins.Blob("test.blob-two", "filesystem")]);
        var resolver = provider.GetRequiredService<PortResolver<IBlobStore>>();

        var act = resolver.Resolve;

        var exception = act.Should().Throw<PluginLoadException>().Which;
        exception.Setting.Should().Be("Prism:Rag:Plugins:BlobStore:Provider");
        exception.Message.Should().Contain("'Prism:Rag:Plugins:BlobStore:Provider' is not set").And.Contain("filesystem, memory");
        resolver.TryResolve(out var store).Should().BeFalse();
        store.Should().BeNull();
    }

    [Fact]
    public void Resolve__a_configured_key_that_is_not_registered__lists_the_available_keys()
    {
        using var provider = TestHost.Build([TestPlugins.Blob(key: "memory")], ("Prism:Rag:Plugins:BlobStore:Provider", "s3"));
        var resolver = provider.GetRequiredService<PortResolver<IBlobStore>>();

        var resolve = resolver.Resolve;
        var tryResolve = () => resolver.TryResolve(out _);

        resolve.Should().Throw<PluginLoadException>().WithMessage("*'Prism:Rag:Plugins:BlobStore:Provider' is 's3'*available keys are: memory.*");
        tryResolve.Should().Throw<PluginLoadException>().Which.Setting.Should().Be("Prism:Rag:Plugins:BlobStore:Provider");
    }

    [Fact]
    public void Resolve__no_plugin_provides_the_port__says_which_setting_enables_one()
    {
        using var provider = TestHost.Build([]);

        var act = () => provider.GetRequiredService<IBlobStore>();

        act.Should().Throw<PluginLoadException>().WithMessage("*No enabled plugin provides one*Prism:Rag:Plugins:Load:Enabled*");
    }

    [Theory]
    [InlineData("none")]
    [InlineData("NONE")]
    [InlineData(" ")]
    public void TryResolve__a_port_that_is_set_to_no_provider__has_none(string value)
    {
        using var provider = TestHost.Build(
            [TestPlugins.Candidate(TestPlugins.Manifest("test.sandbox", PortId.Sandbox), builder => builder.AddCodeSandbox<FakeSandbox>("fake"))],
            ("Prism:Rag:Plugins:Sandbox:Provider", value));
        var resolver = provider.GetRequiredService<PortResolver<ICodeSandbox>>();

        resolver.ProviderKey.Should().BeNull();
        resolver.TryResolve(out _).Should().BeFalse();
    }

    [Fact]
    public void Constructor__a_type_that_is_not_an_infrastructure_port__is_refused()
    {
        using var provider = TestHost.Build([]);

        var act = () => new PortResolver<IFusionStrategy>(provider, PortSelectionOptions.FromConfiguration(Config.Empty), new PluginRegistry());

        act.Should().Throw<InvalidOperationException>().WithMessage("*IFusionStrategy is not an infrastructure port*");
    }

    [Fact]
    public void PortSelectionOptions__names_the_setting_and_the_required_ports()
    {
        PortSelectionOptions.SettingPath(PortId.Leases).Should().Be("Prism:Rag:Plugins:Leases:Provider");
        PortSelectionOptions.IsRequired(PortId.SearchIndex).Should().BeTrue();
        PortSelectionOptions.IsRequired(PortId.Sandbox).Should().BeFalse();
        PortSelectionOptions.IsRequired(PortId.UsageSink).Should().BeFalse();
        PortSelectionOptions.RequiredPorts.Should().HaveCount(7).And.Contain(PortId.WorkflowHost);
    }
}

[Trait("Category", "Unit")]
public sealed class PluginStartupValidatorTests
{
    [Fact]
    public async Task Validate__a_host_without_plugins__fails_and_names_the_first_missing_required_port()
    {
        using var provider = TestHost.Build([]);
        var validator = provider.GetRequiredService<PluginStartupValidator>();

        var act = () => validator.StartingAsync(CancellationToken.None);

        var exception = (await act.Should().ThrowAsync<PluginLoadException>()).Which;
        exception.Setting.Should().Be("Prism:Rag:Plugins:SearchIndex:Provider");
        exception.Message.Should().Contain("SearchIndex");
    }

    [Fact]
    public async Task Validate__every_required_port_served_by_a_healthy_plugin__passes_and_records_the_health()
    {
        var plugins = WithCheck<HealthyCheck>(TestPlugins.AllRequired(), "test.blob");
        using var provider = TestHost.Build(plugins, TestPlugins.SelectAllRequired());
        var validator = provider.GetRequiredService<PluginStartupValidator>();

        await validator.StartingAsync(CancellationToken.None);

        var entry = provider.GetRequiredService<PluginRegistry>().Find("test.blob")!;
        entry.Health.Should().Be(HealthReport.Healthy);
        entry.HealthCheckedAt.Should().Be(TestHost.Now);
        provider.GetRequiredService<PluginRegistry>().Find("test.search")!.Health.Should().BeNull("a plugin without a health check has no report");
    }

    [Fact]
    public async Task Validate__the_selected_providers_of_every_required_port__can_be_injected()
    {
        using var provider = TestHost.Build(TestPlugins.AllRequired(), TestPlugins.SelectAllRequired());

        await provider.GetRequiredService<PluginStartupValidator>().ValidateAsync(CancellationToken.None);

        provider.GetRequiredService<ISearchIndexProvider>().Should().BeOfType<FakeSearchIndexProvider>();
        provider.GetRequiredService<IBlobStore>().Should().BeOfType<FakeBlobStore>();
        provider.GetRequiredService<IJobQueue>().Should().BeOfType<FakeJobQueue>();
        provider.GetRequiredService<IEventBus>().Should().BeOfType<FakeEventBus>();
        provider.GetRequiredService<ILeaseProvider>().Should().BeOfType<FakeLeaseProvider>();
        provider.GetRequiredService<ISecretStore>().Should().BeOfType<FakeSecretStore>();
    }

    [Fact]
    public async Task Validate__an_unhealthy_plugin_that_serves_a_selected_port__blocks_readiness()
    {
        var plugins = WithCheck<UnhealthyCheck>(TestPlugins.AllRequired(), "test.blob");
        using var provider = TestHost.Build(plugins, TestPlugins.SelectAllRequired());
        var validator = provider.GetRequiredService<PluginStartupValidator>();

        var act = () => validator.StartingAsync(CancellationToken.None);

        (await act.Should().ThrowAsync<PluginLoadException>()).WithMessage("*'test.blob' (storage)*The disk is full.*");
        provider.GetRequiredService<PluginRegistry>().Find("test.blob")!.Health!.State.Should().Be(HealthState.Unhealthy);
    }

    [Fact]
    public async Task Validate__an_unhealthy_catalogue_plugin__is_recorded_and_does_not_block_readiness()
    {
        var fusion = TestPlugins.Candidate(TestPlugins.Manifest("test.fusion", PortId.FusionStrategy), builder => builder
            .AddFusionStrategy<FakeFusion>()
            .AddHealthCheck<UnhealthyCheck>("fusion"));
        using var provider = TestHost.Build([.. TestPlugins.AllRequired(), fusion], TestPlugins.SelectAllRequired());

        await provider.GetRequiredService<PluginStartupValidator>().StartingAsync(CancellationToken.None);

        var health = provider.GetRequiredService<PluginRegistry>().Find("test.fusion")!.Health!;
        health.State.Should().Be(HealthState.Unhealthy);
        health.Description.Should().Be("The disk is full.");
    }

    [Fact]
    public async Task Validate__an_unhealthy_provider_that_is_not_the_selected_one__does_not_block_readiness()
    {
        var spare = TestPlugins.Candidate(TestPlugins.Manifest("test.blob-spare", PortId.BlobStore), builder => builder
            .AddBlobStore<FakeBlobStore>("spare")
            .AddHealthCheck<UnhealthyCheck>("spare"));
        using var provider = TestHost.Build([.. TestPlugins.AllRequired(), spare], TestPlugins.SelectAllRequired());

        await provider.GetRequiredService<PluginStartupValidator>().StartingAsync(CancellationToken.None);

        provider.GetRequiredService<PluginRegistry>().Find("test.blob-spare")!.Health!.State.Should().Be(HealthState.Unhealthy);
    }

    [Fact]
    public async Task Validate__a_degraded_plugin_that_serves_a_selected_port__is_recorded_and_does_not_block_readiness()
    {
        var plugins = WithCheck<DegradedCheck>(TestPlugins.AllRequired(), "test.blob");
        using var provider = TestHost.Build(plugins, TestPlugins.SelectAllRequired());

        await provider.GetRequiredService<PluginStartupValidator>().StartingAsync(CancellationToken.None);

        provider.GetRequiredService<PluginRegistry>().Find("test.blob")!.Health!.State.Should().Be(HealthState.Degraded);
    }

    [Fact]
    public async Task Validate__a_health_check_that_throws__counts_as_unhealthy_and_says_what_was_thrown()
    {
        var plugins = WithCheck<ThrowingCheck>(TestPlugins.AllRequired(), "test.blob");
        using var provider = TestHost.Build(plugins, TestPlugins.SelectAllRequired());
        var validator = provider.GetRequiredService<PluginStartupValidator>();

        var act = () => validator.StartingAsync(CancellationToken.None);

        (await act.Should().ThrowAsync<PluginLoadException>()).WithMessage("*TimeoutException: No answer in 5 s.*");
    }

    [Fact]
    public async Task Validate__cancellation__is_passed_on_and_not_recorded_as_a_failure()
    {
        var plugins = WithCheck<CancelledCheck>(TestPlugins.AllRequired(), "test.blob");
        using var provider = TestHost.Build(plugins, TestPlugins.SelectAllRequired());
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var act = () => provider.GetRequiredService<PluginStartupValidator>().StartingAsync(cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        provider.GetRequiredService<PluginRegistry>().Find("test.blob")!.Health.Should().BeNull();
    }

    [Fact]
    public async Task Validate__a_selected_key_that_no_plugin_registers__fails_and_lists_the_keys()
    {
        using var provider = TestHost.Build(TestPlugins.AllRequired(), TestPlugins.SelectAllRequired(("Prism:Rag:Plugins:JobQueue:Provider", "nats")));

        var act = () => provider.GetRequiredService<PluginStartupValidator>().StartingAsync(CancellationToken.None);

        (await act.Should().ThrowAsync<PluginLoadException>()).WithMessage("*'Prism:Rag:Plugins:JobQueue:Provider' is 'nats'*available keys are: fake.*");
    }

    [Fact]
    public async Task Validate__a_selected_provider_that_cannot_be_created__fails_and_names_the_plugin()
    {
        var broken = TestPlugins.Candidate(TestPlugins.Manifest("test.blob", PortId.BlobStore), builder => builder.AddBlobStore<BlobStoreWithMissingDependency>("fake"));
        PluginCandidate[] plugins = [.. TestPlugins.AllRequired().Where(plugin => plugin.Manifest.Id != "test.blob"), broken];
        using var provider = TestHost.Build(plugins, TestPlugins.SelectAllRequired());

        var act = () => provider.GetRequiredService<PluginStartupValidator>().StartingAsync(CancellationToken.None);

        var exception = (await act.Should().ThrowAsync<PluginLoadException>()).Which;
        exception.PluginId.Should().Be("test.blob");
        exception.Setting.Should().Be("Prism:Rag:Plugins:BlobStore:Provider");
        exception.Message.Should().Contain("The BlobStore provider 'fake' of the plugin 'test.blob' could not be created");
    }

    [Fact]
    public async Task Validate__an_optional_port_with_a_provider__is_resolved_too()
    {
        var sandbox = TestPlugins.Candidate(TestPlugins.Manifest("test.sandbox", PortId.Sandbox), builder => builder.AddCodeSandbox<FakeSandbox>("fake"));
        using var provider = TestHost.Build([.. TestPlugins.AllRequired(), sandbox], TestPlugins.SelectAllRequired(("Prism:Rag:Plugins:Sandbox:Provider", "missing")));

        var act = () => provider.GetRequiredService<PluginStartupValidator>().StartingAsync(CancellationToken.None);

        (await act.Should().ThrowAsync<PluginLoadException>()).Which.Setting.Should().Be("Prism:Rag:Plugins:Sandbox:Provider");
    }

    [Fact]
    public async Task Lifecycle__the_validator_is_a_hosted_service_that_only_acts_before_start()
    {
        using var provider = TestHost.Build(TestPlugins.AllRequired(), TestPlugins.SelectAllRequired());
        var validator = provider.GetRequiredService<PluginStartupValidator>();

        provider.GetServices<IHostedService>().Should().ContainSingle().Which.Should().BeSameAs(validator);
        await validator.StartAsync(CancellationToken.None);
        await validator.StartedAsync(CancellationToken.None);
        await validator.StoppingAsync(CancellationToken.None);
        await validator.StopAsync(CancellationToken.None);
        await validator.StoppedAsync(CancellationToken.None);
    }

    [Fact]
    public void AddPrismRagPlugins__without_a_catalogue__reads_the_plugins_of_the_entry_assembly()
    {
        var services = new ServiceCollection();

        services.AddPrismRagPlugins(Config.Empty, new FakeHostEnvironment());

        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<PluginRegistry>().Plugins.Should().OnlyContain(plugin => plugin.Status == PluginStatus.Disabled);
    }

    private static PluginCandidate[] WithCheck<TCheck>(PluginCandidate[] plugins, string pluginId)
        where TCheck : class, Microsoft.Extensions.Diagnostics.HealthChecks.IHealthCheck =>
        [
            .. plugins.Select(plugin => plugin.Manifest.Id != pluginId
                ? plugin
                : TestPlugins.Candidate(plugin.Manifest, builder =>
                {
                    plugin.Plugin.Register(builder);
                    builder.AddHealthCheck<TCheck>("storage");
                })),
        ];
}

[Trait("Category", "Unit")]
public sealed class InMemoryHostTests
{
    [Fact]
    public async Task A_host_with_the_in_memory_plugin__starts_and_serves_every_required_port()
    {
        var services = new ServiceCollection();
        services.AddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddPrismRagPlugins(
            Config.From([.. PrismRag.Testing.Plugins.InMemoryPlugin.Settings.Select(setting => (setting.Key, setting.Value))]),
            new FakeHostEnvironment(),
            PluginCatalog.FromAssemblies(typeof(PrismRag.Testing.Plugins.InMemoryPlugin).Assembly));
        await using var provider = services.BuildServiceProvider();

        await provider.GetRequiredService<PluginStartupValidator>().StartingAsync(TestContext.Current.CancellationToken);

        var registry = provider.GetRequiredService<PluginRegistry>();
        registry.Find("testing.memory")!.Status.Should().Be(PluginStatus.Enabled);
        foreach (var port in PortSelectionOptions.RequiredPorts)
        {
            registry.FindProvider(port, "memory").Should().NotBeNull($"the in-memory plugin serves {port}");
        }

        provider.GetRequiredService<ISearchIndexProvider>().Should().BeOfType<PrismRag.Testing.Plugins.InMemorySearchIndexProvider>();
        provider.GetRequiredService<IJobQueue>().Should().BeOfType<PrismRag.Testing.Plugins.InMemoryJobQueue>();
        provider.GetRequiredService<IEventBus>().Should().BeOfType<PrismRag.Testing.Plugins.InMemoryEventBus>();
        provider.GetRequiredService<ILeaseProvider>().Should().BeOfType<PrismRag.Testing.Plugins.InMemoryLeaseProvider>();
        provider.GetRequiredService<ISecretStore>().Should().BeOfType<PrismRag.Testing.Plugins.InMemorySecretStore>();
        provider.GetRequiredService<PortResolver<ICodeSandbox>>().TryResolve(out var sandbox).Should().BeTrue();
        sandbox.Should().BeOfType<PrismRag.Testing.Plugins.FakeSandbox>();
        provider.GetRequiredService<PrismRag.Abstractions.Agents.IWorkflowHost>().Should().BeOfType<PrismRag.Testing.Plugins.InMemoryWorkflowHost>();

        // The port works end to end, not only resolves.
        var blobs = provider.GetRequiredService<IBlobStore>();
        var key = BlobKey.Temporary(PrismRag.SharedKernel.Ids.WorkspaceId.New(), "hello.txt");
        await blobs.PutAsync(key, new MemoryStream("hello"u8.ToArray()), null, TestContext.Current.CancellationToken);
        (await blobs.HeadAsync(key, TestContext.Current.CancellationToken))!.Length.Should().Be(5);
    }
}
[Trait("Category", "Unit")]
public sealed class PluginRegistryTests
{
    [Fact]
    public void Plugins__are_listed_by_id_with_their_status()
    {
        using var provider = TestHost.Build([TestPlugins.Fusion("test.zeta"), TestPlugins.Blob("test.alpha")]);
        var registry = provider.GetRequiredService<PluginRegistry>();

        registry.Plugins.Select(plugin => (plugin.Manifest.Id, plugin.Status, plugin.Origin)).Should().Equal(
            ("test.alpha", PluginStatus.Enabled, PluginOrigin.CompiledIn),
            ("test.zeta", PluginStatus.Enabled, PluginOrigin.CompiledIn));
        registry.Find("test.alpha")!.AssemblyName.Should().Be("PrismRag.Infrastructure.Tests");
        registry.Find("test.unknown").Should().BeNull();
    }

    [Fact]
    public void ReportHealth__changes_what_the_registry_shows()
    {
        using var provider = TestHost.Build([TestPlugins.Blob()]);
        var registry = provider.GetRequiredService<PluginRegistry>();
        var first = TestHost.Now;
        var second = first.AddMinutes(5);

        registry.Find("test.blob")!.Health.Should().BeNull();
        registry.ReportHealth("test.blob", HealthReport.Healthy, first);
        registry.Find("test.blob")!.Health.Should().Be(HealthReport.Healthy);
        registry.ReportHealth("test.blob", HealthReport.Unhealthy("The disk is full."), second);

        var entry = registry.Plugins.Should().ContainSingle().Subject;
        entry.Health!.State.Should().Be(HealthState.Unhealthy);
        entry.HealthCheckedAt.Should().Be(second);
        entry.Status.Should().Be(PluginStatus.Enabled, "health does not change whether a plugin is loaded");
    }

    [Fact]
    public void ReportHealth__for_a_plugin_that_is_not_known__is_ignored()
    {
        var registry = new PluginRegistry();

        registry.ReportHealth("test.unknown", HealthReport.Healthy, TestHost.Now);

        registry.Plugins.Should().BeEmpty();
    }

    [Fact]
    public void ProviderKeys__are_listed_in_order_and_found_by_key()
    {
        using var provider = TestHost.Build([TestPlugins.Blob("test.blob-s3", "s3"), TestPlugins.Blob("test.blob-fs", "filesystem"), TestPlugins.Fusion()]);
        var registry = provider.GetRequiredService<PluginRegistry>();

        registry.ProviderKeys(PortId.BlobStore).Should().Equal("filesystem", "s3");
        registry.ProviderKeys(PortId.FusionStrategy).Should().BeEmpty("a catalogue port has no keys");
        registry.FindProvider(PortId.BlobStore, "s3")!.PluginId.Should().Be("test.blob-s3");
        registry.FindProvider(PortId.BlobStore, "azure").Should().BeNull();
        registry.Registrations.Should().HaveCount(3);
        registry.HealthChecks.Should().BeEmpty();
    }
}

[Trait("Category", "Unit")]
public sealed class PluginSdkTests
{
    [Fact]
    public void PrismRagPluginBase__builds_the_manifest_from_the_constructor_the_assembly_and_the_contract()
    {
        var manifest = new CompiledInFusionPlugin().Manifest;

        manifest.Id.Should().Be("fixture.compiled-in");
        manifest.DisplayName.Should().Be("Fixture fusion (compiled in)");
        manifest.Implements.Should().Equal(PortId.FusionStrategy);
        manifest.ContractVersion.Should().Be(ContractVersion.Current);
        manifest.Version.Should().Be(new Version(0, 1, 0), "the version of the plugin's assembly");
        manifest.License.Should().Be("Apache-2.0");
        manifest.Stability.Should().Be(PluginStability.Stable);
        manifest.RequiresPlugins.Should().BeEmpty();
        manifest.HasNativeDependencies.Should().BeFalse();
        manifest.OptionsType.Should().BeNull();
        manifest.Validate().IsValid.Should().BeTrue();
    }

    [Fact]
    public void PrismRagPluginBase__a_plugin_overrides_a_property_to_say_more()
    {
        var plugin = new DetailedPlugin();

        plugin.Manifest.Should().BeSameAs(plugin.Manifest, "the manifest is built once");
        plugin.Manifest.Version.Should().Be(new Version(3, 1, 4));
        plugin.Manifest.Stability.Should().Be(PluginStability.Preview);
        plugin.Manifest.RequiresPlugins.Should().Equal("search.postgres");
        plugin.Manifest.HasNativeDependencies.Should().BeTrue();
        plugin.Manifest.OptionsType.Should().Be<FakeBlobOptions>();
    }

    [Fact]
    public void PrismRagPluginBase__an_id_or_a_name_that_is_empty__is_refused()
    {
        var noId = () => new NamedPlugin(" ", "Name");
        var noName = () => new NamedPlugin("test.named", " ");

        noId.Should().Throw<ArgumentException>();
        noName.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void PluginTelemetry__names_the_source_and_the_meter_after_the_plugin()
    {
        var manifest = new DetailedPlugin().Manifest;

        using var source = PluginTelemetry.CreateActivitySource(manifest);
        using var meter = PluginTelemetry.CreateMeter(manifest);
        var noId = () => PluginTelemetry.SourceName(" ");

        PluginTelemetry.SourceName("search.postgres").Should().Be("Prism.Rag.Plugin.search.postgres");
        PluginTelemetry.Wildcard.Should().Be("Prism.Rag.Plugin.*");
        source.Name.Should().Be("Prism.Rag.Plugin.test.detailed");
        source.Version.Should().Be("3.1.4");
        meter.Name.Should().Be("Prism.Rag.Plugin.test.detailed");
        meter.Version.Should().Be("3.1.4");
        noId.Should().Throw<ArgumentException>();
    }

    private sealed class NamedPlugin(string id, string name) : PrismRagPluginBase(id, name, PortId.FusionStrategy)
    {
        public override void Register(IPluginBuilder builder) => builder.AddFusionStrategy<FakeFusion>();
    }

    private sealed class DetailedPlugin() : PrismRagPluginBase("test.detailed", "Detailed", PortId.BlobStore)
    {
        protected override Version Version => new(3, 1, 4);

        protected override PluginStability Stability => PluginStability.Preview;

        protected override IReadOnlyList<string> RequiresPlugins => ["search.postgres"];

        protected override bool HasNativeDependencies => true;

        protected override Type? OptionsType => typeof(FakeBlobOptions);

        public override void Register(IPluginBuilder builder) => builder.AddBlobStore<FakeBlobStore>("detailed");
    }
}
