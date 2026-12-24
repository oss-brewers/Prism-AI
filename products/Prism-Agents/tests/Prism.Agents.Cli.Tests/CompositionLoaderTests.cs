using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Prism.Agents.Cli.Tests;

/// <summary>WP-8.5: the tool finds a host's composition in the host's built assembly, the one public type that implements
/// <see cref="IPrismAgentsComposition"/>, loaded beside the tool's own Prism-Agents, so that the types agree.</summary>
[Trait("Category", "Component")]
public sealed class CompositionLoaderTests
{
    private static string ThisAssembly => typeof(CompositionLoaderTests).Assembly.Location;

    [Fact]
    public void A_named_composition_of_a_loaded_assembly_is_created()
    {
        var composition = new AssemblyCompositionLoader().Load(ThisAssembly, nameof(FirstHostComposition));
        composition.Should().BeOfType<FirstHostComposition>();
        new AssemblyCompositionLoader().Load(ThisAssembly, typeof(SecondHostComposition).FullName).Should().BeOfType<SecondHostComposition>();
    }

    [Fact]
    public void An_assembly_with_several_compositions_none_or_no_file_is_a_usage_error()
    {
        var loader = new AssemblyCompositionLoader();
        ((Action)(() => loader.Load(ThisAssembly, null))).Should().Throw<CliUsageException>().WithMessage("*2 compositions*--host-type*");
        ((Action)(() => loader.Load(ThisAssembly, "Nope"))).Should().Throw<CliUsageException>().WithMessage("*no public composition named 'Nope'*");
        ((Action)(() => loader.Load(typeof(Stores.PostgreSql.PostgreSqlStores).Assembly.Location, null))).Should().Throw<CliUsageException>()
            .WithMessage("*has no public type that implements IPrismAgentsComposition*");
        ((Action)(() => loader.Load(Path.Combine(Path.GetTempPath(), "no-such-host.dll"), null))).Should().Throw<CliUsageException>().WithMessage("*does not exist*");
    }

    [Fact]
    public void A_host_assembly_not_yet_loaded_is_loaded_with_the_tools_own_Prism_Agents()
    {
        var folder = Directory.CreateTempSubdirectory("prism-agents-host-").FullName;
        try
        {
            var name = Path.GetFileNameWithoutExtension(ThisAssembly);
            var copy = Path.Combine(folder, name + ".dll");
            File.Copy(ThisAssembly, copy);
            File.Copy(Path.ChangeExtension(ThisAssembly, ".deps.json"), Path.Combine(folder, name + ".deps.json"));

            var composition = new AssemblyCompositionLoader().Load(copy, nameof(FirstHostComposition));

            composition.GetType().Should().NotBe<FirstHostComposition>("the copy is a host's assembly of its own");
            composition.GetType().Assembly.Location.Should().Be(copy);
            var services = new ServiceCollection();
            composition.Compose(services.AddPrismAgents(), new ConfigurationBuilder().Build());
            services.Should().Contain(d => d.ServiceType.FullName == typeof(HostMarker).FullName && d.ServiceType != typeof(HostMarker), "the host's composition registers its own types beside the tool's");
        }
        finally
        {
            try
            {
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException)
            {
                // The loaded copy stays locked on Windows until the process ends.
            }
        }
    }
}

/// <summary>WP-9.7, found by running <c>prism-agents eval</c> on the reference host: a host has logging, and a service of its composition may ask
/// for a logger (Prism Gateway's start-up check does), so the container the tool composes has logging too.</summary>
[Trait("Category", "Component")]
public sealed class ComposedServicesTests
{
    [Fact]
    public async Task A_service_of_the_host_s_composition_that_asks_for_a_logger_is_resolved()
    {
        var host = new CliHost(TextWriter.Null, TextWriter.Null, new Dictionary<string, string?>(), new FakeTimeProvider(), Substitute.For<ICliDatabase>())
        {
            Loader = new OneComposition(new NeedsLoggerComposition()),
        };
        var arguments = CliArguments.Parse(SandboxProbeCommand.Command, ["--host", "host.dll", "--no-environment-variables"]);

        await using var composed = ComposedServices.Create(host, arguments, "the test's composition");

        composed.Services.GetRequiredService<NeedsLogger>().Logger.Should().NotBeNull();
    }

    private sealed class OneComposition(IPrismAgentsComposition composition) : ICompositionLoader
    {
        public IPrismAgentsComposition Load(string path, string? typeName) => composition;
    }

    private sealed class NeedsLoggerComposition : IPrismAgentsComposition
    {
        public void Compose(PrismAgentsBuilder agents, IConfiguration configuration) => agents.Services.AddSingleton<NeedsLogger>();
    }
}

/// <summary>A service that asks for a logger, as Prism Gateway's start-up check does.</summary>
public sealed class NeedsLogger(ILogger<NeedsLogger> logger)
{
    public ILogger Logger { get; } = logger;
}

/// <summary>What the compositions of the tests register.</summary>
public sealed record HostMarker(string Name);

/// <summary>A host's composition, found by the loader.</summary>
public sealed class FirstHostComposition : IPrismAgentsComposition
{
    public void Compose(PrismAgentsBuilder agents, IConfiguration configuration) => agents.Services.AddSingleton(new HostMarker("first"));
}

/// <summary>Another, so that the loader must be told which.</summary>
public sealed class SecondHostComposition : IPrismAgentsComposition
{
    public void Compose(PrismAgentsBuilder agents, IConfiguration configuration) => agents.Services.AddSingleton(new HostMarker("second"));
}
