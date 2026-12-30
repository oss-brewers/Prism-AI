using System.Net;
using Npgsql;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>What the catalogue's pages are told when an item is in use (L09, section 6; design 12, section 6.9): a sandbox profile lists the live
/// versions that pin it and is not deleted while one does, as a tool is not; a tool credential that tools read is not deleted, and its refusal
/// names those tools, not versions. Both answer <c>studio.catalogue.in_use</c>, with the users in <c>details</c>.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class CatalogueInUseRouteTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_sandbox_profile_lists_the_live_versions_that_pin_it_and_its_deletion_is_refused_with_them()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (saved, profile) = await rig.SendAsync(HttpMethod.Put, "sandboxes/py", ServerRig.Admin, new { isolation = "UserSpaceKernel" });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, profile.ToString());
        profile.GetProperty("usedBy").GetArrayLength().Should().Be(0);
        var solution = Guid.CreateVersion7();
        var design = Guid.CreateVersion7();
        var person = Guid.CreateVersion7();
        await ExecuteAsync(rig, $$$"""
            INSERT INTO prism_studio.solutions (id, workspace_id, slug, name, owner_user_id, created_at, updated_at, updated_by) VALUES ('{{{solution}}}', 'acme', 'lab', 'Lab', '{{{person}}}', now(), now(), '{{{person}}}');
            INSERT INTO prism_studio.designs (id, workspace_id, solution_id, kind, slug, name, latest_version, live_version, owner_user_id, created_at, updated_at, updated_by)
                VALUES ('{{{design}}}', 'acme', '{{{solution}}}', 'agent', 'analyst', 'Analyst', 1, 1, '{{{person}}}', now(), now(), '{{{person}}}');
            INSERT INTO prism_studio.design_versions (id, workspace_id, design_id, number, document, document_hash, pins, artefacts, policy_version, studio_version, published_by, published_at)
                VALUES (gen_random_uuid(), 'acme', '{{{design}}}', 1, '{}', 'h1', '{"sandboxes":{"py":"{{{profile.GetProperty("registrationHash").GetString()}}}"}}', '[]', 0, 'test', '{{{person}}}', now());
            """);

        var (_, listed) = await rig.SendAsync(HttpMethod.Get, "sandboxes", ServerRig.Viewer);
        listed.EnumerateArray().Single().GetProperty("usedBy").EnumerateArray().Select(v => v.GetString()).Should().Equal("lab/analyst@1");

        var (refused, problem) = await rig.SendAsync(HttpMethod.Delete, "sandboxes/py", ServerRig.Admin);
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, problem.ToString());
        problem.GetProperty("code").GetString().Should().Be(StudioErrors.CatalogueInUse);
        problem.GetProperty("detail").GetString().Should().Contain("lab/analyst@1");
        problem.GetProperty("details").GetProperty("sandbox").GetString().Should().Be("py");
        problem.GetProperty("details").GetProperty("versions").GetString().Should().Be("lab/analyst@1");

        await ExecuteAsync(rig, $"UPDATE prism_studio.designs SET live_version = NULL WHERE id = '{design}'");
        (await rig.SendAsync(HttpMethod.Delete, "sandboxes/py", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await rig.SendAsync(HttpMethod.Delete, "sandboxes/py", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task The_refusal_to_delete_a_tool_credential_names_the_tools_that_read_it()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        (await rig.SendAsync(HttpMethod.Put, "tool-credentials/orders-key", ServerRig.Admin, new { kind = "bearer", value = "s3cr3t-value-0123456789" })).Response.StatusCode
            .Should().Be(HttpStatusCode.OK);
        foreach (var slug in new[] { "orders-read", "orders-cancel" })
        {
            (await rig.SendAsync(HttpMethod.Post, "tools", ServerRig.Admin, new { slug, request = new { method = "GET", url = "https://orders.example/" }, credential = "orders-key" }))
                .Response.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        var (refused, problem) = await rig.SendAsync(HttpMethod.Delete, "tool-credentials/orders-key", ServerRig.Admin);
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, problem.ToString());
        problem.GetProperty("code").GetString().Should().Be(StudioErrors.CatalogueInUse, "the code tools and MCP servers answer, which clients key on");
        problem.GetProperty("detail").GetString().Should().Be("Tools read the credential 'orders-key': orders-cancel, orders-read.");
        problem.GetProperty("details").GetProperty("credential").GetString().Should().Be("orders-key");
        problem.GetProperty("details").GetProperty("tools").GetString().Should().Be("orders-cancel,orders-read");
        problem.GetProperty("details").TryGetProperty("versions", out _).Should().BeFalse("it is tools that read a credential, not versions");

        (await rig.SendAsync(HttpMethod.Delete, "tools/orders-read", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await rig.SendAsync(HttpMethod.Delete, "tool-credentials/orders-key", ServerRig.Admin)).Body.GetProperty("details").GetProperty("tools").GetString().Should().Be("orders-cancel");
        (await rig.SendAsync(HttpMethod.Delete, "tools/orders-cancel", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await rig.SendAsync(HttpMethod.Delete, "tool-credentials/orders-key", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private static async Task ExecuteAsync(ServerRig rig, string sql)
    {
        await using var connection = new NpgsqlConnection(rig.Owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }
}
