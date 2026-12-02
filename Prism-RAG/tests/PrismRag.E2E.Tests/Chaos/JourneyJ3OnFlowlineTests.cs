namespace PrismRag.E2E.Tests.Chaos;

/// <summary>
/// Journey J3 through the API with the Flowline workflow host selected (WP-6.17). The host is WP-6.18's, which waits
/// for the fit probe of WP-3.14; until it is built the journey runs on the built-in host only, in
/// <c>JourneyJ3Tests</c> and <see cref="DurableRunChaosTests"/>.
/// </summary>
[Trait("Category", "E2E")]
public sealed class JourneyJ3OnFlowlineTests
{
    private const string Reason = "The Flowline workflow host (WP-6.18) is not built: it waits for the fit probe of WP-3.14, which waits for Flowline on .NET 10 and the pinned Agent Framework version.";

    [Fact(Skip = Reason)]
    public void Journey_J3__runs_on_the_Flowline_host()
    {
    }
}
