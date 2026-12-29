using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Host.Tests;

/// <summary>T11.4: readiness by role and the health page (L11, section 4; design 09, section 2.5). A plane that is down makes the roles that need it
/// unready and leaves the others ready; the context plane never affects readiness; a version this Studio was not tested against is a warning,
/// not a refusal.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class HealthRouteTests(PostgreSqlFixture postgres)
{
    private const string Admin = "health-admin-0123456789abcdef", Viewer = "health-viewer-0123456789abcdef", Key = "health-key-0123456789abcdefgh";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Rig(WebApplication Host, FakeModelPlane Model, FakeContextPlane Context) : IAsyncDisposable
    {
        public HttpClient Client { get; } = Host.GetTestClient();

        public async Task<HttpStatusCode> ReadyAsync(string path = "")
        {
            using var response = await Client.GetAsync(new Uri("/health/ready" + path, UriKind.Relative), Ct);
            return response.StatusCode;
        }

        public async Task<(HttpStatusCode Status, JsonElement Body)> HealthAsync(string key)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/v1/workspaces/acme/system/health", UriKind.Relative));
            request.Headers.Authorization = new("Bearer", key);
            using var response = await Client.SendAsync(request, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            return (response.StatusCode, JsonElement.Parse(text));
        }

        public async ValueTask DisposeAsync()
        {
            await Host.StopAsync(Ct);
            await Host.DisposeAsync();
        }
    }

    private async Task<Rig> StartAsync()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        await using (var connection = new Npgsql.NpgsqlConnection(owner))
        {
            await connection.OpenAsync(Ct);
            await using var insert = new Npgsql.NpgsqlCommand(
                "INSERT INTO prism_studio.workspaces (id, name, state, created_by, created_at, state_changed_at) VALUES ('acme', 'acme', 'active', gen_random_uuid(), now(), now())", connection);
            await insert.ExecuteNonQueryAsync(Ct);
        }

        var builder = HostCompositionTests.Builder(
            ("Prism:Studio:Host:Roles", "design,apps"),
            ("Prism:Studio:Host:PublicAddress", "https://studio.example"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", app),
            ("Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport", "true"),
            ("Prism:Agents:Stores:PostgreSql:AllowInsecureTransport", "true"),
            ("Prism:Studio:Development:Keys:0:Key", Admin), ("Prism:Studio:Development:Keys:0:Workspace", "acme"),
            ("Prism:Studio:Development:Keys:0:Subject", "user:ada"), ("Prism:Studio:Development:Keys:0:Role", "Admin"),
            ("Prism:Studio:Development:Keys:1:Key", Viewer), ("Prism:Studio:Development:Keys:1:Workspace", "acme"),
            ("Prism:Studio:Development:Keys:1:Subject", "user:vic"), ("Prism:Studio:Development:Keys:1:Role", "Viewer"),
            ("Prism:Studio:Development:Keys:2:Key", Key), ("Prism:Studio:Development:Keys:2:Workspace", "acme"),
            ("Prism:Studio:Development:Keys:2:Kind", "Key"));
        builder.AddPrismStudioHost();
        var model = new FakeModelPlane();
        var context = new FakeContextPlane();
        builder.Services.AddSingleton<IModelPlane>(model);
        builder.Services.AddSingleton<IContextPlane>(context);
        var host = builder.Build();
        host.MapPrismStudioHost();
        await host.StartAsync(Ct);
        return new Rig(host, model, context);
    }

    [Fact]
    public async Task A_plane_that_is_down_makes_the_roles_that_need_it_unready_and_leaves_the_others_ready()
    {
        await using var rig = await StartAsync();
        (await rig.ReadyAsync()).Should().Be(HttpStatusCode.OK);
        (await rig.ReadyAsync("/design")).Should().Be(HttpStatusCode.OK);
        (await rig.ReadyAsync("/apps")).Should().Be(HttpStatusCode.OK);

        rig.Model.Health = new PlaneHealth(false, null, true) { Detail = "Unhealthy: prism-gateway-store" };
        (await rig.ReadyAsync("/design")).Should().Be(HttpStatusCode.ServiceUnavailable, "design needs the model plane");
        (await rig.ReadyAsync("/apps")).Should().Be(HttpStatusCode.OK, "apps needs only the agent and run planes");
        (await rig.ReadyAsync()).Should().Be(HttpStatusCode.ServiceUnavailable, "the host as a whole serves design");
        (await rig.ReadyAsync("/runtime")).Should().Be(HttpStatusCode.NotFound, "the host has no runtime role");
        (await rig.Client.GetAsync(new Uri("/health/live", UriKind.Relative), Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        var (status, page) = await rig.HealthAsync(Admin);
        status.Should().Be(HttpStatusCode.OK);
        page.GetProperty("status").GetString().Should().Be("unhealthy");
        var gateway = page.GetProperty("components").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "prism-gateway");
        gateway.GetProperty("reachable").GetBoolean().Should().BeFalse();
        gateway.GetProperty("detail").GetString().Should().Be("Unhealthy: prism-gateway-store");
        gateway.GetProperty("affects").EnumerateArray().Should().NotBeEmpty("a person reads what they cannot do meanwhile");
    }

    [Fact]
    public async Task The_context_plane_never_affects_readiness_and_degrades_the_page_at_worst()
    {
        await using var rig = await StartAsync();
        rig.Context.Health = new PlaneHealth(false, null, true);
        (await rig.ReadyAsync()).Should().Be(HttpStatusCode.OK);
        (await rig.ReadyAsync("/apps")).Should().Be(HttpStatusCode.OK);

        var (_, page) = await rig.HealthAsync(Viewer);
        var rag = page.GetProperty("components").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "prism-rag");
        rag.GetProperty("required").GetBoolean().Should().BeFalse();
        rag.GetProperty("status").GetString().Should().Be("degraded");
        page.GetProperty("status").GetString().Should().Be("degraded");
        page.GetProperty("checks").EnumerateArray().Select(c => c.GetProperty("name").GetString()).Should().Contain(["provisioning", "audit-outbox"]);
    }

    [Fact]
    public async Task A_version_this_studio_was_not_tested_against_is_a_warning_not_a_refusal()
    {
        await using var rig = await StartAsync();
        rig.Model.Health = new PlaneHealth(true, "9.0.0", false);
        (await rig.ReadyAsync("/design")).Should().Be(HttpStatusCode.OK);

        var (_, page) = await rig.HealthAsync(Admin);
        page.GetProperty("status").GetString().Should().Be("degraded");
        var gateway = page.GetProperty("components").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "prism-gateway");
        gateway.GetProperty("supported").GetBoolean().Should().BeFalse();
        gateway.GetProperty("detail").GetString().Should().Contain("9.0.0");
    }

    [Fact]
    public async Task The_page_is_for_members_and_lists_the_components()
    {
        await using var rig = await StartAsync();
        (await rig.HealthAsync(Key)).Status.Should().Be(HttpStatusCode.Forbidden);
        (await rig.HealthAsync(Viewer)).Status.Should().Be(HttpStatusCode.OK);

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/v1/workspaces/acme/system/components", UriKind.Relative));
        request.Headers.Authorization = new("Bearer", Viewer);
        using var response = await rig.Client.SendAsync(request, Ct);
        var items = JsonElement.Parse(await response.Content.ReadAsStringAsync(Ct)).GetProperty("items");
        items.EnumerateArray().Select(i => i.GetProperty("id").GetString()).Should().Contain(["prism-gateway", "prism-agents", "prism-workflow", "prism-rag"]);
    }
}
