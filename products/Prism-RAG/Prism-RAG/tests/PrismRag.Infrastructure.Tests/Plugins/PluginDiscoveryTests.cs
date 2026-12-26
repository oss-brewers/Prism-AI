using System.Runtime.Loader;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Fixtures.CompiledInPlugin;
using PrismRag.Infrastructure.Plugins;

namespace PrismRag.Infrastructure.Tests.Plugins;

[Trait("Category", "Unit")]
public sealed class PluginCatalogTests
{
    [Fact]
    public void FromAssemblies__an_assembly_with_the_plugin_attribute__is_found()
    {
        var catalog = PluginCatalog.FromAssemblies(typeof(CompiledInFusionPlugin).Assembly);

        var candidate = catalog.Plugins.Should().ContainSingle().Subject;
        candidate.Manifest.Id.Should().Be(CompiledInFusionPlugin.PluginId);
        candidate.Origin.Should().Be(PluginOrigin.CompiledIn);
        candidate.AssemblyName.Should().Be("PrismRag.Fixtures.CompiledInPlugin");
        catalog.Find(CompiledInFusionPlugin.PluginId).Should().BeSameAs(candidate);
        catalog.Find("fixture.unknown").Should().BeNull();
    }

    [Fact]
    public void FromAssemblies__an_assembly_without_the_attribute__is_ignored()
    {
        var catalog = PluginCatalog.FromAssemblies(typeof(string).Assembly, typeof(PluginCatalogTests).Assembly);

        catalog.Plugins.Should().BeEmpty();
        PluginCatalog.Empty.Plugins.Should().BeEmpty();
    }

    [Fact]
    public void FromAssemblies__the_same_assembly_twice__is_read_once()
    {
        var assembly = typeof(CompiledInFusionPlugin).Assembly;

        PluginCatalog.FromAssemblies(assembly, assembly).Plugins.Should().ContainSingle();
    }

    [Fact]
    public void FromTypes__two_plugins_with_one_id__fail_and_name_the_id()
    {
        var act = () => PluginCatalog.FromTypes([typeof(FirstTwin), typeof(SecondTwin)], PluginOrigin.CompiledIn);

        var exception = act.Should().Throw<PluginLoadException>().Which;
        exception.PluginId.Should().Be("test.twin");
        exception.Message.Should().Contain("'test.twin'").And.Contain("unique");
    }

    [Fact]
    public void FromHost__reads_the_plugin_assemblies_the_host_names_in_its_metadata()
    {
        var catalog = PluginCatalog.FromHost(typeof(PluginCatalogTests).Assembly);

        catalog.Plugins.Should().ContainSingle().Which.Manifest.Id.Should().Be(CompiledInFusionPlugin.PluginId);
    }

    [Fact]
    public void FromHost__a_named_assembly_that_cannot_be_loaded__fails_and_names_it()
    {
        // The fixture assembly names an assembly that does not exist.
        var act = () => PluginCatalog.FromHost(typeof(CompiledInFusionPlugin).Assembly);

        act.Should().Throw<PluginLoadException>().WithMessage("*'PrismRag.Fixtures.NoSuchAssembly'*could not be loaded*");
    }

    [Theory]
    [InlineData(typeof(NotAPlugin), "is not a concrete IPrismRagPlugin")]
    [InlineData(typeof(AbstractPlugin), "is not a concrete IPrismRagPlugin")]
    [InlineData(typeof(PluginWithParameters), "constructor without parameters")]
    [InlineData(typeof(PluginThatThrows), "could not be created: The licence file is missing.")]
    [InlineData(typeof(PluginWithoutManifest), "has no manifest")]
    [InlineData(typeof(PluginWithBadManifest), "is not valid")]
    public void Instantiate__an_entry_point_that_cannot_serve_as_one__fails_and_says_why(Type type, string expected)
    {
        var act = () => PluginCatalog.Instantiate(type, PluginOrigin.CompiledIn);

        act.Should().Throw<PluginLoadException>().WithMessage($"*{expected}*");
    }

