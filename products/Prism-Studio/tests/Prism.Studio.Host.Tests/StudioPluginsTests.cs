using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Extensions;
using Prism.Studio.Host;
using Prism.Studio.Samples.Extension;

namespace Prism.Studio.Host.Tests;

/// <summary>T12.2: the extension packages that <c>Prism:Studio:Plugins</c> names are loaded by name or by the path of their file, each plugin in them
/// registered once; a name the host cannot load, or an assembly without a plugin, stops the host naming the key.</summary>
public sealed class StudioPluginsTests
{
    private static IConfiguration Settings(params string[] plugins) =>
        new ConfigurationBuilder().AddInMemoryCollection(plugins.Select((p, i) => new KeyValuePair<string, string?>($"Prism:Studio:Plugins:{i}", p))).Build();

    [Fact]
    public void A_package_named_by_name_or_by_path_is_loaded_once_and_registers_what_it_adds()
    {
        var plugins = StudioPlugins.Load(Settings("Prism.Studio.Samples.Extension", typeof(SamplePlugin).Assembly.Location));

        plugins.Should().ContainSingle().Which.Id.Should().Be(SamplePlugin.PackageId);
        var services = new ServiceCollection();
        StudioPlugins.Add(services, plugins);
        services.Select(d => d.ServiceType).Should().Contain([typeof(IToolSource), typeof(IGuardrailFactory), typeof(Nodes.INodeDescriptorSource)]);
        StudioPlugins.Load(Settings()).Should().BeEmpty();
    }

    [Fact]
    public void A_name_the_host_cannot_load_or_an_assembly_without_a_plugin_stops_the_host_naming_the_key()
    {
        var missing = () => StudioPlugins.Load(Settings("Prism.Studio.No.Such.Package", Path.Combine(AppContext.BaseDirectory, "missing.dll")));
        missing.Should().Throw<StudioConfigurationException>().Which.Problems.Should().HaveCount(2).And.Contain(p => p.Contains("Prism:Studio:Plugins:0", StringComparison.Ordinal));

        var empty = () => StudioPlugins.Load(Settings("Prism.Studio.Kernel"));
        empty.Should().Throw<StudioConfigurationException>().Which.Problems.Should().ContainSingle().Which.Should().Contain("no public IStudioPlugin");
    }
}
