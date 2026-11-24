namespace PrismRag.FrameworkProbe;

/// <summary>
/// The probes are checked by the compiler, not by running them. This test only makes sure that none of them
/// was emptied by accident, and reports how much of the framework surface is pinned down.
/// </summary>
public class ProbeTests
{
    public static TheoryData<string, int> Probes => new()
    {
        { nameof(AgentAbstractionsProbe), AgentAbstractionsProbe.Members.Count },
        { nameof(AgentsProbe), AgentsProbe.Members.Count + AgentsProbe.Types.Count },
        { nameof(WorkflowsProbe), WorkflowsProbe.Members.Count + WorkflowsProbe.Types.Count },
        { nameof(HarnessProbe), HarnessProbe.Members.Count + HarnessProbe.Types.Count },
        { nameof(ExtensionsAIProbe), ExtensionsAIProbe.Members.Count + ExtensionsAIProbe.Types.Count },
        { nameof(McpProbe), McpProbe.Members.Count + McpProbe.Types.Count },
    };

    [Theory]
    [MemberData(nameof(Probes))]
    public void Probe__references_framework_members(string probe, int references)
    {
        references.Should().BePositive($"{probe} must reference the members the design depends on");
    }
}
