using System.Net;
using Npgsql;
using Prism.Studio.TestSupport;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Server.Tests;

/// <summary>T4.4: <c>GET</c> and <c>PUT /policy</c>: a version rises with each change, the history holds every version, and a policy wider than
/// the deployment's is refused with the rule named.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class PolicyRoutesTests(PostgreSqlFixture postgres)
{
    private static readonly DeploymentPolicy Deployment = new() { Tools = new ToolPolicyRules { MaxRisk = Risks.StateChanging }, LimitCeiling = new Canvas.LimitSettings { MaxSteps = 50 } };

    [Fact]
    public async Task A_workspace_without_a_policy_reads_the_default_at_version_0()
    {
        await using var rig = await ServerRig.CreateAsync(postgres, policy: Deployment);

        var (response, body) = await rig.SendAsync(HttpMethod.Get, "policy", ServerRig.Viewer);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.GetProperty("version").GetInt32().Should().Be(0);
        body.GetProperty("effective").GetProperty("maxRisk").GetString().Should().Be(Risks.StateChanging);
        body.GetProperty("effective").GetProperty("limitCeiling").GetProperty("maxSteps").GetInt32().Should().Be(50);
        // T13.10: the deployment's bounds alone, which the editor shows beside each field.
        body.GetProperty("deployment").GetProperty("maxRisk").GetString().Should().Be(Risks.StateChanging);
        body.GetProperty("deployment").GetProperty("limitCeiling").GetProperty("maxSteps").GetInt32().Should().Be(50);
        response.Headers.ETag!.Tag.Should().Be("\"0\"");
    }

    [Fact]
    public async Task A_version_rises_with_each_change_and_the_history_holds_every_version()
    {
        await using var rig = await ServerRig.CreateAsync(postgres, policy: Deployment);

        var (first, one) = await rig.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { tools = new { maxRisk = "ReadOnly" } });
        var (second, two) = await rig.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { limitCeiling = new { maxSteps = 20 }, captureContent = false });

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        one.GetProperty("version").GetInt32().Should().Be(1);
        one.GetProperty("effective").GetProperty("maxRisk").GetString().Should().Be(Risks.ReadOnly);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        two.GetProperty("version").GetInt32().Should().Be(2);
        two.GetProperty("effective").GetProperty("maxRisk").GetString().Should().Be(Risks.StateChanging, "the second version no longer narrows the risk");
        two.GetProperty("effective").GetProperty("limitCeiling").GetProperty("maxSteps").GetInt32().Should().Be(20);

        var (_, history) = await rig.SendAsync(HttpMethod.Get, "policy/history", ServerRig.Admin);
        history.EnumerateArray().Select(v => v.GetProperty("version").GetInt32()).Should().Equal(2, 1);
        history[0].GetProperty("changedBy").GetString().Should().Be("user:ada");
        history[1].GetProperty("policy").GetProperty("tools").GetProperty("maxRisk").GetString().Should().Be(Risks.ReadOnly);
    }

    [Fact]
    public async Task A_policy_wider_than_the_deployment_is_refused_with_the_rule_named()
    {
        await using var rig = await ServerRig.CreateAsync(postgres, policy: Deployment);

        var (response, body) = await rig.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { tools = new { maxRisk = "Destructive" }, limitCeiling = new { maxSteps = 80 } });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        body.GetProperty("code").GetString().Should().Be(StudioErrors.PolicyExceedsDeployment);
        body.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("field").GetString()).Should().BeEquivalentTo("tools.maxRisk", "limitCeiling.maxSteps");
        body.GetProperty("details").GetProperty("rule").GetString().Should().Be("tools.maxRisk");
        (await rig.SendAsync(HttpMethod.Get, "policy", ServerRig.Admin)).Body.GetProperty("version").GetInt32().Should().Be(0, "nothing was stored");
    }

    [Fact]
    public async Task A_stale_version_is_refused()
    {
        await using var rig = await ServerRig.CreateAsync(postgres, policy: Deployment);
        await rig.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { captureContent = false });

        var request = rig.Request(HttpMethod.Put, "policy", ServerRig.Admin, new { captureContent = false });
        request.Headers.IfMatch.Add(new System.Net.Http.Headers.EntityTagHeaderValue("\"0\""));
        var response = await rig.Client.SendAsync(request, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        var current = rig.Request(HttpMethod.Put, "policy", ServerRig.Admin, new { captureContent = false });
        current.Headers.IfMatch.Add(new System.Net.Http.Headers.EntityTagHeaderValue("\"1\""));
        (await rig.Client.SendAsync(current, TestContext.Current.CancellationToken)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(ServerRig.Builder)]
    [InlineData(ServerRig.Viewer)]
    [InlineData(ServerRig.Key)]
    public async Task Only_an_administrator_changes_the_policy_or_reads_its_history(string key)
    {
        await using var rig = await ServerRig.CreateAsync(postgres, policy: Deployment);

        (await rig.SendAsync(HttpMethod.Put, "policy", key, new { captureContent = false })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await rig.SendAsync(HttpMethod.Get, "policy/history", key)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_malformed_value_is_refused_field_by_field()
    {
        await using var rig = await ServerRig.CreateAsync(postgres, policy: Deployment);

        var (response, body) = await rig.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { tools = new { maxRisk = "Wild" }, limitCeiling = new { maxSteps = 0 } });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        body.GetProperty("errors").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public async Task Another_workspace_never_sees_the_policy()
    {
        await using var rig = await ServerRig.CreateAsync(postgres, policy: Deployment);
        await rig.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { tools = new { maxRisk = "ReadOnly" } });

        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var count = new NpgsqlCommand("SELECT count(*) FROM prism_studio.workspace_policies WHERE workspace_id = 'acme'", connection);
        ((long)(await count.ExecuteScalarAsync(TestContext.Current.CancellationToken))!).Should().Be(1);
        (await rig.SendAsync(HttpMethod.Get, "/api/v1/workspaces/globex/policy", ServerRig.GlobexAdmin)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await rig.SendAsync(HttpMethod.Get, "/api/v1/workspaces/globex/policy", ServerRig.GlobexAdmin)).Body.GetProperty("version").GetInt32().Should().Be(0);
        (await rig.SendAsync(HttpMethod.Get, "/api/v1/workspaces/globex/policy", ServerRig.OtherKey)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden,
            "a key reads no policy: the route is not open to keys");
    }
}