    private sealed class NotAPlugin;

    private abstract class AbstractPlugin : IPrismRagPlugin
    {
        public abstract PluginManifest Manifest { get; }

        public abstract void Register(IPluginBuilder builder);
    }

    private sealed class PluginWithParameters(string name) : IPrismRagPlugin
    {
        public PluginManifest Manifest { get; } = TestPlugins.Manifest(name, PortId.FusionStrategy);

        public void Register(IPluginBuilder builder) => builder.AddFusionStrategy<FakeFusion>();
    }

    private sealed class PluginThatThrows : IPrismRagPlugin
    {
        public PluginThatThrows() => throw new InvalidOperationException("The licence file is missing.");

        public PluginManifest Manifest => throw new NotSupportedException();

        public void Register(IPluginBuilder builder) => throw new NotSupportedException();
    }

    private sealed class PluginWithoutManifest : IPrismRagPlugin
    {
        public PluginManifest Manifest => null!;

        public void Register(IPluginBuilder builder) => throw new NotSupportedException();
    }

    private sealed class PluginWithBadManifest : IPrismRagPlugin
    {
        public PluginManifest Manifest { get; } = TestPlugins.Manifest("Bad Id", PortId.FusionStrategy);

        public void Register(IPluginBuilder builder) => throw new NotSupportedException();
    }

    private sealed class FirstTwin : IPrismRagPlugin
    {
        public PluginManifest Manifest { get; } = TestPlugins.Manifest("test.twin", PortId.FusionStrategy);

        public void Register(IPluginBuilder builder) => builder.AddFusionStrategy<FakeFusion>();
    }

    private sealed class SecondTwin : IPrismRagPlugin
    {
        public PluginManifest Manifest { get; } = TestPlugins.Manifest("test.twin", PortId.FusionStrategy);

        public void Register(IPluginBuilder builder) => builder.AddFusionStrategy<FakeFusion>();
    }
}

[Trait("Category", "Unit")]
public sealed class PluginLoadOptionsTests
{
    [Fact]
    public void FromConfiguration__reads_the_enabled_ids_the_directory_and_the_allow_list()
    {
        var hash = new string('a', 64);
        var options = PluginLoadOptions.FromConfiguration(Config.From(
            ("Prism:Rag:Plugins:Load:Enabled:0", "search.postgres"),
            ("Prism:Rag:Plugins:Load:Enabled:1", " storage.filesystem "),
            ("Prism:Rag:Plugins:Load:Enabled:2", " "),
            ("Prism:Rag:Plugins:Load:DynamicDirectory", "plugins"),
            ("Prism:Rag:Plugins:Load:AllowList:0", hash)));

        options.Enabled.Should().Equal("search.postgres", "storage.filesystem");
        options.DynamicDirectory.Should().Be("plugins");
        options.AllowList.Should().Equal(hash);
        options.Validate().IsValid.Should().BeTrue();
    }

    [Fact]
    public void FromConfiguration__nothing_configured__enables_nothing_and_leaves_dynamic_loading_off()
    {
        var options = PluginLoadOptions.FromConfiguration(Config.From(("Prism:Rag:Plugins:Load:DynamicDirectory", "  ")));

        options.Enabled.Should().BeEmpty();
        options.AllowList.Should().BeEmpty();
        options.DynamicDirectory.Should().BeNull();
        options.Validate().IsValid.Should().BeTrue();
    }

    [Fact]
    public void PluginLoadException__carries_the_plugin_and_the_setting_at_fault()
    {
        var cause = new InvalidOperationException("cause");
        var exception = new PluginLoadException("message", cause) { PluginId = "test.blob", Setting = "Prism:Rag:Plugins:BlobStore:Provider" };

        exception.Message.Should().Be("message");
        exception.InnerException.Should().BeSameAs(cause);
        exception.PluginId.Should().Be("test.blob");
        exception.Setting.Should().Be("Prism:Rag:Plugins:BlobStore:Provider");
        new PluginLoadException().PluginId.Should().BeNull();
        new PluginLoadException("message").Setting.Should().BeNull();
    }

