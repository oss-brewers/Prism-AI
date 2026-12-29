using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Prism.Studio.Host;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Planes.Context.Tests;

/// <summary>The loss of Prism-RAG touches nothing else (T10.1; STU-REL-4): with it stopped, the binding's circuit opens after five failures and refuses at
/// once until it is time to try again, and a host with the context plane stays ready, its other planes untouched.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ContextDownTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task With_prism_rag_stopped_the_circuit_opens_and_closes_when_it_is_back()
    {
        await using var rig = await ContextRig.CreateAsync(postgres, o => o.BreakerOpenFor = TimeSpan.FromMilliseconds(300));
        rig.Rag.Stopped = true;
        for (var i = 0; i < 5; i++)
        {
            var failing = async () => await rig.Plane.GetCatalogueAsync(ContextRig.Ana, ContextRig.Remote, Ct);
            (await failing.Should().ThrowAsync<PlaneException>()).Which.Error.Should().Match<Error>(e => e.Code == StudioErrors.ContextUnavailable && e.Retryable);
        }

        rig.Rag.Hits.Should().Be(15, "each read is tried three times");
        var refused = async () => await rig.Plane.GetCatalogueAsync(ContextRig.Ana, ContextRig.Remote, Ct);
        (await refused.Should().ThrowAsync<PlaneException>()).Which.Error.Message.Should().Contain("circuit is open");
        rig.Rag.Hits.Should().Be(15, "an open circuit refuses without a call");
        (await rig.Plane.CheckAsync(Ct)).Reachable.Should().BeTrue("the plane's own health never fails");

        // Each binding has a circuit of its own: the in-process one, never called, is closed.
        rig.Transport.Breaker(ContextRig.Acme, ContextRig.Remote).IsOpen.Should().BeTrue();
        rig.Transport.Breaker(ContextRig.Acme, ContextRig.Local).IsOpen.Should().BeFalse();

        rig.Rag.Stopped = false;
        await Task.Delay(TimeSpan.FromMilliseconds(400), Ct);
        (await rig.Plane.GetCatalogueAsync(ContextRig.Ana, ContextRig.Remote, Ct)).Parsers.Should().NotBeEmpty("a try after the circuit's time closes it");
    }

    [Fact]
    public void The_breaker_opens_at_the_threshold_and_tries_once_when_its_time_is_up()
    {
        var time = new FakeTimeProvider();
        var breaker = new ContextBreaker(3, TimeSpan.FromSeconds(15), time);
        breaker.Failed();
        breaker.Failed();
        breaker.TryEnter().Should().BeTrue();
        breaker.Failed();
        breaker.IsOpen.Should().BeTrue();
        breaker.TryEnter().Should().BeFalse();
        time.Advance(TimeSpan.FromSeconds(16));
        breaker.TryEnter().Should().BeTrue("half open: one call tries");
        breaker.TryEnter().Should().BeFalse("and only one");
        breaker.Failed();
        breaker.TryEnter().Should().BeFalse("a failed try opens it again at once");
        time.Advance(TimeSpan.FromSeconds(16));
        breaker.TryEnter().Should().BeTrue();
        breaker.Succeeded();
        breaker.IsOpen.Should().BeFalse();
        breaker.TryEnter().Should().BeTrue();
    }

    [Fact]
    public async Task A_host_with_the_context_plane_stays_ready_with_prism_rag_stopped()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        await using var rag = await RecordedRagHost.StartAsync();
        rag.Stopped = true;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        foreach (var (key, value) in new (string, string)[]
                 {
                     ("Prism:Studio:Host:Roles", "runtime"), ("Prism:Studio:Stores:PostgreSql:ConnectionString", app),
                     ("Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport", "true"), ("Prism:Agents:Stores:PostgreSql:AllowInsecureTransport", "true"),
                     ("Prism:Studio:Planes:Context:Enabled", "true"), ("Prism:Studio:Planes:Context:AllowedEndpoints:0", rag.Address.ToString()),
                     ("Prism:Studio:Planes:Context:RetryDelay", "00:00:00.010"),
                 })
        {
            builder.Configuration[key] = value;
        }

        builder.AddPrismStudioHost();
        await using var host = builder.Build();
        host.MapPrismStudioHost();
        await host.StartAsync(Ct);

        host.Services.GetRequiredService<IContextPlane>().Should().BeOfType<ContextPlane>();
        AppDomain.CurrentDomain.GetAssemblies().Should().Contain(a => a.GetName().Name == "Prism.Studio.Planes.Context");
        await using (var connection = new NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand("INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES ('acme', 'acme', 'active', gen_random_uuid(), now(), now())", connection);
            await command.ExecuteNonQueryAsync(Ct);
        }

        await host.Services.GetRequiredService<PostgreSqlContextBindings>()
            .AddAsync(ContextRig.Acme, new ContextBinding("main", "Main", ContextBindingMode.Http) { Endpoint = rag.Address }, "user:ada", Ct);
        var plane = host.Services.GetRequiredService<IContextPlane>();
        for (var i = 0; i < 6; i++)
        {
            var call = async () => await plane.GetCatalogueAsync(ContextRig.Ana, "main", Ct);
            await call.Should().ThrowAsync<PlaneException>();
        }

        host.Services.GetRequiredService<ContextTransport>().Breaker(ContextRig.Acme, "main").IsOpen.Should().BeTrue();
        var client = host.GetTestClient();
        var ready = await client.GetAsync(new Uri("/health/ready", UriKind.Relative), Ct);
        ready.StatusCode.Should().Be(HttpStatusCode.OK, await ready.Content.ReadAsStringAsync(Ct));
        (await client.GetAsync(new Uri("/health/ready/runtime", UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        var report = await host.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(Ct);
        report.Entries.Keys.Should().NotContain(k => k.Contains("context", StringComparison.OrdinalIgnoreCase), "the context plane is never a readiness check");
        report.Entries.Where(e => e.Key.StartsWith("prism-studio-plane-", StringComparison.Ordinal)).Should().OnlyContain(e => e.Value.Status == HealthStatus.Healthy);
        await host.StopAsync(Ct);
    }
}
