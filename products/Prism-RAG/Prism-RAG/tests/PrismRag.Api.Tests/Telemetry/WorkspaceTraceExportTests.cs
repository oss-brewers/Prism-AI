using System.Net;
using System.Text.Json;
using PrismRag.Infrastructure.Telemetry;
using PrismRag.Platform.Contracts;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Api.Tests.Telemetry;

/// <summary>
/// The per-workspace trace export (FR-ADM-009, design document 07, section 7.3; WP-9.8) against a fake collector: only
/// the generative-AI spans of the workspace that registered the endpoint reach it, with its headers; an endpoint that
/// cannot be reached does not hold up a request; the headers are never shown; and the routes check what they are given.
/// </summary>
[Trait("Category", "Component")]
[Collection(TelemetryDatabaseCollection.Name)]
public sealed class WorkspaceTraceExportTests(PostgresFixture server) : IAsyncLifetime
{
    private const string HeaderName = "X-Collector-Key";
    private const string HeaderValue = "collector-header-value-4417";

    private TelemetryHost _host = null!;
    private FakeCollector _collector = null!;

    public async ValueTask InitializeAsync()
    {
        _collector = await FakeCollector.StartAsync();
        _host = await TelemetryHost.StartAsync(server, new Dictionary<string, string?>
        {
            // The collector runs on this machine, which the guard refuses unless the deployment allows private networks.
            ["Prism:Rag:Http:Outbound:AllowPrivateNetworks"] = "true",
            ["Prism:Rag:Telemetry:TraceExport:ExportInterval"] = "00:00:00.200",
            ["Prism:Rag:Telemetry:TraceExport:Timeout"] = "00:00:02",
        });
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        await _collector.DisposeAsync();
    }

