using System.Reflection;
using System.Runtime.Versioning;

namespace Prism.Agents.Tests;

/// <summary>WP-0.1: the build produces what the plan asks of it.</summary>
[Trait("Category", "Unit")]
public sealed class BuildSmokeTests
{
    private static readonly Assembly Core = typeof(PrismAgentsServiceCollectionExtensions).Assembly;

    [Fact]
    public void The_core_assembly_loads()
    {
        Core.GetName().Name.Should().Be("Prism.Agents");
        typeof(AgentError).Assembly.GetName().Name.Should().Be("Prism.Agents.Abstractions");
        Core.GetReferencedAssemblies().Select(a => a.Name).Should().Contain("Prism.Agents.Abstractions");
    }

    [Fact]
    public void Its_target_framework_is_net11()
    {
        // The owner's decision of 2026-12-23 (every product of the suite builds for .NET 11), logged as a deviation of WP-0.1.
        Core.GetCustomAttribute<TargetFrameworkAttribute>()!.FrameworkName.Should().Be(".NETCoreApp,Version=v11.0");
        typeof(AgentError).Assembly.GetCustomAttribute<TargetFrameworkAttribute>()!.FrameworkName.Should().Be(".NETCoreApp,Version=v11.0");
    }

    [Fact]
    public void Its_informational_version_carries_a_commit()
    {
        var version = Core.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        version.Should().MatchRegex("^1\\.0\\.0-alpha\\.1\\+[0-9a-f]{40}$", "Source Link stamps the commit the package was built from");
    }
}
