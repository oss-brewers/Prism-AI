using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Infrastructure.Resilience;
using PrismRag.Platform.Endpoints;

namespace PrismRag.Platform.Tests;

[Trait("Category", "Unit")]
public sealed class ProviderHealthEndpointTests
{
    [Fact]
    public void Each_instance__is_listed_with_the_state_of_its_circuit()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 27, 9, 0, 0, TimeSpan.Zero));
        using var tracker = new ProviderHealthTracker(time);
        tracker.Report("a", ProviderCircuitState.Open);
        tracker.Report("b", ProviderCircuitState.HalfOpen);
        tracker.Report("c", ProviderCircuitState.Closed);
        using var services = new ServiceCollection().AddSingleton(tracker).BuildServiceProvider();

        SystemEndpoints.GetProviders(services).OrderBy(item => item.Instance, StringComparer.Ordinal).Should().Equal(
            new ProviderHealthResponse("a", "open", time.GetUtcNow()),
            new ProviderHealthResponse("b", "half-open", time.GetUtcNow()),
            new ProviderHealthResponse("c", "closed", time.GetUtcNow()));
    }

    [Fact]
    public void A_host_without_the_model_gateway__lists_none()
    {
        using var services = new ServiceCollection().BuildServiceProvider();

        SystemEndpoints.GetProviders(services).Should().BeEmpty();
    }
}
