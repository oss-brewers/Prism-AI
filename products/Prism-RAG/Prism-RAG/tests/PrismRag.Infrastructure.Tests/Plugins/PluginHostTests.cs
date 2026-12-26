using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.Plugins;

namespace PrismRag.Infrastructure.Tests.Plugins;

[Trait("Category", "Unit")]
public sealed class PluginHostTests
{
    private readonly ServiceCollection _services = [];
    private readonly FakeHostEnvironment _environment = new();

    [Fact]
    public void Load__an_enabled_plugin__is_registered_and_listed_as_enabled()
    {
        var registry = Load([TestPlugins.Blob()], TestPlugins.Enable("test.blob"));

        registry.Find("test.blob")!.Status.Should().Be(PluginStatus.Enabled);
        registry.Registrations.Should().ContainSingle().Which.Should().Be(new PortRegistration(PortId.BlobStore, "fake", "test.blob", typeof(FakeBlobStore)) { ServiceType = typeof(IBlobStore) });
        using var provider = _services.BuildServiceProvider();
        provider.GetRequiredKeyedService<IBlobStore>("fake").Should().BeOfType<FakeBlobStore>();
    }

    [Fact]
    public void Load__a_plugin_that_is_not_enabled__is_listed_as_disabled_and_registers_nothing()
    {
        var registry = Load([TestPlugins.Blob(), TestPlugins.Fusion()], TestPlugins.Enable("test.fusion"));

        registry.Find("test.blob")!.Status.Should().Be(PluginStatus.Disabled);
        registry.Find("test.fusion")!.Status.Should().Be(PluginStatus.Enabled);
        registry.ProviderKeys(PortId.BlobStore).Should().BeEmpty();
        _services.Should().NotContain(service => service.ServiceType == typeof(IBlobStore));
    }

    [Fact]
    public void Load__an_enabled_id_that_no_plugin_has__fails_and_names_it()
    {
        var act = () => Load([TestPlugins.Blob()], TestPlugins.Enable("test.missing"));

        var exception = act.Should().Throw<PluginLoadException>().Which;
        exception.PluginId.Should().Be("test.missing");
        exception.Setting.Should().Be("Prism:Rag:Plugins:Load:Enabled");
        exception.Message.Should().Contain("'test.missing'").And.Contain("test.blob");
    }

    [Fact]
    public void Load__an_unknown_id_on_a_host_without_plugins__says_that_none_are_compiled_in()
    {
        var act = () => Load([], TestPlugins.Enable("test.missing"));

        act.Should().Throw<PluginLoadException>().WithMessage("*no plugins compiled in*");
    }

    [Theory]
    [InlineData("2.0", "1.0")]
    [InlineData("1.0", "2.0")]
    public void Load__a_plugin_of_another_major_contract_version__is_rejected(string pluginVersion, string hostVersion)
    {
        var manifest = TestPlugins.Manifest("test.fusion", PortId.FusionStrategy) with { ContractVersion = pluginVersion };

        var act = () => Load([TestPlugins.Candidate(manifest, builder => builder.AddFusionStrategy<FakeFusion>())], TestPlugins.Enable("test.fusion"), hostVersion);

        var exception = act.Should().Throw<PluginLoadException>().Which;
        exception.PluginId.Should().Be("test.fusion");
        exception.Message.Should().Contain(pluginVersion).And.Contain(hostVersion);
    }

    [Fact]
    public void Load__a_plugin_with_a_newer_minor_contract_version_than_the_host__is_rejected()
    {
        var manifest = TestPlugins.Manifest("test.fusion", PortId.FusionStrategy) with { ContractVersion = "1.4" };
        PluginCandidate[] plugins = [TestPlugins.Candidate(manifest, builder => builder.AddFusionStrategy<FakeFusion>())];

        var newer = () => Load(plugins, TestPlugins.Enable("test.fusion"), "1.3");
        var same = () => Load(plugins, TestPlugins.Enable("test.fusion"), "1.4");

        newer.Should().Throw<PluginLoadException>().WithMessage("*1.4*1.3*");
        same.Should().NotThrow();
    }

    [Fact]
    public void Load__a_plugin_whose_required_plugin_is_not_enabled__fails_and_names_both()
    {
        var manifest = TestPlugins.Manifest("test.fusion", PortId.FusionStrategy) with { RequiresPlugins = ["test.blob", "test.other"] };
        PluginCandidate[] plugins = [TestPlugins.Candidate(manifest, builder => builder.AddFusionStrategy<FakeFusion>()), TestPlugins.Blob()];

        var act = () => Load(plugins, TestPlugins.Enable("test.fusion", "test.blob"));

        var exception = act.Should().Throw<PluginLoadException>().Which;
        exception.PluginId.Should().Be("test.fusion");
        exception.Message.Should().Contain("'test.other'").And.NotContain("'test.blob',");
    }

