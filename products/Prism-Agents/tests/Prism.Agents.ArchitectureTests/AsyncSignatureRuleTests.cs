namespace Prism.Agents.ArchitectureTests;

/// <summary>WP-0.4: every public asynchronous method ends with a CancellationToken, none returns void, every one is named …Async
/// (design 01, section 3, rule 8; PLT-7).</summary>
[Trait("Category", "Unit")]
public sealed class AsyncSignatureRuleTests
{
    [Fact]
    public void Every_public_asynchronous_method_ends_with_a_cancellation_token_and_is_named_Async()
    {
        Rules.AsyncSignatures(PublicSurface.Types(SolutionModel.Assemblies)).Should().BeEmpty();
    }
}