    [Fact]
    public void Validate__a_malformed_id_a_repeated_id_and_a_malformed_hash__are_each_reported()
    {
        var options = new PluginLoadOptions();
        options.Enabled.Add("Search Postgres");
        options.Enabled.Add("storage.filesystem");
        options.Enabled.Add("storage.filesystem");
        options.AllowList.Add("abc123");
        options.AllowList.Add(new string('z', 64));

        var outcome = options.Validate();

        outcome.Issues.Should().HaveCount(4);
        outcome.Issues.Select(issue => issue.Field).Should().OnlyContain(field => field.StartsWith("Prism:Rag:Plugins:Load:", StringComparison.Ordinal));
        outcome.Issues.Select(issue => issue.Message).Should().Contain(message => message.Contains("more than once", StringComparison.Ordinal));
    }
}

[Trait("Category", "Unit")]
public sealed class DynamicPluginLoaderTests : IDisposable
{
    private const string PluginId = "fixture.dynamic";
    private const string AssemblyFile = "PrismRag.Fixtures.DynamicPlugin.dll";
    private const string DependencyFile = "PrismRag.Fixtures.DynamicDependency.dll";

    private readonly string _root = Directory.CreateTempSubdirectory("prismrag-plugins-").FullName;
    private readonly string _fixture = Path.Combine(AppContext.BaseDirectory, "fixtures", AssemblyFile);
    private readonly string _hash;

