using System.Net;
using Prism.Studio.TestSupport;
using static Prism.Studio.Server.Tests.WorkspaceRoutesTests;

namespace Prism.Studio.Server.Tests;

/// <summary>T5.6: the edges of the solution, design and draft routes. A design that is not there, or that the caller may not see, is not found
/// on every route; a body that says too little or too much is refused with the field it is about; a lock is released only by its holder or an
/// administrator (L09, sections 2 and 6).</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class DesignEdgeRoutesTests(PostgreSqlFixture postgres)
{
    private const string Acme = "/api/v1/workspaces/acme";

    private static async Task<Browser> BuilderAsync(ServerRig rig, string name) => (await BuilderWithIdAsync(rig, name)).Browser;

    private static async Task<(Browser Browser, Guid Id)> BuilderWithIdAsync(ServerRig rig, string name)
    {
        var (browser, id) = await SignUpAsync(rig, name);
        await MemberAsync(rig, id, "builder");
        return (browser, id);
    }

    private static async Task<string> DesignAsync(Browser builder, string solution = "support", string design = "helper")
    {
        (await builder.SendAsync(HttpMethod.Post, $"{Acme}/solutions", new { slug = solution, name = "Support" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await builder.SendAsync(HttpMethod.Post, $"{Acme}/solutions/{solution}/designs", new { slug = design, name = "Helper", kind = "agent" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        return $"{Acme}/solutions/{solution}/designs/{design}";
    }

    [Fact]
    public async Task Every_route_answers_not_found_for_a_solution_or_a_design_that_is_not_there()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var ada = await BuilderAsync(rig, "Ada");
        await DesignAsync(ada);

        foreach (var design in new[] { $"{Acme}/solutions/nowhere/designs/helper", $"{Acme}/solutions/support/designs/nobody" })
        {
            var calls = new (HttpMethod Method, string Path, object? Body)[]
            {
                (HttpMethod.Get, design, null),
                (HttpMethod.Patch, design, new { name = "x" }),
                (HttpMethod.Delete, design, null),
                (HttpMethod.Get, $"{design}/draft", null),
                (HttpMethod.Put, $"{design}/draft", new { baseHash = "x", document = new { } }),
                (HttpMethod.Post, $"{design}/draft:validate", new { }),
                (HttpMethod.Post, $"{design}/draft:lock", new { }),
                (HttpMethod.Post, $"{design}/draft:unlock", new { }),
                (HttpMethod.Get, $"{design}/draft/history", null),
                (HttpMethod.Get, $"{design}/draft/events", null),
            };
            foreach (var (method, path, body) in calls)
            {
                (await ada.SendAsync(method, path, body)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound, $"{method} {path}");
            }
        }

        foreach (var (method, path, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Get, $"{Acme}/solutions/nowhere", null),
            (HttpMethod.Patch, $"{Acme}/solutions/nowhere", new { name = "x" }),
            (HttpMethod.Delete, $"{Acme}/solutions/nowhere", null),
            (HttpMethod.Get, $"{Acme}/solutions/nowhere/designs", null),
            (HttpMethod.Post, $"{Acme}/solutions/nowhere/designs", new { name = "x", kind = "agent" }),
        })
        {
            (await ada.SendAsync(method, path, body)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound, $"{method} {path}");
        }
    }

    [Fact]
    public async Task A_body_that_says_too_little_or_too_much_is_refused_with_its_field()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var ada = await BuilderAsync(rig, "Ada");
        var design = await DesignAsync(ada);

        async Task<string?> FieldOf(HttpMethod method, string path, object? body)
        {
            var (response, problem) = await ada.SendAsync(method, path, body);
            response.StatusCode.Should().Be(HttpStatusCode.BadRequest, problem.ToString());
            return problem.GetProperty("errors")[0].GetProperty("field").GetString();
        }

        (await FieldOf(HttpMethod.Post, $"{Acme}/solutions", new { name = "" })).Should().Be("name");
        (await FieldOf(HttpMethod.Post, $"{Acme}/solutions", new { name = new string('n', 101) })).Should().Be("name");
        (await FieldOf(HttpMethod.Post, $"{Acme}/solutions", new { name = "Long", description = new string('d', 2001) })).Should().Be("description");
        (await FieldOf(HttpMethod.Patch, $"{Acme}/solutions/support", new { name = new string('n', 101) })).Should().Be("name");
        (await FieldOf(HttpMethod.Patch, $"{Acme}/solutions/support", new { description = new string('d', 2001) })).Should().Be("description");
        (await FieldOf(HttpMethod.Patch, design, new { name = "" })).Should().Be("name");
        (await FieldOf(HttpMethod.Patch, design, new { })).Should().Be("name");
        (await FieldOf(HttpMethod.Post, $"{Acme}/solutions/support/designs", new { kind = "agent" })).Should().Be("name");
        (await FieldOf(HttpMethod.Post, $"{Acme}/solutions/support/designs", new { name = "Two", slug = "Two Words", kind = "agent" })).Should().Be("slug");
        (await FieldOf(HttpMethod.Put, $"{design}/draft", new { document = new { } })).Should().Be("document");
        (await FieldOf(HttpMethod.Put, $"{design}/draft", new { baseHash = "x" })).Should().Be("document");

        var (taken, problem) = await ada.SendAsync(HttpMethod.Post, $"{Acme}/solutions/support/designs", new { slug = "helper", name = "Helper", kind = "agent" });
        taken.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        problem.GetProperty("errors")[0].GetProperty("code").GetString().Should().Be("taken");
        var (generated, view) = await ada.SendAsync(HttpMethod.Post, $"{Acme}/solutions/support/designs", new { name = "Order Desk", kind = "flow" });
        generated.StatusCode.Should().Be(HttpStatusCode.Created, view.ToString());
        view.GetProperty("slug").GetString().Should().Be("order-desk");
    }

    [Fact]
    public async Task A_document_sent_to_validate_is_judged_without_being_kept_and_a_stale_base_is_a_conflict()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var ada = await BuilderAsync(rig, "Ada");
        var design = await DesignAsync(ada);
        var (_, draft) = await ada.SendAsync(HttpMethod.Get, $"{design}/draft");

        var sent = new { schemaVersion = "2.0", kind = "agent", nodes = new object[] { new { id = "agent", type = "agent", config = new { } } }, edges = Array.Empty<object>() };
        var (judged, report) = await ada.SendAsync(HttpMethod.Post, $"{design}/draft:validate", new { document = sent });
        judged.StatusCode.Should().Be(HttpStatusCode.OK, report.ToString());
        report.GetProperty("forHash").GetString().Should().NotBe(draft.GetProperty("documentHash").GetString());
        report.GetProperty("counts").GetProperty("error").GetInt32().Should().BePositive("an agent without instructions is incomplete");
        var (_, again) = await ada.SendAsync(HttpMethod.Get, $"{design}/draft");
        again.GetProperty("documentHash").GetString().Should().Be(draft.GetProperty("documentHash").GetString(), "a document sent to validate is not saved");

        var (stale, conflict) = await ada.SendAsync(HttpMethod.Post, $"{design}/draft:validate", new { baseHash = new string('0', 64) });
        stale.StatusCode.Should().Be(HttpStatusCode.Conflict, conflict.ToString());
        conflict.GetProperty("code").GetString().Should().Be("studio.design.draft_changed");
        (await ada.SendAsync(HttpMethod.Post, $"{design}/draft:validate", null)).Response.StatusCode.Should().Be(HttpStatusCode.OK, "no body validates the saved draft");
    }

    [Fact]
    public async Task A_lock_is_released_by_its_holder_or_an_administrator_and_a_shared_design_is_edited_by_another_builder()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var ada = await BuilderAsync(rig, "Ada");
        var (cid, cidId) = await BuilderWithIdAsync(rig, "Cid");
        var design = await DesignAsync(ada);
        await ExecuteAsync(rig, "UPDATE prism_studio.solutions SET sharing_scope = 'workspace'");
        await ExecuteAsync(rig, "UPDATE prism_studio.designs SET sharing_scope = 'workspace'");

        (await cid.SendAsync(HttpMethod.Get, $"{design}/draft")).Response.StatusCode.Should().Be(HttpStatusCode.OK, "a design shared with the workspace is read by its members");
        (await cid.SendAsync(HttpMethod.Post, $"{design}/draft:lock", new { })).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "reading is not editing");
        await ExecuteAsync(rig, """
            INSERT INTO prism_studio.resource_grants (id, workspace_id, resource_kind, resource_id, principal_kind, principal_id, role, granted_by, granted_at)
            SELECT gen_random_uuid(), 'acme', 'design', id::text, 'user', @u, 'editor', 'test', now() FROM prism_studio.designs
            """, ("u", cidId));
        (await ada.SendAsync(HttpMethod.Post, $"{design}/draft:lock", new { })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        var (refused, problem) = await cid.SendAsync(HttpMethod.Post, $"{design}/draft:unlock", new { });
        refused.StatusCode.Should().Be((HttpStatusCode)423, problem.ToString());
        (await ada.SendAsync(HttpMethod.Post, $"{design}/draft:lock", new { })).Response.StatusCode.Should().Be(HttpStatusCode.OK, "the holder renews the lock");
        (await ada.SendAsync(HttpMethod.Post, $"{design}/draft:unlock", new { })).Response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await cid.SendAsync(HttpMethod.Post, $"{design}/draft:lock", new { })).Response.StatusCode.Should().Be(HttpStatusCode.OK);

        var (_, list) = await cid.SendAsync(HttpMethod.Get, $"{Acme}/solutions/support/designs");
        list.GetProperty("items").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task Solutions_are_listed_a_page_at_a_time()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var ada = await BuilderAsync(rig, "Ada");
        foreach (var slug in new[] { "alpha", "beta", "gamma" })
        {
            (await ada.SendAsync(HttpMethod.Post, $"{Acme}/solutions", new { slug, name = slug })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        var (_, first) = await ada.SendAsync(HttpMethod.Get, $"{Acme}/solutions?limit=2");
        first.GetProperty("items").EnumerateArray().Select(s => s.GetProperty("slug").GetString()).Should().Equal("alpha", "beta");
        var cursor = first.GetProperty("nextCursor").GetString();
        cursor.Should().Be("beta");
        var (_, second) = await ada.SendAsync(HttpMethod.Get, $"{Acme}/solutions?limit=2&cursor={cursor}");
        second.GetProperty("items").EnumerateArray().Select(s => s.GetProperty("slug").GetString()).Should().Equal("gamma");
        second.TryGetProperty("nextCursor", out var next).Should().Be(next.ValueKind == System.Text.Json.JsonValueKind.String);
    }
}
