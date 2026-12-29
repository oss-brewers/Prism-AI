using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Server.Tests;

/// <summary>T10.1: a workspace's context bindings (L02, section 5; design 08, section 2.3). An administrator makes one, in process or at an address of
/// the operator's list, within the workspace's policy; its tenant in Prism-RAG becomes a provisioning target; its check sets its state from Prism-RAG's
/// health and API version; and the capabilities list it.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class ContextRouteTests(PostgreSqlFixture postgres)
{
    private const string Rag = "https://rag.internal.example/";

    private static readonly Dictionary<string, string?> Allowed = new() { ["Prism:Studio:Planes:Context:AllowedEndpoints:0"] = Rag };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<ServerRig> RigAsync(PostgreSqlFixture postgres, FakeContextPlane plane, DeploymentPolicy? policy = null) =>
        ServerRig.CreateAsync(postgres, policy: policy, configure: s => s.AddSingleton<IContextPlane>(plane), settings: Allowed);

    [Fact]
    public async Task An_administrator_binds_prism_rag_at_an_address_of_the_operators_list_and_its_tenant_is_provisioned()
    {
        var plane = new FakeContextPlane().Bind(ServerRig.Acme, "main");
        await using var rig = await RigAsync(postgres, plane);

        var (made, view) = await rig.SendAsync(HttpMethod.Post, "context-bindings", ServerRig.Admin,
            new { id = "main", name = "Main knowledge", mode = "http", url = Rag + "rag", credentialSecret = "rag-key" });
        made.StatusCode.Should().Be(HttpStatusCode.Created, view.ToString());
        view.GetProperty("id").GetString().Should().Be("main");
        view.GetProperty("mode").GetString().Should().Be("http");
        view.GetProperty("url").GetString().Should().Be(Rag + "rag");
        view.GetProperty("credentialSecret").GetString().Should().Be("rag-key");
        view.GetProperty("state").GetString().Should().Be("unknown");

        var (listed, list) = await rig.SendAsync(HttpMethod.Get, "context-bindings", ServerRig.Viewer);
        listed.StatusCode.Should().Be(HttpStatusCode.OK);
        list.GetProperty("items").EnumerateArray().Select(b => b.GetProperty("id").GetString()).Should().Equal("main");

        var (_, capabilities) = await rig.SendAsync(HttpMethod.Get, "catalog/capabilities");
        capabilities.GetProperty("context").GetBoolean().Should().BeTrue();
        capabilities.GetProperty("bindings").EnumerateArray().Select(b => b.GetString()).Should().Equal("main");

        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var target = new NpgsqlCommand("SELECT state FROM prism_studio.workspace_provisioning WHERE workspace_id = 'acme' AND target = 'context:main'", connection);
        ((string?)await target.ExecuteScalarAsync(Ct)).Should().Be("pending", "the saga makes the workspace's tenant in that Prism-RAG");

        (await rig.SendAsync(HttpMethod.Post, "context-bindings", ServerRig.Admin, new { id = "main", name = "Again", mode = "inprocess" })).Body
            .GetProperty("code").GetString().Should().Be(StudioErrors.CatalogueInUse);
        var (inProcess, local) = await rig.SendAsync(HttpMethod.Post, "context-bindings", ServerRig.Admin, new { id = "local", name = "Embedded", mode = "inprocess" });
        inProcess.StatusCode.Should().Be(HttpStatusCode.Created, local.ToString());
        local.TryGetProperty("url", out var url).Should().BeFalse(url.ToString());
    }

    [Theory]
    [InlineData("https://elsewhere.example/", HttpStatusCode.Forbidden, "studio.auth.forbidden")]
    [InlineData("https://rag.internal.example:8443/", HttpStatusCode.Forbidden, "studio.auth.forbidden")]
    [InlineData("http://rag.internal.example/", HttpStatusCode.Forbidden, "studio.auth.forbidden")]
    [InlineData("https://user:pw@rag.internal.example/", HttpStatusCode.BadRequest, "studio.validation")]
    [InlineData("rag.internal.example", HttpStatusCode.BadRequest, "studio.validation")]
    public async Task An_address_outside_the_operators_list_is_refused(string address, HttpStatusCode status, string code)
    {
        await using var rig = await RigAsync(postgres, new FakeContextPlane());
        var (response, body) = await rig.SendAsync(HttpMethod.Post, "context-bindings", ServerRig.Admin, new { id = "main", name = "Main", mode = "http", url = address });
        response.StatusCode.Should().Be(status, body.ToString());
        body.GetProperty("code").GetString().Should().Be(code);
        (await rig.SendAsync(HttpMethod.Get, "context-bindings", ServerRig.Admin)).Body.GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task Only_an_administrator_binds_and_never_beyond_the_policy_or_with_a_credentials_value()
    {
        var policy = new DeploymentPolicy { Context = new ContextPolicy { AllowedBindings = ["main"] } };
        await using var rig = await RigAsync(postgres, new FakeContextPlane(), policy);

        (await rig.SendAsync(HttpMethod.Post, "context-bindings", ServerRig.Builder, new { id = "main", name = "Main", mode = "inprocess" })).Response.StatusCode
            .Should().Be(HttpStatusCode.Forbidden);
        (await rig.SendAsync(HttpMethod.Post, "context-bindings", ServerRig.Admin, new { id = "other", name = "Other", mode = "inprocess" })).Body.GetProperty("code").GetString()
            .Should().Be(StudioErrors.CatalogueOutsidePolicy);
        (await rig.SendAsync(HttpMethod.Post, "context-bindings", ServerRig.Admin, new { id = "main", name = "Main", mode = "http", url = Rag, credentialSecret = "Sk_Live/0123456789" }))
            .Response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "a credential is a secret's name, not its value");
        (await rig.SendAsync(HttpMethod.Post, "context-bindings", ServerRig.Admin, new { id = "main", name = "Main", mode = "inprocess", url = Rag }))
            .Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await rig.SendAsync(HttpMethod.Post, "context-bindings", ServerRig.Admin, new { id = "Main!", name = "Main", mode = "inprocess" }))
            .Response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await rig.SendAsync(HttpMethod.Post, "context-bindings", ServerRig.Admin, new { id = "main", name = "Main", mode = "inprocess" }))
            .Response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task A_check_sets_the_state_from_prism_rags_health_and_api_version()
    {
        var plane = new FakeContextPlane().Bind(ServerRig.Acme, "main");
        await using var rig = await RigAsync(postgres, plane);
        (await rig.SendAsync(HttpMethod.Post, "context-bindings", ServerRig.Admin, new { id = "main", name = "Main", mode = "http", url = Rag })).Response.EnsureSuccessStatusCode();

        plane.Health = new PlaneHealth(Reachable: true, Version: "1.0.0", Supported: true);
        var (checkedOk, ok) = await rig.SendAsync(HttpMethod.Post, "context-bindings/main:check", ServerRig.Viewer);
        checkedOk.StatusCode.Should().Be(HttpStatusCode.OK, ok.ToString());
        ok.GetProperty("ok").GetBoolean().Should().BeTrue();
        ok.GetProperty("state").GetString().Should().Be("reachable");
        ok.GetProperty("version").GetString().Should().Be("1.0.0");
        var listed = (await rig.SendAsync(HttpMethod.Get, "context-bindings")).Body.GetProperty("items")[0];
        listed.GetProperty("state").GetString().Should().Be("reachable");
        listed.GetProperty("version").GetString().Should().Be("1.0.0");
        listed.GetProperty("checkedAt").GetString().Should().NotBeNullOrEmpty();

        plane.Health = new PlaneHealth(Reachable: false, Version: null, Supported: true) { Detail = "Prism-RAG did not answer." };
        var (_, down) = await rig.SendAsync(HttpMethod.Post, "context-bindings/main:check");
        down.GetProperty("ok").GetBoolean().Should().BeFalse();
        down.GetProperty("state").GetString().Should().Be("unreachable");
        down.GetProperty("message").GetString().Should().Be("Prism-RAG did not answer.");
        (await rig.SendAsync(HttpMethod.Get, "context-bindings")).Body.GetProperty("items")[0].GetProperty("message").GetString().Should().Be("Prism-RAG did not answer.");

        plane.Health = new PlaneHealth(Reachable: true, Version: "2.0.0", Supported: false) { Detail = "Not the version this Studio was tested against." };
        (await rig.SendAsync(HttpMethod.Post, "context-bindings/main:check")).Body.GetProperty("state").GetString().Should().Be("unsupported");
        (await rig.SendAsync(HttpMethod.Get, "context-bindings")).Body.GetProperty("items")[0].GetProperty("version").GetString().Should().Be("2.0.0");

        (await rig.SendAsync(HttpMethod.Post, "context-bindings/nowhere:check")).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