    public DynamicPluginLoaderTests()
    {
        _hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(_fixture)));
        _dependencyHash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", DependencyFile))));
    }

    // The library the plugin loads from its folder, which the allow-list must name too (WP-9.10).
    private readonly string _dependencyHash;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Load__an_assembly_on_the_allow_list__is_loaded()
    {
        Install();

        var candidate = new DynamicPluginLoader(_root, [_hash.ToUpperInvariant()]).Load(PluginId);

        candidate.Manifest.Id.Should().Be(PluginId);
        candidate.Manifest.Stability.Should().Be(PluginStability.Experimental);
        candidate.Origin.Should().Be(PluginOrigin.Dynamic);
        candidate.AssemblyName.Should().Be("PrismRag.Fixtures.DynamicPlugin");
    }

    [Fact]
    public void Load__an_assembly_whose_hash_is_not_on_the_list__is_refused_and_the_hash_is_reported()
    {
        Install();

        var act = () => new DynamicPluginLoader(_root, [new string('0', 64)]).Load(PluginId);

        var exception = act.Should().Throw<PluginLoadException>().Which;
        exception.PluginId.Should().Be(PluginId);
        exception.Setting.Should().Be("Prism:Rag:Plugins:Load:AllowList");
        exception.Message.Should().Contain(_hash).And.Contain("not on the allow-list");
    }

    [Fact]
    public void Load__with_dynamic_loading_switched_off__is_refused_and_the_setting_is_named()
    {
        Install();
        var loader = new DynamicPluginLoader(null, [_hash]);

        var act = () => loader.Load(PluginId);

        loader.IsEnabled.Should().BeFalse();
        act.Should().Throw<PluginLoadException>().Which.Setting.Should().Be("Prism:Rag:Plugins:Load:DynamicDirectory");
    }

    [Fact]
    public void Load__the_plugin_shares_the_contract_types_of_the_host()
    {
        Install();

        var candidate = new DynamicPluginLoader(_root, [_hash]).Load(PluginId);

        var pluginAssembly = candidate.Plugin.GetType().Assembly;
        AssemblyLoadContext.GetLoadContext(pluginAssembly)!.Name.Should().Be($"PrismRag.Plugin.{PluginId}", "the plugin has a load context of its own");
        AssemblyLoadContext.GetLoadContext(pluginAssembly).Should().NotBeSameAs(AssemblyLoadContext.Default);
        candidate.Plugin.Should().BeAssignableTo<IPrismRagPlugin>("the plugin implements the host's interface, not a copy of it");
        candidate.Manifest.GetType().Should().BeSameAs(typeof(PluginManifest));
        pluginAssembly.GetReferencedAssemblies().Should().Contain(name => name.Name == "PrismRag.Abstractions");
    }

    [Fact]
    public void Load__through_the_plugin_host__registers_what_the_plugin_provides()
    {
        Install("plugins");
        var services = new ServiceCollection();
        var configuration = Config.From(
            ("Prism:Rag:Plugins:Load:Enabled:0", PluginId),
            ("Prism:Rag:Plugins:Load:DynamicDirectory", "plugins"),
            ("Prism:Rag:Plugins:Load:AllowList:0", _hash),
            ("Prism:Rag:Plugins:Load:AllowList:1", _dependencyHash));

        var registry = PluginHost.Load(
            services,
            configuration,
            new FakeHostEnvironment { ContentRootPath = _root },
            PluginCatalog.Empty,
            PluginLoadOptions.FromConfiguration(configuration));

        registry.Find(PluginId)!.Origin.Should().Be(PluginOrigin.Dynamic);
        using var provider = services.BuildServiceProvider();
        var strategy = provider.GetServices<IFusionStrategy>().Should().ContainSingle().Subject;
        strategy.Id.Should().Be("fixture-empty", "the id comes from a library that lies in the folder of the plugin");
        AppDomain.CurrentDomain.GetAssemblies().Where(assembly => assembly.GetName().Name == "PrismRag.Fixtures.DynamicDependency")
            .Should().OnlyContain(assembly => AssemblyLoadContext.GetLoadContext(assembly) != AssemblyLoadContext.Default, "the host never loads a plugin's own library itself");
    }

    [Fact]
    public void Load__a_library_of_the_plugins_folder_whose_hash_is_not_on_the_list__is_refused_when_the_plugin_reaches_for_it()
    {
        Install("plugins");
        var services = new ServiceCollection();
        var configuration = Config.From(
            ("Prism:Rag:Plugins:Load:Enabled:0", PluginId),
            ("Prism:Rag:Plugins:Load:DynamicDirectory", "plugins"),
            ("Prism:Rag:Plugins:Load:AllowList:0", _hash));
        PluginHost.Load(services, configuration, new FakeHostEnvironment { ContentRootPath = _root }, PluginCatalog.Empty, PluginLoadOptions.FromConfiguration(configuration));
        using var provider = services.BuildServiceProvider();

        var reaching = () => provider.GetServices<IFusionStrategy>().Single().Id;

        var refusal = reaching.Should().Throw<Exception>().Which;
        var chain = new List<Exception>();
        for (var exception = refusal; exception is not null; exception = exception.InnerException)
        {
            chain.Add(exception);
        }

        chain.OfType<PluginLoadException>().Should().ContainSingle().Which.Message.Should().Contain(DependencyFile).And.Contain(_dependencyHash).And.Contain("allow-list");
    }

    [Fact]
    public void EnsureAllowed__names_the_file_and_its_hash__and_lets_a_listed_one_through()
    {
        var bytes = "a plugin's native library"u8.ToArray();
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));

        var refused = () => DynamicPluginLoader.EnsureAllowed(PluginId, "/plugins/fixture.dynamic/libnative.so", bytes, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { _hash });
        var allowed = () => DynamicPluginLoader.EnsureAllowed(PluginId, "/plugins/fixture.dynamic/libnative.so", bytes, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { hash.ToUpperInvariant() });

        refused.Should().Throw<PluginLoadException>().WithMessage($"*libnative.so*allow-list*{hash}*").Which.Setting.Should().Be("Prism:Rag:Plugins:Load:AllowList");
        allowed.Should().NotThrow();
    }

    [Theory]
    [InlineData("{ not json", "is not valid JSON")]
    [InlineData("[]", "must be a JSON object")]
    [InlineData("""{"id":"fixture.dynamic"}""", "must be a JSON object")]
    [InlineData("""{"id":7,"assembly":"PrismRag.Fixtures.DynamicPlugin.dll"}""", "must be a JSON object")]
    [InlineData("""{"id":"fixture.other","assembly":"PrismRag.Fixtures.DynamicPlugin.dll"}""", "is for the plugin 'fixture.other'")]
    [InlineData("""{"id":"fixture.dynamic","assembly":"../PrismRag.Fixtures.DynamicPlugin.dll"}""", "by file name alone")]
    [InlineData("""{"id":"fixture.dynamic","assembly":"Missing.dll"}""", "which is not in that folder")]
    public void Load__a_malformed_description__fails_and_says_what_is_wrong(string json, string expected)
    {
        Install(description: json);

        var act = () => new DynamicPluginLoader(_root, [_hash]).Load(PluginId);

        act.Should().Throw<PluginLoadException>().WithMessage($"*{expected}*").Which.PluginId.Should().Be(PluginId);
    }

    [Fact]
    public void Load__a_plugin_without_a_folder__fails_and_names_where_it_looked()
    {
        var act = () => new DynamicPluginLoader(_root, [_hash]).Load("fixture.absent");

        act.Should().Throw<PluginLoadException>().WithMessage("*no plugin.json*fixture.absent*");
    }

    [Fact]
    public void Load__a_file_that_is_not_an_assembly__fails_clearly()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, PluginId)).FullName;
        File.WriteAllText(Path.Combine(folder, "Fake.dll"), "this is not an assembly");
        File.WriteAllText(Path.Combine(folder, DynamicPluginLoader.ManifestFileName), """{"id":"fixture.dynamic","assembly":"Fake.dll"}""");
        var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, "Fake.dll"))));

        var act = () => new DynamicPluginLoader(_root, [hash]).Load(PluginId);

        act.Should().Throw<PluginLoadException>().WithMessage("*is not a .NET assembly*");
    }

    [Fact]
    public void Load__an_assembly_without_an_entry_point__fails_clearly()
    {
        const string Kernel = "PrismRag.SharedKernel.dll";
        var folder = Directory.CreateDirectory(Path.Combine(_root, PluginId)).FullName;
        File.Copy(Path.Combine(AppContext.BaseDirectory, Kernel), Path.Combine(folder, Kernel));
        File.WriteAllText(Path.Combine(folder, DynamicPluginLoader.ManifestFileName), $$"""{"id":"fixture.dynamic","assembly":"{{Kernel}}"}""");
        var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Path.Combine(folder, Kernel))));

        var act = () => new DynamicPluginLoader(_root, [hash]).Load(PluginId);

        act.Should().Throw<PluginLoadException>().WithMessage("*declares no plugin entry point*");
    }

    [Fact]
    public void Load__a_folder_that_holds_another_plugin__fails_and_names_both()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "fixture.other")).FullName;
        File.Copy(_fixture, Path.Combine(folder, AssemblyFile));
        File.WriteAllText(Path.Combine(folder, DynamicPluginLoader.ManifestFileName), $$"""{"id":"fixture.other","assembly":"{{AssemblyFile}}"}""");

        var act = () => new DynamicPluginLoader(_root, [_hash]).Load("fixture.other");

        act.Should().Throw<PluginLoadException>().WithMessage("*'fixture.other'*'fixture.dynamic'*must agree*");
    }

    private void Install(string? subfolder = null, string? description = null)
    {
        var folder = Directory.CreateDirectory(Path.Combine(subfolder is null ? _root : Path.Combine(_root, subfolder), PluginId)).FullName;
        File.Copy(_fixture, Path.Combine(folder, AssemblyFile));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", DependencyFile), Path.Combine(folder, DependencyFile));
        File.WriteAllText(
            Path.Combine(folder, DynamicPluginLoader.ManifestFileName),
            description ?? $$"""{"id":"{{PluginId}}","assembly":"{{AssemblyFile}}"}""");
    }
}
