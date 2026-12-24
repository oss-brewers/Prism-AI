namespace Prism.Agents.ArchitectureTests;

/// <summary>WP-0.4: models are IChatClient, tools AIFunction, agents AIAgent; no public type stands in for one, and no public signature uses a
/// provider's type (design 01, section 3, rule 6; PLT-2, MDL-1, STO-1).</summary>
[Trait("Category", "Unit")]
public sealed class FrameworkAbstractionRuleTests
{
    [Fact]
    public void No_public_signature_uses_a_provider_s_type_and_no_public_type_duplicates_a_framework_abstraction()
    {
        Rules.FrameworkAbstractionsOnly(PublicSurface.Types(SolutionModel.Assemblies)).Should().BeEmpty();
    }

    [Fact]
    public void History_reaches_a_step_only_through_the_framework_s_history_provider()
    {
        // WP-5.1 (design 07, section 2): no source file seeds a framework session with an in-memory history or makes the framework's in-memory
        // history provider, and the runtime's one history provider is StoredChatHistoryProvider, over the session store.
        string[] patterns = ["SetInMemoryChatHistory", "new InMemoryChatHistoryProvider", "ConversationId = \""];
        SolutionModel.SourceProjects.SelectMany(SolutionModel.SourceFiles)
            .SelectMany(f => patterns.Where(p => File.ReadAllText(f).Contains(p, StringComparison.Ordinal)).Select(p => $"{f} uses {p}"))
            .Should().BeEmpty("the session store is the only place history is kept");
        var core = SolutionModel.Assemblies.Single(a => a.GetName().Name == "Prism.Agents");
        core.GetTypes().Where(t => t.IsSubclassOf(typeof(Microsoft.Agents.AI.ChatHistoryProvider))).Select(t => t.FullName)
            .Should().Equal("Prism.Agents.Sessions.StoredChatHistoryProvider");
    }

    [Fact]
    public void Tools_are_the_framework_s_AIFunction()
    {
        typeof(Testing.FakeTool).IsSubclassOf(typeof(Microsoft.Extensions.AI.AIFunction)).Should().BeTrue("a tool of the testing package is an AIFunction, not a type of its own");
    }
}