    [Fact]
    public async Task Only_the_workspaces_model_spans__are_forwarded_with_its_headers()
    {
        var other = await _host.TeamAsync("Other team");
        using var owner = await _host.OwnerAsync();
        using var elsewhere = await _host.OwnerAsync(other);
        (await SetAsync(owner, _host.Team, new { endpoint = _collector.Address.ToString(), headers = new Dictionary<string, string> { [HeaderName] = HeaderValue } })).Status.Should().Be(HttpStatusCode.OK);

        var (ours, _, ourTrace) = await TelemetryHost.PlaygroundAsync(owner, "Say hello.");
        var (theirs, _, theirTrace) = await TelemetryHost.PlaygroundAsync(elsewhere, "Say goodbye.");
        ours.Should().Be(HttpStatusCode.OK);
        theirs.Should().Be(HttpStatusCode.OK);

        await Eventually.BecomesTrueAsync(() => _collector.Spans.Any(span => span.TraceId == ourTrace.ToHexString()), "the workspace's chat span at its collector", TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        // The other workspace's span has had the time to come, were it forwarded.
        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        var spans = _collector.Spans;
        spans.Should().Contain(span => span.TraceId == ourTrace.ToHexString() && span.Attributes.GetValueOrDefault(TelemetryAttributes.GenAiOperation) == "chat");
        spans.Should().NotContain(span => span.TraceId == theirTrace.ToHexString());
        spans.Should().OnlyContain(span => span.Attributes.GetValueOrDefault(TelemetryAttributes.Workspace) == _host.Team, "only the workspace's spans are forwarded");
        spans.Should().OnlyContain(span => span.Attributes.ContainsKey(TelemetryAttributes.GenAiOperation), "only generative-AI spans are forwarded");
        spans.Should().OnlyContain(span => span.Resource.GetValueOrDefault(TelemetryAttributes.Workspace) == _host.Team);
        _collector.Requests.Should().OnlyContain(request => request.Headers.GetValueOrDefault(HeaderName) == HeaderValue);

        // Removed, the endpoint receives nothing more.
        (await TelemetryHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/workspaces/{_host.Team}/trace-export")).Status.Should().Be(HttpStatusCode.NoContent);
        var received = _collector.Spans.Count;
        var (again, _, afterTrace) = await TelemetryHost.PlaygroundAsync(owner, "Say hello again.");
        again.Should().Be(HttpStatusCode.OK);
        await Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        _collector.Spans.Should().NotContain(span => span.TraceId == afterTrace.ToHexString());
        _collector.Spans.Count.Should().Be(received);
    }

    [Fact]
    public async Task An_endpoint_that_cannot_be_reached__does_not_affect_requests()
    {
        var team = await _host.TeamAsync("Unreachable team");
        using var owner = await _host.OwnerAsync(team);
        var unreachable = $"http://127.0.0.1:{FakeCollector.FreePort()}/";
        (await SetAsync(owner, team, new { endpoint = unreachable })).Status.Should().Be(HttpStatusCode.OK);

        var started = TimeProvider.System.GetTimestamp();
        for (var index = 0; index < 3; index++)
        {
            (await TelemetryHost.PlaygroundAsync(owner, $"Prompt {index}.")).Status.Should().Be(HttpStatusCode.OK);
        }

        TimeProvider.System.GetElapsedTime(started).Should().BeLessThan(TimeSpan.FromSeconds(10), "a model call never waits on the workspace's endpoint");

        var (status, body) = await TelemetryHost.SendAsync(owner, HttpMethod.Post, $"api/v1/workspaces/{team}/trace-export/test");
        status.Should().Be(HttpStatusCode.OK, body);
        var probe = JsonSerializer.Deserialize<TraceExportTestResponse>(body, JsonSerializerOptions.Web)!;
        probe.Reachable.Should().BeFalse();
        probe.Error.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task The_headers__are_masked_kept_and_never_logged()
    {
        var team = await _host.TeamAsync("Masked team");
        using var owner = await _host.OwnerAsync(team);
        var (set, setBody) = await SetAsync(owner, team, new { endpoint = _collector.Address.ToString(), headers = new Dictionary<string, string> { [HeaderName] = HeaderValue } });
        set.Should().Be(HttpStatusCode.OK, setBody);
        setBody.Should().NotContain(HeaderValue);

        var (status, body) = await TelemetryHost.SendAsync(owner, HttpMethod.Get, $"api/v1/workspaces/{team}/trace-export");
        status.Should().Be(HttpStatusCode.OK, body);
        body.Should().NotContain(HeaderValue);
        var shown = JsonSerializer.Deserialize<TraceExportResponse>(body, JsonSerializerOptions.Web)!;
        shown.Headers.Should().ContainKey(HeaderName).WhoseValue.Should().Be(TraceExportHeaders.Mask);
        shown.TracesEndpoint.Should().Be(new Uri(_collector.Address, "v1/traces").ToString());

        // The masked value given back keeps the stored one, which the test of the endpoint sends.
        (await SetAsync(owner, team, new { endpoint = _collector.Address.ToString(), headers = new Dictionary<string, string> { [HeaderName] = TraceExportHeaders.Mask } })).Status.Should().Be(HttpStatusCode.OK);
        var (tested, probeBody) = await TelemetryHost.SendAsync(owner, HttpMethod.Post, $"api/v1/workspaces/{team}/trace-export/test");
        tested.Should().Be(HttpStatusCode.OK, probeBody);
        JsonSerializer.Deserialize<TraceExportTestResponse>(probeBody, JsonSerializerOptions.Web)!.Reachable.Should().BeTrue();
        _collector.Requests.Should().Contain(request => request.Spans.Count == 0 && request.Headers.GetValueOrDefault(HeaderName) == HeaderValue);

        _host.Capture.Logs.Should().NotContain(log => log.Text.Contains(HeaderValue, StringComparison.Ordinal));
        _host.Capture.Spans.Should().NotContain(span => TelemetryCapture.TextOf(span).Contains(HeaderValue, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_routes__refuse_what_they_cannot_use()
    {
        var team = await _host.TeamAsync("Checked team");
        using var owner = await _host.OwnerAsync(team);
        (await TelemetryHost.SendAsync(owner, HttpMethod.Get, $"api/v1/workspaces/{team}/trace-export")).Body.Should().Contain(TraceExportErrorCodes.NotFound);
        (await TelemetryHost.SendAsync(owner, HttpMethod.Post, $"api/v1/workspaces/{team}/trace-export/test")).Body.Should().Contain(TraceExportErrorCodes.NotFound);

        foreach (var invalid in new object[]
        {
            new { endpoint = "ftp://collector.example.com/" },
            new { endpoint = "https://user:pass@collector.example.com/" },
            new { endpoint = "https://collector.example.com/", headers = new Dictionary<string, string> { ["Content-Type"] = "text/plain" } },
            new { endpoint = "https://collector.example.com/", headers = new Dictionary<string, string> { ["X-Key"] = "one\r\nInjected: two" } },
        })
        {
            var (status, body) = await SetAsync(owner, team, invalid);
            status.Should().Be(HttpStatusCode.BadRequest, body);
            body.Should().Contain(TraceExportErrorCodes.Invalid);
        }

        // The path must name the workspace the request acts in.
        var (mismatch, mismatchBody) = await SetAsync(owner, _host.Team, new { endpoint = "https://collector.example.com/" });
        mismatch.Should().Be(HttpStatusCode.BadRequest, mismatchBody);
        mismatchBody.Should().Contain(TraceExportErrorCodes.WorkspaceMismatch);
    }

    private static Task<(HttpStatusCode Status, string Body)> SetAsync(PrismRag.Client.PrismRagClient client, string team, object body) =>
        TelemetryHost.SendAsync(client, HttpMethod.Put, $"api/v1/workspaces/{team}/trace-export", body);
}
