using System.Reflection;
using System.Runtime.Versioning;

namespace Prism.Studio.Abstractions.Tests;

public sealed class AssemblyTests
{
    private static Assembly Abstractions => Assembly.Load("Prism.Studio.Abstractions");

    [Fact]
    public void The_assembly_is_named_by_the_suite_contract()
    {
        // STU-PLT-7: assemblies and namespaces Prism.Studio.*, packages PrismAI.Studio.* (the package name is checked by tests/build).
        Abstractions.GetName().Name.Should().Be("Prism.Studio.Abstractions");
    }

    [Fact]
    public void The_assembly_targets_net11()
    {
        // STU-PLT-6.
        Abstractions.GetCustomAttribute<TargetFrameworkAttribute>()!.FrameworkName.Should().Be(".NETCoreApp,Version=v11.0");
    }
}
