using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Host.Tests;

/// <summary>A plane's readiness check (L06, section 8; L11, section 4).</summary>
public sealed class PlaneHealthCheckTests
{
    private static async Task<HealthCheckResult> CheckAsync(PlaneHealth health) =>
        await new PlaneHealthCheck(new FakeModelPlane { Health = health }).CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_component_that_answers_at_a_tested_version_is_healthy()
    {
        var result = await CheckAsync(new PlaneHealth(true, "1.0.0", true));
        result.Status.Should().Be(HealthStatus.Healthy);
        result.Data.Should().Contain("component", "prism-gateway").And.Contain("version", "1.0.0");
    }

    [Fact]
    public async Task A_component_that_does_not_answer_is_unhealthy() =>
        (await CheckAsync(new PlaneHealth(false, null, true) { Detail = "Unhealthy: prism-gateway-store" })).Should()
            .Match<HealthCheckResult>(r => r.Status == HealthStatus.Unhealthy && r.Description == "Unhealthy: prism-gateway-store" && (string)r.Data["version"] == "unknown");

    [Fact]
    public async Task An_untested_version_is_a_warning_not_a_refusal()
    {
        (await CheckAsync(new PlaneHealth(true, "2.0.0", false))).Status.Should().Be(HealthStatus.Degraded);
        (await CheckAsync(new PlaneHealth(false, null, false))).Status.Should().Be(HealthStatus.Unhealthy);
    }

    [Fact]
    public void A_role_that_loads_no_component_checks_the_planes_it_reaches_over_http_and_has_the_null_context_plane()
    {
        var builder = HostCompositionTests.Builder(
            ("Prism:Studio:Host:Roles", "design"), ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
            ("Prism:Studio:Planes:Model:Binding", "Http"), ("Prism:Studio:Planes:Model:Address", "http://gateway"),
            ("Prism:Studio:Planes:Agent:Binding", "Http"), ("Prism:Studio:Planes:Agent:Address", "http://agents"),
            ("Prism:Studio:Planes:Run:Binding", "Http"), ("Prism:Studio:Planes:Run:Address", "http://workflow"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", "Host=localhost;Database=studio"));
        builder.AddPrismStudioHost();
        using var provider = builder.Services.BuildServiceProvider();
        // T12.3: a plane bound over HTTP has its check, its breaker's state and the component's reachability, so that a part reaching a stopped
        // component is unready; the context plane, absent here, has none.
        provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations.Select(r => r.Name)
            .Where(n => n.StartsWith("prism-studio-plane-", StringComparison.Ordinal))
            .Should().BeEquivalentTo(["prism-studio-plane-model", "prism-studio-plane-agent", "prism-studio-plane-run"]);
        provider.GetRequiredService<IContextPlane>().Should().BeSameAs(NullContextPlane.Instance);
    }
}

/// <summary>A stopped component makes the roles that need it unready and leaves the others ready (T1.7): with the runtime role, a failing check of
/// Prism Gateway makes the model plane unready and only it, and the host stays live.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class PlaneHealthTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task A_stopped_gateway_makes_the_model_plane_unready_and_leaves_the_others_ready()
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        var builder = HostCompositionTests.Builder(
            ("Prism:Studio:Host:Roles", "runtime"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", app),
            ("Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport", "true"),
            ("Prism:Agents:Stores:PostgreSql:AllowInsecureTransport", "true"));
        builder.AddPrismStudioHost();
        var stopped = false;
        builder.Services.AddHealthChecks().AddCheck("prism-gateway-test", () => stopped ? HealthCheckResult.Unhealthy("stopped") : HealthCheckResult.Healthy());
        await using var host = builder.Build();
        host.MapPrismStudioHost();
        await host.StartAsync(ct);
        var client = host.GetTestClient();

        (await client.GetAsync(new Uri("/health/ready", UriKind.Relative), ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        stopped = true;
        var checks = host.Services.GetRequiredService<HealthCheckService>();
        var report = await checks.CheckHealthAsync(r => r.Name.StartsWith("prism-studio-plane-", StringComparison.Ordinal), ct);
        report.Entries[PlaneHealthCheck.NameOf("model")].Status.Should().Be(HealthStatus.Unhealthy);
        report.Entries[PlaneHealthCheck.NameOf("agent")].Status.Should().Be(HealthStatus.Healthy);
        report.Entries[PlaneHealthCheck.NameOf("run")].Status.Should().Be(HealthStatus.Healthy);
        (await client.GetAsync(new Uri("/health/ready", UriKind.Relative), ct)).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await client.GetAsync(new Uri("/health/live", UriKind.Relative), ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        stopped = false;
        (await client.GetAsync(new Uri("/health/ready", UriKind.Relative), ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        await host.StopAsync(ct);
    }
}

/// <summary>Studio works without Prism-RAG (STU-PLT-4; ADR on the optional context layer): with the context plane absent, as the target
/// <c>test-without-context</c> runs every suite, no context package is loaded into the process.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class WithoutContextTests(PostgreSqlFixture postgres)
{
    /// <summary>The three packages that reference Prism-RAG, and Prism-RAG's own assemblies.</summary>
    internal static bool IsContextAssembly(string name) =>
        name is "Prism.Studio.Planes.Context" or "Prism.Studio.Nodes.Context"
        || name.StartsWith("PrismRag", StringComparison.Ordinal) || name.StartsWith("PrismAI.RAG", StringComparison.Ordinal) || name.StartsWith("Prism.Rag", StringComparison.Ordinal);

    [Fact]
    public async Task A_running_host_without_the_context_plane_loads_nothing_of_prism_rag()
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, app) = await postgres.CreateMigratedDatabaseAsync();
        var builder = HostCompositionTests.Builder(
            ("Prism:Studio:Host:Roles", "runtime"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", app),
            ("Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport", "true"),
            ("Prism:Agents:Stores:PostgreSql:AllowInsecureTransport", "true"));
        builder.AddPrismStudioHost();
        await using var host = builder.Build();
        host.MapPrismStudioHost();
        await host.StartAsync(ct);
        var ready = await host.GetTestClient().GetAsync(new Uri("/health/ready", UriKind.Relative), ct);
        ready.StatusCode.Should().Be(HttpStatusCode.OK, await ready.Content.ReadAsStringAsync(ct));

        var context = host.Services.GetRequiredService<IContextPlane>();
        context.IsAvailable.Should().BeFalse();
        context.Should().BeSameAs(NullContextPlane.Instance);
        AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetName().Name!).Where(IsContextAssembly).Should().BeEmpty();
        if (Environment.GetEnvironmentVariable("PRISM_STUDIO_CONTEXT") == "absent")
        {
            host.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>()["Prism:Studio:Planes:Context:Enabled"].Should().NotBe("true");
        }

        await host.StopAsync(ct);
    }

    [Theory]
    [InlineData("Prism.Studio.Planes.Context", true)]
    [InlineData("Prism.Studio.Nodes.Context", true)]
    [InlineData("PrismRag.Client", true)]
    [InlineData("PrismAI.RAG.Client", true)]
    [InlineData("Prism.Studio.Planes.InProcess", false)]
    public void The_context_assemblies_are_named(string name, bool context) => IsContextAssembly(name).Should().Be(context);
}