    [Fact]
    public void Load__a_plugin_whose_required_plugins_are_enabled__loads()
    {
        var manifest = TestPlugins.Manifest("test.fusion", PortId.FusionStrategy) with { RequiresPlugins = ["test.blob"] };
        PluginCandidate[] plugins = [TestPlugins.Candidate(manifest, builder => builder.AddFusionStrategy<FakeFusion>()), TestPlugins.Blob()];

        var registry = Load(plugins, TestPlugins.Enable("test.fusion", "test.blob"));

        registry.Plugins.Should().OnlyContain(plugin => plugin.Status == PluginStatus.Enabled);
    }

    [Fact]
    public void Load__settings_that_fail_validation__fail_and_name_the_key()
    {
        var act = () => Load(
            [OptionsPlugin()],
            [.. TestPlugins.Enable("test.blob"), ("Prism:Rag:Plugins:BlobStore:Options:Parallelism", "500")]);

        var exception = act.Should().Throw<PluginLoadException>().Which;
        exception.PluginId.Should().Be("test.blob");
        exception.Setting.Should().StartWith("Prism:Rag:Plugins:BlobStore:Options:");
        exception.Message.Should().Contain("Prism:Rag:Plugins:BlobStore:Options:Root").And.Contain("Prism:Rag:Plugins:BlobStore:Options:Parallelism");
    }

    [Fact]
    public void Load__a_setting_of_the_wrong_type__fails_and_names_the_section()
    {
        var act = () => Load(
            [OptionsPlugin()],
            [.. TestPlugins.Enable("test.blob"), ("Prism:Rag:Plugins:BlobStore:Options:Parallelism", "many")]);

        var exception = act.Should().Throw<PluginLoadException>().Which;
        exception.Setting.Should().Be("Prism:Rag:Plugins:BlobStore:Options");
        exception.Message.Should().Contain("Parallelism");
    }

    [Fact]
    public void Load__valid_settings__are_bound_and_handed_to_the_plugin_services()
    {
        Load(
            [OptionsPlugin()],
            [
                .. TestPlugins.Enable("test.blob"),
                ("Prism:Rag:Plugins:Catalogue:test.blob:Region", "eu"),
                ("Prism:Rag:Plugins:Catalogue:test.blob:Root", "/overridden"),
                ("Prism:Rag:Plugins:BlobStore:Options:Root", "/var/blobs"),
                ("Prism:Rag:Plugins:BlobStore:Options:Parallelism", "8"),
            ]);

        using var provider = _services.BuildServiceProvider();
        var options = provider.GetRequiredKeyedService<IBlobStore>("fake").Should().BeOfType<BlobStoreWithOptions>().Which.Options;
        options.Root.Should().Be("/var/blobs", "the options of the port override the catalogue section");
        options.Parallelism.Should().Be(8);
        options.Region.Should().Be("eu");
    }

    [Fact]
    public void Load__a_plugin_sees_only_its_own_settings()
    {
        string?[] seen = [];
        var plugin = TestPlugins.Candidate(TestPlugins.Manifest("test.fusion", PortId.FusionStrategy), builder =>
        {
            seen = [builder.Configuration["Weight"], builder.Configuration["Prism:Rag:Plugins:BlobStore:Options:Root"], builder.Environment.EnvironmentName];
            builder.AddFusionStrategy<FakeFusion>();
        });

        Load(
            [plugin],
            [.. TestPlugins.Enable("test.fusion"), ("Prism:Rag:Plugins:Catalogue:test.fusion:Weight", "3"), ("Prism:Rag:Plugins:BlobStore:Options:Root", "/var/blobs")]);

        seen.Should().Equal("3", null, "Test");
    }

    [Fact]
    public void Load__a_plugin_that_throws_while_registering__fails_with_the_plugin_id_and_the_cause()
    {
        var cause = new InvalidOperationException("The native library is missing.");
        var plugin = TestPlugins.Candidate(TestPlugins.Manifest("test.fusion", PortId.FusionStrategy), _ => throw cause);

        var act = () => Load([plugin], TestPlugins.Enable("test.fusion"));

        var exception = act.Should().Throw<PluginLoadException>().Which;
        exception.PluginId.Should().Be("test.fusion");
        exception.InnerException.Should().BeSameAs(cause);
        exception.Message.Should().Contain("The native library is missing.");
    }

    [Fact]
    public void Load__a_plugin_that_registers_a_port_its_manifest_does_not_declare__is_rejected()
    {
        var plugin = TestPlugins.Candidate(TestPlugins.Manifest("test.fusion", PortId.FusionStrategy), builder => builder.AddBlobStore<FakeBlobStore>("fake"));

        var act = () => Load([plugin], TestPlugins.Enable("test.fusion"));

        act.Should().Throw<PluginLoadException>().WithMessage("*BlobStore*does not declare*FusionStrategy*");
    }

