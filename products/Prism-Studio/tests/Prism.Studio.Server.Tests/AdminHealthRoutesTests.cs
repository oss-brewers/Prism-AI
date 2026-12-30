using System.Net;
using System.Text.Json;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>The health of the deployment for its operator (design 12, section 6.13; L11, section 4): the page a workspace's members read, without
/// a workspace's own checks, so that an operator who belongs to no workspace reads it; nobody else does.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class AdminHealthRoutesTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task The_operator_reads_the_components_and_the_deployments_checks_without_belonging_to_a_workspace()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (member, memberId) = await WorkspaceRoutesTests.SignUpAsync(rig, "Mia");
        await WorkspaceRoutesTests.MemberAsync(rig, memberId, "owner");
        var (op, _) = await AdminUserRoutesTests.OperatorAsync(rig);

        // The workspace's page is its members': the operator, who is none, does not reach it.
        var (theirs, workspacePage) = await member.SendAsync(HttpMethod.Get, "/api/v1/workspaces/acme/system/health");
        theirs.StatusCode.Should().Be(HttpStatusCode.OK, workspacePage.ToString());
        (await op.SendAsync(HttpMethod.Get, "/api/v1/workspaces/acme/system/health")).Response.StatusCode.Should().NotBe(HttpStatusCode.OK);

        var (read, health) = await op.SendAsync(HttpMethod.Get, "/api/v1/admin/health");
        read.StatusCode.Should().Be(HttpStatusCode.OK, health.ToString());
        health.GetProperty("status").GetString().Should().Be(workspacePage.GetProperty("status").GetString());
        health.GetProperty("checkedAt").GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(5));

        // The same components, in the same shape.
        var components = health.GetProperty("components").EnumerateArray().ToList();
        components.Select(Name).Should().Equal(workspacePage.GetProperty("components").EnumerateArray().Select(Name));
        var agents = components.Single(c => Name(c) == "prism-agents");
        agents.GetProperty("reachable").GetBoolean().Should().BeTrue();
        agents.GetProperty("status").GetString().Should().Be("healthy");
        agents.TryGetProperty("supported", out _).Should().BeTrue();
        agents.TryGetProperty("required", out _).Should().BeTrue();

        // The deployment's checks, and none of a workspace's own.
        var checks = health.GetProperty("checks").EnumerateArray().ToList();
        checks.Select(Name).Should().Contain("audit-outbox").And.NotContain("provisioning");
        workspacePage.GetProperty("checks").EnumerateArray().Select(Name).Should().Contain(["audit-outbox", "provisioning"]);
        var outbox = checks.Single(c => Name(c) == "audit-outbox");
        outbox.GetProperty("status").GetString().Should().Be("healthy");
        outbox.GetProperty("summary").GetString().Should().NotBeNullOrEmpty();

        var (listed, page) = await op.SendAsync(HttpMethod.Get, "/api/v1/admin/components");
        listed.StatusCode.Should().Be(HttpStatusCode.OK, page.ToString());
        var item = page.GetProperty("items").EnumerateArray().Single(c => c.GetProperty("id").GetString() == "prism-agents");
        item.GetProperty("name").GetString().Should().Be("Prism-Agents");
        item.GetProperty("available").GetBoolean().Should().BeTrue();
        item.GetProperty("reachable").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task The_operator_reads_which_workspaces_a_component_refused()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await rig.WorkspaceAsync("active", "globex");
        var (op, _) = await AdminUserRoutesTests.OperatorAsync(rig);

        // Every workspace's settings are with every component: the check is there, and well.
        var (_, before) = await op.SendAsync(HttpMethod.Get, "/api/v1/admin/health");
        var well = before.GetProperty("checks").EnumerateArray().Single(c => Name(c) == "workspace-provisioning");
        well.GetProperty("status").GetString().Should().Be("healthy");
        well.GetProperty("value").GetDouble().Should().Be(0);

        // A component refuses the settings of one workspace: the operator, who belongs to none, reads that one has, and which.
        await using (var connection = new Npgsql.NpgsqlConnection(rig.Owner))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var refuse = new Npgsql.NpgsqlCommand("""
                INSERT INTO prism_studio.workspace_provisioning (workspace_id, target, state, next_attempt_at, updated_at, last_error)
                VALUES ('globex', 'agents', 'failed', now(), now() - interval '10 minutes', 'refused')
                ON CONFLICT (workspace_id, target) DO UPDATE SET state = 'failed', updated_at = EXCLUDED.updated_at
                """, connection);
            await refuse.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var (read, health) = await op.SendAsync(HttpMethod.Get, "/api/v1/admin/health");
        read.StatusCode.Should().Be(HttpStatusCode.OK, health.ToString());
        var check = health.GetProperty("checks").EnumerateArray().Single(c => Name(c) == "workspace-provisioning");
        check.GetProperty("status").GetString().Should().Be("degraded");
        check.GetProperty("value").GetDouble().Should().Be(1);
        check.GetProperty("summary").GetString().Should().Contain("globex");
        health.GetProperty("status").GetString().Should().Be("degraded", "a check that is not well shows in the page's status");
    }

    [Fact]
    public async Task Only_the_operator_reads_the_deployments_health()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (owner, ownerId) = await WorkspaceRoutesTests.SignUpAsync(rig, "Olu");
        await WorkspaceRoutesTests.MemberAsync(rig, ownerId, "owner");

        foreach (var path in new[] { "/api/v1/admin/health", "/api/v1/admin/components" })
        {
            var (forbidden, problem) = await owner.SendAsync(HttpMethod.Get, path);
            forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden, path);
            problem.GetProperty("code").GetString().Should().Be("studio.auth.forbidden");
            (await rig.SendAsync(HttpMethod.Get, path, ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a workspace's administrator by key is no operator");
            (await new Browser(rig.Client).SendAsync(HttpMethod.Get, path)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }
    }

    private static string? Name(JsonElement element) => element.GetProperty("name").GetString();
}
