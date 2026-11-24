using System.Reflection;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;

namespace PrismRag.FrameworkProbe;

/// <summary>
/// Confirms that the Agent Framework assemblies resolve at the version pinned in Directory.Packages.props.
/// </summary>
public class PinnedFrameworkVersionTests
{
    public static TheoryData<Type> FrameworkTypes => [typeof(AIAgent), typeof(ChatClientAgent), typeof(WorkflowBuilder)];

    [Theory]
    [MemberData(nameof(FrameworkTypes))]
    public void Framework_assembly__resolved_by_restore__has_the_pinned_version(Type frameworkType)
    {
        var pinned = typeof(PinnedFrameworkVersionTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "AgentFrameworkVersion")
            .Value;

        var resolved = frameworkType.Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        pinned.Should().NotBeNullOrEmpty();
        resolved.Should().StartWith(pinned);
    }
}
