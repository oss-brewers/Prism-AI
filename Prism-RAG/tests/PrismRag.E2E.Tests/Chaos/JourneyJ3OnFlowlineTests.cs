namespace PrismRag.E2E.Tests.Chaos;

/// <summary>
/// Journey J3 through the API with the Flowline workflow host selected (WP-6.17). The host is WP-6.18's, built on
/// Flowline 1.1.0 and passing <c>TCK-WORKFLOWHOST</c> in <c>PrismRag.Plugins.WorkflowHost.Flowline.Tests</c>; until
/// 1.1.0 is published and that work package's branch merges, the journey runs on the built-in host only, in
/// <see cref="DurableRunChaosTests"/>.
/// </summary>
[Trait("Category", "E2E")]
public sealed class JourneyJ3OnFlowlineTests
{
    private const string Reason = "The Flowline workflow host (WP-6.18) is built on Flowline 1.1.0, which is restored from a local folder feed until it is published on nuget.org; the journey on it is written when that work package's branch merges.";

    [Fact(Skip = Reason)]
    public void Journey_J3__runs_on_the_Flowline_host()
    {
    }
}
