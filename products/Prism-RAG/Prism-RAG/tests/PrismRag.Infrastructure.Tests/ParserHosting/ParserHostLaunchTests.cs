using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Storage;
using PrismRag.Infrastructure.ParserHosting;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Infrastructure.Tests.Plugins;
using PrismRag.Testing.Plugins;

namespace PrismRag.Infrastructure.Tests.ParserHosting;

[Trait("Category", "Unit")]
public sealed class ParserHostLaunchTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("prismrag-launch-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static (PluginRegistry Registry, IDocumentParser[] Parsers) Registry()
    {
        var services = new ServiceCollection();
        var candidates = new[]
        {
            TestPlugins.Candidate(TestPlugins.Manifest("test.isolated", PortId.DocumentParser) with { RequiresPlugins = ["test.models"] }, builder => builder.AddDocumentParser<IsolatedParser>()),
            TestPlugins.Candidate(TestPlugins.Manifest("test.inprocess", PortId.DocumentParser), builder => builder.AddDocumentParser<InProcessParser>()),
            TestPlugins.Candidate(TestPlugins.Manifest("test.layout", PortId.LayoutAnalyzer), builder => builder.AddLayoutAnalyzer<IdleLayoutAnalyzer>()),
            TestPlugins.Candidate(TestPlugins.Manifest("test.models"), _ => { }),
        };
        var configuration = Config.From(TestPlugins.Enable("test.isolated", "test.inprocess", "test.layout", "test.models"));
        var registry = PluginHost.Load(services, configuration, new FakeHostEnvironment(), PluginCatalog.FromCandidates(candidates), PluginLoadOptions.FromConfiguration(configuration));
        return (registry, [new IsolatedParser(), new InProcessParser()]);
    }

    private ParserHostLocation Location(params string[] files)
    {
        foreach (var file in files)
        {
            File.WriteAllText(Path.Combine(_folder, file), string.Empty);
        }

        return new ParserHostLocation(_folder, "/usr/share/dotnet/dotnet", null);
    }

    [Fact]
    public void The_child__is_given_its_limits__the_plugins_it_runs_with_their_settings__and_the_dynamic_folder()
    {
        var (registry, parsers) = Registry();
        var configuration = Config.From(
            ("Prism:Rag:Plugins:Load:Enabled:0", "test.isolated"),
            ("Prism:Rag:Plugins:Load:DynamicDirectory", "plugins"),
            ("Prism:Rag:Plugins:Load:AllowList:0", new string('a', 64)),
            ("Prism:Rag:Plugins:Catalogue:test.isolated:Dpi", "200"),
            ("Prism:Rag:Plugins:Catalogue:test.inprocess:Secret", "not for the child"),
            ("ConnectionStrings:prismrag", "Host=db;Password=secret"),
            ("Logging:LogLevel:Default", "Information"));
        var environment = new FakeHostEnvironment { EnvironmentName = "Staging", ContentRootPath = _folder };

        var launch = ParserHostLaunchSettings.Create(new ParserHostOptions { MemoryLimitMegabytes = 2048, MaximumPages = 300, MaximumPixelsPerPage = 1000 }, configuration, environment, registry, parsers, Location("PrismRag.ParserHost.dll"));

        launch.FileName.Should().Be("/usr/share/dotnet/dotnet");
        launch.Arguments.Should().Equal(Path.Combine(_folder, "PrismRag.ParserHost.dll"));
        launch.WorkingDirectory.Should().Be(_folder);
        launch.Environment.Should().Equal(new Dictionary<string, string>
        {
            ["DOTNET_GCHeapHardLimit"] = "0x60000000",
            ["DOTNET_gcServer"] = "0",
            ["DOTNET_ENVIRONMENT"] = "Staging",
            ["Prism__Rag__ParserHost__MaximumPages"] = "300",
            ["Prism__Rag__ParserHost__MaximumPixelsPerPage"] = "1000",
            ["Prism__Rag__Plugins__Load__Enabled__0"] = "test.isolated",
            ["Prism__Rag__Plugins__Load__Enabled__1"] = "test.layout",
            ["Prism__Rag__Plugins__Load__Enabled__2"] = "test.models",
            ["Prism__Rag__Plugins__Load__DynamicDirectory"] = Path.Combine(_folder, "plugins"),
            ["Prism__Rag__Plugins__Load__AllowList__0"] = new string('a', 64),
            ["Prism__Rag__Plugins__Catalogue__test.isolated__Dpi"] = "200",
            ["Logging__LogLevel__Default"] = "Information",
        });
    }

    [Fact]
    public void The_plugins_named_in_the_options__are_the_ones_the_child_loads()
    {
        var (registry, parsers) = Registry();

        var launch = ParserHostLaunchSettings.Create(new ParserHostOptions { Plugins = ["parsing.pdf"] }, Config.From(), new FakeHostEnvironment(), registry, parsers, Location("PrismRag.ParserHost.dll"));

        launch.Environment.Where(variable => variable.Key.StartsWith("Prism__Rag__Plugins__Load__Enabled", StringComparison.Ordinal)).Should().ContainSingle().Which.Value.Should().Be("parsing.pdf");
    }

    [Fact]
    public void Without_a_plugin_registry__the_child_loads_nothing()
    {
        ParserHostLaunchSettings.ChildPlugins(null, [new IsolatedParser()]).Should().BeEmpty();
    }

    [Fact]
    public void The_parser_host__is_found_where_it_is_installed()
    {
        var dotnet = "/usr/share/dotnet/dotnet";
        var assembly = Path.Combine(_folder, "PrismRag.ParserHost.dll");
        var executable = Path.Combine(_folder, OperatingSystem.IsWindows() ? "PrismRag.ParserHost.exe" : "PrismRag.ParserHost");

        FluentActions.Invoking(() => ParserHostLaunch.Locate(null, _folder, dotnet, null)).Should().Throw<ParserHostFaultException>().Which.Reason.Should().Be(ParserHostFaultReason.StartFailed);

        File.WriteAllText(executable, string.Empty);
        ParserHostLaunch.Locate(null, _folder, "/app/PrismRag.Worker", null).Should().Be((executable, (IReadOnlyList<string>)[]));

        File.WriteAllText(assembly, string.Empty);
        var viaDotnet = ParserHostLaunch.Locate(null, _folder, dotnet, null);
        viaDotnet.FileName.Should().Be(dotnet);
        viaDotnet.Arguments.Should().Equal(assembly);
        ParserHostLaunch.Locate(null, _folder, "/app/PrismRag.Worker", "/opt/dotnet/dotnet").FileName.Should().Be("/opt/dotnet/dotnet");

        File.Delete(executable);
        ParserHostLaunch.Locate(null, _folder, "/app/PrismRag.Worker", null).FileName.Should().Be("dotnet");
    }

    [Fact]
    public void A_configured_path__is_taken_as_it_is()
    {
        var configured = Path.Combine(_folder, "custom", "PrismRag.ParserHost.dll");

        var assembly = ParserHostLaunch.Locate(configured, _folder, "C:/dotnet/dotnet.exe", null);
        var executable = ParserHostLaunch.Locate("bin/host", _folder, null, null);

        assembly.FileName.Should().Be("C:/dotnet/dotnet.exe");
        assembly.Arguments.Should().Equal(configured);
        executable.FileName.Should().Be(Path.GetFullPath("bin/host", _folder));
        executable.Arguments.Should().BeEmpty();
        ParserHostLaunch.Locate(configured, _folder, null, null).FileName.Should().Be("dotnet");
    }

    [Fact]
    public void The_start_information__redirects_the_streams__and_withholds_the_platform_settings_of_the_worker()
    {
        var inherited = $"Prism__Rag__LaunchTest__{Guid.CreateVersion7():N}";
        var secret = $"ConnectionStrings__launch{Guid.CreateVersion7():N}";
        Environment.SetEnvironmentVariable(inherited, "1");
        Environment.SetEnvironmentVariable(secret, "Password=secret");
        try
        {
            var start = new ParserHostLaunch("host", ["a b", "c"], new Dictionary<string, string> { ["Prism__Rag__Plugins__Load__Enabled__0"] = "x" }) { WorkingDirectory = _folder }.ToStartInfo();

            start.ArgumentList.Should().Equal("a b", "c");
            start.RedirectStandardInput.Should().BeTrue();
            start.RedirectStandardOutput.Should().BeTrue();
            start.RedirectStandardError.Should().BeTrue();
            start.UseShellExecute.Should().BeFalse();
            start.WorkingDirectory.Should().Be(_folder);
            start.StandardInputEncoding!.GetPreamble().Should().BeEmpty("a byte-order mark would break the first message");
            start.Environment.Should().NotContainKey(inherited).And.NotContainKey(secret);
            start.Environment["Prism__Rag__Plugins__Load__Enabled__0"].Should().Be("x");
        }
        finally
        {
            Environment.SetEnvironmentVariable(inherited, null);
            Environment.SetEnvironmentVariable(secret, null);
        }
    }

    [Fact]
    public async Task A_factory_that_cannot_prepare_the_launch__fails_the_start()
    {
        var factory = new ParserHostProcessFactory(() => throw new InvalidOperationException("No configuration."), new ParserHostOptions(), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<ParserHostProcess>.Instance);

        var start = async () => await factory.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<ParserHostFaultException>()).Which.Reason.Should().Be(ParserHostFaultReason.StartFailed);
    }

    [Fact]
    public async Task A_program_that_does_not_exist__fails_the_start()
    {
        var factory = new ParserHostProcessFactory(() => new ParserHostLaunch(Path.Combine(_folder, "no-such-host"), [], new Dictionary<string, string>()), new ParserHostOptions(), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<ParserHostProcess>.Instance);

        var start = async () => await factory.StartAsync(TestContext.Current.CancellationToken);

        (await start.Should().ThrowAsync<ParserHostFaultException>()).WithMessage("*could not be started*").Which.Reason.Should().Be(ParserHostFaultReason.StartFailed);
    }

    private sealed class InProcessParser : IDocumentParser
    {
        public ParserDescriptor Descriptor { get; } = new() { Id = "test.inprocess", DisplayName = "In process", Version = "1", Formats = ["txt"] };

        public bool CanParse(SourceFileInfo file, ParserOptions options) => true;

        public Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

[Trait("Category", "Unit")]
public sealed class ParserExecutionTests
{
    private static ServiceProvider Services(params (string Key, string? Value)[] settings)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IBlobStore>(new InMemoryBlobStore());
        services.AddParserHosting(Config.From(settings));
        services.AddParserHosting(Config.From(settings));
        return services.BuildServiceProvider();
    }

    [Fact]
    public void A_parser_that_asks_for_the_parser_host__runs_there__one_adapter_per_parser()
    {
        using var services = Services();
        var execution = services.GetRequiredService<ParserExecution>();
        var isolated = new IsolatedParser();

        var first = execution.For(isolated);
        var again = execution.For(isolated);

        first.Should().BeOfType<OutOfProcessParser>().And.BeSameAs(again);
        first.Descriptor.Should().BeSameAs(isolated.Descriptor);
    }

    [Theory]
    [InlineData(IsolationMode.InProcess)]
    [InlineData(IsolationMode.Remote)]
    public void Any_other_parser__runs_as_it_is(IsolationMode isolation)
    {
        using var services = Services();
        var parser = new IsolatedParser("test.other", isolation);

        services.GetRequiredService<ParserExecution>().For(parser).Should().BeSameAs(parser);
    }

    [Fact]
    public void The_options__are_read_from_their_section__and_the_registration_is_made_once()
    {
        using var services = Services(("Prism:Rag:ParserHost:PoolSize", "5"), ("Prism:Rag:ParserHost:TimeLimit", "00:01:00"), ("Prism:Rag:ParserHost:Plugins:0", "parsing.pdf"));

        var options = services.GetRequiredService<ParserHostOptions>();

        options.PoolSize.Should().Be(5);
        options.TimeLimit.Should().Be(TimeSpan.FromMinutes(1));
        options.Plugins.Should().Equal("parsing.pdf");
        services.GetServices<ParserExecution>().Should().ContainSingle();
        services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations.Should().ContainSingle(registration => registration.Name == "parser-host");
        services.GetRequiredService<IParserHostChildFactory>().Should().BeOfType<ParserHostProcessFactory>();
    }
}