    [Fact]
    public void Load__a_plugin_that_declares_a_port_and_registers_nothing_for_it__is_rejected()
    {
        var plugin = TestPlugins.Candidate(
            TestPlugins.Manifest("test.fusion", PortId.FusionStrategy, PortId.Chunker, PortId.Enricher),
            builder => builder.AddFusionStrategy<FakeFusion>());

        var act = () => Load([plugin], TestPlugins.Enable("test.fusion"));

        act.Should().Throw<PluginLoadException>().WithMessage("*Chunker, Enricher*registered nothing*");
    }

    [Fact]
    public void Load__two_plugins_that_register_one_provider_key__are_rejected_and_both_named()
    {
        var act = () => Load([TestPlugins.Blob("test.blob-a"), TestPlugins.Blob("test.blob-b")], TestPlugins.Enable("test.blob-a", "test.blob-b"));

        act.Should().Throw<PluginLoadException>().WithMessage("*'test.blob-b'*'fake'*'test.blob-a'*");
    }

    [Theory]
    [InlineData("none")]
    [InlineData("None")]
    public void Load__a_provider_key_that_means_no_provider__is_rejected(string key)
    {
        var act = () => Load([TestPlugins.Blob(key: key)], TestPlugins.Enable("test.blob"));

        act.Should().Throw<PluginLoadException>().WithMessage("*reserved*");
    }

    [Fact]
    public void Load__a_plugin_that_removes_a_service_registered_before_it__is_rejected()
    {
        _services.AddSingleton(TimeProvider.System);
        var plugin = TestPlugins.Candidate(TestPlugins.Manifest("test.fusion", PortId.FusionStrategy), builder =>
        {
            builder.Services.Clear();
            builder.AddFusionStrategy<FakeFusion>();
        });

        var act = () => Load([plugin], TestPlugins.Enable("test.fusion"));

        act.Should().Throw<PluginLoadException>().WithMessage("*removed or replaced*");
    }

    [Fact]
    public void Load__a_plugin_that_replaces_a_service_registered_before_it__is_rejected()
    {
        _services.AddSingleton(TimeProvider.System);
        var plugin = TestPlugins.Candidate(TestPlugins.Manifest("test.fusion", PortId.FusionStrategy), builder =>
        {
            builder.Services[0] = ServiceDescriptor.Singleton<TimeProvider>(new Microsoft.Extensions.Time.Testing.FakeTimeProvider());
            builder.AddFusionStrategy<FakeFusion>();
        });

        var act = () => Load([plugin], TestPlugins.Enable("test.fusion"));

        act.Should().Throw<PluginLoadException>().WithMessage("*removed or replaced*");
    }

    [Fact]
    public void Load__an_agent_port_registered_through_the_service_collection__is_recorded()
    {
        var plugin = TestPlugins.Candidate(
            TestPlugins.Manifest("test.tools", PortId.AgentTool),
            builder => builder.Services.AddSingleton<PrismRag.Abstractions.Agents.IAgentToolProvider, FakeToolProvider>());

        var registry = Load([plugin], TestPlugins.Enable("test.tools"));

        registry.Registrations.Should().ContainSingle().Which.Should().Be(new PortRegistration(PortId.AgentTool, null, "test.tools", typeof(FakeToolProvider)));
    }

    [Fact]
    public void Load__an_agent_port_the_manifest_does_not_declare__is_rejected()
    {
        var plugin = TestPlugins.Candidate(TestPlugins.Manifest("test.fusion", PortId.FusionStrategy), builder =>
        {
            builder.AddFusionStrategy<FakeFusion>();
            builder.Services.AddSingleton<PrismRag.Abstractions.Agents.IAgentToolProvider>(new FakeToolProvider());
        });

        var act = () => Load([plugin], TestPlugins.Enable("test.fusion"));

        act.Should().Throw<PluginLoadException>().WithMessage("*AgentTool*does not declare*");
    }

    [Fact]
    public void Load__options_that_are_not_valid__fail_before_any_plugin_is_touched()
    {
        var touched = false;
        var plugin = TestPlugins.Candidate(TestPlugins.Manifest("test.fusion", PortId.FusionStrategy), _ => touched = true);

        var act = () => Load([plugin], TestPlugins.Enable("test.fusion", "Not An Id"));

        act.Should().Throw<PluginLoadException>().Which.Setting.Should().Be("Prism:Rag:Plugins:Load:Enabled");
        touched.Should().BeFalse();
    }

