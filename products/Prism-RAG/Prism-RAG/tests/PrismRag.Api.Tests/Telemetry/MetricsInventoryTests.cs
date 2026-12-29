using System.Net;
using PrismRag.Infrastructure.Telemetry;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Api.Tests.Telemetry;

/// <summary>
/// The metrics inventory (NFR-OBS-004; WP-9.8): the end-to-end path of the product (an upload ingested by the real
/// pipeline, retrievals with and without hits, whose keyword analysis calls a chat model through the gateway, a request that fails) makes every
/// instrument of the catalogue measure something, but those the catalogue marks as conditional, which only a
/// condition the path does not create measures.
/// </summary>
[Trait("Category", "Integration")]
[Collection(TelemetryDatabaseCollection.Name)]
public sealed class MetricsInventoryTests(PostgresFixture server) : IAsyncLifetime
{
    private MetricCapture _metrics = null!;
    private TelemetryHost _host = null!;

    public async ValueTask InitializeAsync()
    {
        _metrics = new MetricCapture(TelemetryCatalog.Meters);
        _host = await TelemetryHost.StartAsync(server);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _metrics.Dispose();
    }

    [Fact]
    public async Task Every_metric_of_the_catalogue__is_emitted_by_the_end_to_end_path()
    {
        using var owner = await _host.OwnerAsync();
        await _host.UploadAsync(owner, "forms.txt", "Form RX-4471 must be filed by the end of March. Late filings are charged a fee.");
        (await _host.SettledAsync(owner)).Should().OnlyContain(status => status == "succeeded");

        // The same question twice: the second finds its vector in the cache.
        await _host.AskAsync(owner, "When must form RX-4471 be filed?");
        await _host.AskAsync(owner, "When must form RX-4471 be filed?");

        // A retrieval that keeps nothing.
        var (status, body) = await TelemetryHost.SendAsync(owner, HttpMethod.Post, "api/v1/retrieval", new { question = "zebra quantum marmalade", datasets = new[] { _host.Dataset }, settings = new { similarityThreshold = 1.0 } });
        status.Should().Be(HttpStatusCode.OK, body);

        // A request that fails.
        (await TelemetryHost.SendAsync(owner, HttpMethod.Get, "api/v1/datasets/not-a-dataset")).Status.Should().NotBe(HttpStatusCode.OK);

        var expected = TelemetryCatalog.Instruments.Where(instrument => !instrument.Conditional).ToList();
        // The spans and metrics of a run come a moment after its document settles; the missing ones are named on failure.
        for (var attempt = 0; attempt < 60 && !expected.All(instrument => _metrics.Measured(instrument.Meter, instrument.Name)); attempt++)
        {
            _metrics.Observe();
            await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);
        }

        expected.Where(instrument => !_metrics.Measured(instrument.Meter, instrument.Name)).Select(instrument => $"{instrument.Meter}/{instrument.Name}").Should().BeEmpty();
    }

    [Fact]
    public void The_catalogue__names_each_instrument_once_under_a_product_or_platform_meter()
    {
        TelemetryCatalog.Instruments.Select(instrument => (instrument.Meter, instrument.Name)).Should().OnlyHaveUniqueItems();
        TelemetryCatalog.Meters.Should().OnlyContain(meter => meter.StartsWith("Prism.Rag.", StringComparison.Ordinal) || meter == TelemetryCatalog.GatewayMeter || meter.StartsWith("Microsoft.", StringComparison.Ordinal));
        TelemetryCatalog.Instruments.Where(instrument => instrument.Conditional).Select(instrument => instrument.Name)
            .Should().BeEquivalentTo(["prism.gateway.model.errors", "prism.gateway.usage.dropped", "prism.rag.secrets.reveals", "prism.rag.retrieval.corrections", "prism.rag.retrieval.grades", "prism.rag.answers.unsupported"]);
    }
}