[Trait("Category", "Unit")]
public sealed class PoisonInputTrackerTests
{
    private readonly FakeTimeProvider _time = new();

    [Fact]
    public void A_failure__is_counted_per_input__and_forgotten_after_a_while()
    {
        var tracker = new PoisonInputTracker(_time, new ParserHostOptions { PoisonMemory = TimeSpan.FromHours(1) });

        tracker.RecordFault("a").Should().Be(1);
        tracker.RecordFault("b").Should().Be(1);
        tracker.RecordFault("a").Should().Be(2);
        tracker.FaultsOf("a").Should().Be(2);
        tracker.FaultsOf("c").Should().Be(0);

        _time.Advance(TimeSpan.FromHours(2));

        tracker.FaultsOf("a").Should().Be(0);
        tracker.RecordFault("a").Should().Be(1, "a failure long ago does not count");
    }

    [Fact]
    public void The_oldest_inputs__are_forgotten_beyond_the_capacity()
    {
        var tracker = new PoisonInputTracker(_time, new ParserHostOptions());
        tracker.RecordFault("first");
        for (var index = 0; index < PoisonInputTracker.Capacity; index++)
        {
            _time.Advance(TimeSpan.FromMilliseconds(1));
            tracker.RecordFault($"input-{index}");
        }

        tracker.FaultsOf("first").Should().Be(0);
        tracker.FaultsOf($"input-{PoisonInputTracker.Capacity - 1}").Should().Be(1);
    }
}