    [Fact]
    public void Load__every_catalogue_and_infrastructure_registration__is_recorded_under_its_port()
    {
        var everything = TestPlugins.Candidate(TestPlugins.Manifest("test.everything", [.. PortId.Infrastructure, .. CataloguePorts()]), builder => builder
            .AddSearchIndexProvider<FakeSearchIndexProvider>("fake")
            .AddBlobStore<FakeBlobStore>("fake")
            .AddJobQueue<FakeJobQueue>("fake")
            .AddEventBus<FakeEventBus>("fake")
            .AddLeaseProvider<FakeLeaseProvider>("fake")
            .AddSecretStore<FakeSecretStore>("fake")
            .AddCodeSandbox<FakeSandbox>("fake")
            .AddUsageSink<FakeUsageSink>("fake")
            .AddWorkflowHost<FakeWorkflowHost>("fake")
            .AddProvider<Microsoft.Extensions.Caching.Distributed.IDistributedCache, Microsoft.Extensions.Caching.Distributed.MemoryDistributedCache>(PortId.Cache, "fake")
            .AddModelProvider<FakeModelProvider>()
            .AddDocumentParser<FakeParser>()
            .AddLayoutAnalyzer<FakeLayoutAnalyzer>()
            .AddChunker<FakeChunker>()
            .AddEnricher<FakeEnricher>()
            .AddKnowledgeCompiler<FakeCompiler>()
            .AddConnector<FakeConnector>()
            .AddChannel<FakeChannel>()
            .AddWebSearch<FakeWebSearch>()
            .AddTextAnalyzer<FakeAnalyzer>()
            .AddRetrievalStep<FakeRetrievalStep>()
            .AddFusionStrategy<FakeFusion>()
            .AddHealthCheck<HealthyCheck>("everything"));

        var registry = Load([everything], TestPlugins.Enable("test.everything"));

        registry.Registrations.Select(registration => registration.Port).Should().BeEquivalentTo([.. PortId.Infrastructure, .. CataloguePorts()]);
        registry.Registrations.Where(registration => registration.Port.IsInfrastructure).Should().OnlyContain(registration => registration.Key == "fake");
        registry.Registrations.Where(registration => !registration.Port.IsInfrastructure).Should().OnlyContain(registration => registration.Key == null);
        registry.HealthChecks.Should().ContainSingle().Which.Should().Be(new PluginHealthCheck("test.everything", "everything", typeof(HealthyCheck)));
        using var provider = _services.BuildServiceProvider();
        provider.GetServices<IFusionStrategy>().Should().ContainSingle();
    }

    [Fact]
    public void SettingsPathOf__points_to_the_port_options_or_to_the_catalogue_section()
    {
        PluginHost.SettingsPathOf(TestPlugins.Manifest("test.queue", PortId.FusionStrategy, PortId.JobQueue, PortId.EventBus)).Should().Be("Prism:Rag:Plugins:JobQueue:Options");
        PluginHost.SettingsPathOf(TestPlugins.Manifest("test.fusion", PortId.FusionStrategy)).Should().Be("Prism:Rag:Plugins:Catalogue:test.fusion");
    }

    private static PortId[] CataloguePorts() =>
    [
        PortId.ModelProvider, PortId.DocumentParser, PortId.LayoutAnalyzer, PortId.Chunker, PortId.Enricher, PortId.KnowledgeCompiler,
        PortId.Connector, PortId.Channel, PortId.WebSearch, PortId.TextAnalyzer, PortId.RetrievalStep, PortId.FusionStrategy,
    ];

    private static PluginCandidate OptionsPlugin() => TestPlugins.Candidate(
        TestPlugins.Manifest("test.blob", PortId.BlobStore) with { OptionsType = typeof(FakeBlobOptions) },
        builder => builder.AddBlobStore<BlobStoreWithOptions>("fake"));

    private PluginRegistry Load(PluginCandidate[] plugins, (string Key, string? Value)[] settings, string hostContractVersion = ContractVersion.Current)
    {
        var configuration = Config.From(settings);
        return PluginHost.Load(
            _services,
            configuration,
            _environment,
            PluginCatalog.FromCandidates(plugins),
            PluginLoadOptions.FromConfiguration(configuration),
            hostContractVersion);
    }

    private sealed class FakeToolProvider : PrismRag.Abstractions.Agents.IAgentToolProvider
    {
        public IReadOnlyList<PrismRag.Abstractions.Agents.ToolDescriptor> Describe() => [];

        public ValueTask<IReadOnlyList<Microsoft.Extensions.AI.AITool>> CreateToolsAsync(
            PrismRag.Abstractions.Agents.ToolActivationContext context,
            CancellationToken cancellationToken) => ValueTask.FromResult<IReadOnlyList<Microsoft.Extensions.AI.AITool>>([]);
    }
}
