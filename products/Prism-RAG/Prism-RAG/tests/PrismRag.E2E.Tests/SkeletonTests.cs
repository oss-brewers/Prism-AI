using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;

namespace PrismRag.E2E.Tests;

/// <summary>Starts the whole application model once for the tests of this class: PostgreSQL, the API host and the worker.</summary>
public sealed class SkeletonFixture : IAsyncLifetime
{
    private static readonly TimeSpan _startTimeout = TimeSpan.FromMinutes(5);

    private DistributedApplication? _application;

    public DistributedApplication Application => _application ?? throw new InvalidOperationException("The application model was not started.");

    public async ValueTask InitializeAsync()
    {
        // The development server of the web client is left out: these tests are about the back end.
        var builder = await DistributedApplicationTestingBuilder.CreateAsync(typeof(AppHostAssembly), ["--PrismRag:AppHost:Web=false"]);
        _application = await builder.BuildAsync();
        await _application.StartAsync().WaitAsync(_startTimeout);

        await _application.ResourceNotifications.WaitForResourceHealthyAsync("api").WaitAsync(_startTimeout);
        await _application.ResourceNotifications.WaitForResourceHealthyAsync("worker").WaitAsync(_startTimeout);
    }

    public async ValueTask DisposeAsync()
    {
        if (_application is not null)
        {
            await _application.DisposeAsync();
        }
    }
}

[Trait("Category", "E2E")]
[Trait("Smoke", "true")]
public sealed class SkeletonTests(SkeletonFixture fixture) : IClassFixture<SkeletonFixture>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migrator__runs_to_completion_before_the_hosts_start()
    {
        // The hosts wait for the migrator to finish, and refuse a schema they cannot run against; that they are
        // healthy is the indirect proof. This is the direct one: it finished, and it succeeded.
        var finished = await fixture.Application.ResourceNotifications.WaitForResourceAsync(
            "migrator",
            resourceEvent => resourceEvent.Snapshot.State?.Text == KnownResourceStates.Finished,
            Cancellation);

        finished.Snapshot.ExitCode.Should().Be(0);
    }
    [Fact]
    public async Task Api__is_live_and_ready()
    {
        using var client = fixture.Application.CreateHttpClient("api");

        var live = await client.GetAsync(new Uri("/health/live", UriKind.Relative), Cancellation);
        var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), Cancellation);

        live.StatusCode.Should().Be(HttpStatusCode.OK);
        ready.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Worker__is_live_and_ready_and_serves_no_api()
    {
        using var client = fixture.Application.CreateHttpClient("worker");

        var live = await client.GetAsync(new Uri("/health/live", UriKind.Relative), Cancellation);
        var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), Cancellation);
        var api = await client.GetAsync(new Uri("/api/v1/system/info", UriKind.Relative), Cancellation);

        live.StatusCode.Should().Be(HttpStatusCode.OK);
        ready.StatusCode.Should().Be(HttpStatusCode.OK);
        api.StatusCode.Should().Be(HttpStatusCode.NotFound, "the worker serves no public HTTP");
    }

    [Fact]
    public async Task SystemInfo__returns_the_version_the_roles_and_the_in_memory_plugin()
    {
        using var client = fixture.Application.CreateHttpClient("api");

        var info = await client.GetFromJsonAsync<JsonElement>(new Uri("/api/v1/system/info", UriKind.Relative), Cancellation);

        info.GetProperty("product").GetString().Should().Be("Prism-RAG");
        info.GetProperty("version").GetString().Should().MatchRegex(@"^\d+\.\d+\.\d+");
        info.GetProperty("roles").EnumerateArray().Select(role => role.GetString()).Should().Contain("api");
        info.GetProperty("plugins").EnumerateArray().Select(plugin => plugin.GetProperty("id").GetString()).Should().Contain("testing.memory");
    }

    [Fact]
    public async Task Problem__a_path_that_does_not_exist__is_a_problem_document_with_a_trace_id()
    {
        using var client = fixture.Application.CreateHttpClient("api");

        var response = await client.GetAsync(new Uri("/api/v1/nothing-here", UriKind.Relative), Cancellation);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        problem.GetProperty("traceId").GetString().Should().MatchRegex("^[0-9a-f]{32}$");
    }

    [Fact]
    public async Task Telemetry__the_api_host_exports_it_under_the_name_of_its_resource()
    {
        using var client = fixture.Application.CreateHttpClient("api");

        var info = await client.GetFromJsonAsync<JsonElement>(new Uri("/api/v1/system/info", UriKind.Relative), Cancellation);

        var telemetry = info.GetProperty("telemetry");
        telemetry.GetProperty("exporting").GetBoolean().Should().BeTrue("the application model gives every host the endpoint of the dashboard");
        telemetry.GetProperty("serviceName").GetString().Should().Be("api", "traces appear in the dashboard under the name of the resource");
    }
}
