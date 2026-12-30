using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Apps;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Stores;
using Prism.Studio.Artefacts;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using Prism.Studio.TestSupport;
using StudioApp = Prism.Studio.Apps.Domain.App;

namespace Prism.Studio.Server.Tests;

/// <summary>L10, section 8: <c>GET /search</c> finds the workspace's objects the caller may read, by name, slug and description, and a run by its
/// identifier; each with its kind, what it belongs to and what its address needs; exact and prefix matches first; paged. It answers what each
/// object's own list answers the caller, and nothing of another workspace.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class WorkspaceSearchTests(PostgreSqlFixture postgres)
{
    private const string Acme = "/api/v1/workspaces/acme";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static List<(string Kind, string? Slug)> Found(JsonElement page) =>
        [.. page.GetProperty("items").EnumerateArray().Select(i => (i.GetProperty("kind").GetString()!, i.TryGetProperty("slug", out var slug) ? slug.GetString() : null))];

    private static async Task<StudioApp> AppAsync(ServerRig rig, string slug, string name, AppAccess access)
    {
        var app = StudioApp.Create(Guid.CreateVersion7(), ServerRig.Acme, Guid.CreateVersion7(), Guid.CreateVersion7(), DesignKind.Agent, slug, name, AppKind.Api, Guid.CreateVersion7(),
            DateTimeOffset.UtcNow).Value;
        app.SetAccess(access, DateTimeOffset.UtcNow);
        app.PublishEntry(new AppEntry(ArtefactKind.Agent, "support--plain", "v1"), DateTimeOffset.UtcNow);
        await rig.App.Services.GetRequiredService<IAppStore>().AddAsync(app, Ct);
        return app;
    }

    // What an administrator sees of every kind: a solution with two designs, an app, a tool, an MCP server and a prompt.
    private static async Task SeedAsync(ServerRig rig)
    {
        async Task Created(string path, object body)
        {
            var (response, problem) = await rig.SendAsync(HttpMethod.Post, path, ServerRig.Admin, body);
            ((int)response.StatusCode).Should().BeLessThan(300, $"{path}: {problem}");
        }

        await Created("solutions", new { slug = "orders", name = "Orders", description = "Everything about a customer's order." });
        await Created("solutions/orders/designs", new { slug = "orders-intake", name = "Orders intake", kind = "agent" });
        await Created("solutions/orders/designs", new { slug = "returns", name = "Returns", kind = "flow" });
        await WorkspaceRoutesTests.ExecuteAsync(rig, "UPDATE prism_studio.designs SET description = 'Takes back orders that went wrong.' WHERE slug = 'returns'");
        await Created("solutions", new { slug = "billing", name = "Billing" });
        await AppAsync(rig, "orders-desk", "Orders desk", AppAccess.Members);
        await Created("tools", new { slug = "orders-lookup", name = "Look up orders", description = "Finds an order.", request = new { method = "GET", url = "https://orders.example/orders" } });
        rig.Agents.McpServers["https://crm.example/mcp"] = [new McpToolInfo("find_customer", "ReadOnly") { Description = "Finds a customer." }];
        await Created("mcp-servers", new { name = "Orders CRM", url = "https://crm.example/mcp" });
        await Created("prompts/order-greeting/versions", new { name = "Order greeting", text = "Greet the customer warmly." });
    }

    [Fact]
    public async Task A_search_finds_every_kind_with_what_it_belongs_to_and_ranks_exact_and_prefix_matches_first()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await SeedAsync(rig);

        var (response, page) = await rig.SendAsync(HttpMethod.Get, "search?q=Orders", ServerRig.Admin);

        response.StatusCode.Should().Be(HttpStatusCode.OK, page.ToString());
        Found(page).Should().Equal(
            ("solution", "orders"),            // the text itself
            ("design", "orders-intake"),       // begins with it, in the order of the kinds
            ("app", "orders-desk"),
            ("tool", "orders-lookup"),
            ("mcp_server", "orders_crm"),
            ("design", "returns"));            // only its description holds it
        page.TryGetProperty("nextCursor", out _).Should().BeFalse();

        var items = page.GetProperty("items");
        var design = items[1];
        design.GetProperty("name").GetString().Should().Be("Orders intake");
        design.GetProperty("type").GetString().Should().Be("agent");
        design.GetProperty("solution").GetProperty("slug").GetString().Should().Be("orders", "a design's address is in its solution");
        design.GetProperty("solution").GetProperty("name").GetString().Should().Be("Orders");
        Guid.TryParse(design.GetProperty("id").GetString(), out _).Should().BeTrue();
        var app = items[2];
        app.GetProperty("type").GetString().Should().Be("api");
        Guid.TryParse(app.GetProperty("design").GetProperty("id").GetString(), out _).Should().BeTrue("an app names the design it serves");
        items[3].GetProperty("description").GetString().Should().Be("Finds an order.");
        items[5].GetProperty("description").GetString().Should().Be("Takes back orders that went wrong.");

        // A word inside a name, whatever its case; several words; and one kind alone.
        Found((await rig.SendAsync(HttpMethod.Get, "search?q=greet", ServerRig.Admin)).Body).Should().Equal(("prompt", "order-greeting"));
        Found((await rig.SendAsync(HttpMethod.Get, "search?q=customer%20order", ServerRig.Admin)).Body).Should().Equal(("solution", "orders"));
        Found((await rig.SendAsync(HttpMethod.Get, "search?q=order&kinds=design,prompt", ServerRig.Admin)).Body)
            .Should().Equal(("design", "orders-intake"), ("prompt", "order-greeting"), ("design", "returns"));
        Found((await rig.SendAsync(HttpMethod.Get, "search?q=no-such-thing", ServerRig.Admin)).Body).Should().BeEmpty();
        Found((await rig.SendAsync(HttpMethod.Get, "search?q=%25", ServerRig.Admin)).Body).Should().BeEmpty("the text is matched as it is written, not as a pattern");
    }

    [Fact]
    public async Task A_search_is_paged_and_its_parameters_are_checked()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await SeedAsync(rig);

        var (_, first) = await rig.SendAsync(HttpMethod.Get, "search?q=orders&limit=4", ServerRig.Admin);
        var (_, second) = await rig.SendAsync(HttpMethod.Get, $"search?q=orders&limit=4&cursor={first.GetProperty("nextCursor").GetString()}", ServerRig.Admin);

        Found(first).Should().Equal(("solution", "orders"), ("design", "orders-intake"), ("app", "orders-desk"), ("tool", "orders-lookup"));
        Found(second).Should().Equal(("mcp_server", "orders_crm"), ("design", "returns"));
        second.TryGetProperty("nextCursor", out _).Should().BeFalse();

        foreach (var query in new[] { "search", "search?q=%20", $"search?q={new string('x', 201)}", "search?q=a&kinds=solution,spaceship", "search?q=a&limit=0", "search?q=a&limit=51", "search?q=a&cursor=next" })
        {
            var (refused, problem) = await rig.SendAsync(HttpMethod.Get, query, ServerRig.Admin);
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest, query);
            problem.GetProperty("code").GetString().Should().Be("studio.validation");
        }
    }

    [Fact]
    public async Task A_search_finds_what_the_lists_show_the_caller_and_no_more()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, adaId) = await WorkspaceRoutesTests.SignUpAsync(rig, "Ada");
        var (bo, boId) = await WorkspaceRoutesTests.SignUpAsync(rig, "Bo");
        await WorkspaceRoutesTests.MemberAsync(rig, adaId, "builder");
        await WorkspaceRoutesTests.MemberAsync(rig, boId, "builder");
        (await ada.SendAsync(HttpMethod.Post, $"{Acme}/solutions", new { slug = "orders", name = "Orders" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await ada.SendAsync(HttpMethod.Post, $"{Acme}/solutions/orders/designs", new { slug = "orders-intake", name = "Orders intake", kind = "agent" })).Response.StatusCode
            .Should().Be(HttpStatusCode.Created);
        (await ada.SendAsync(HttpMethod.Post, $"{Acme}/solutions", new { slug = "orders-archive", name = "Orders archive" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await ada.SendAsync(HttpMethod.Post, $"{Acme}/solutions/orders-archive/designs", new { slug = "orders-old", name = "Orders old", kind = "agent" })).Response.StatusCode
            .Should().Be(HttpStatusCode.Created);
        await AppAsync(rig, "orders-desk", "Orders desk", AppAccess.Members);
        await AppAsync(rig, "orders-named", "Orders for some", AppAccess.Named);

        async Task<List<(string Kind, string? Slug)>> SearchAsync(Browser person) => Found((await person.SendAsync(HttpMethod.Get, $"{Acme}/search?q=orders")).Body);
        async Task<List<string?>> ListAsync(Browser person, string path) =>
            [.. (await person.SendAsync(HttpMethod.Get, $"{Acme}/{path}")).Body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("slug").GetString())];

        // Their owner finds them; another builder finds none of them, as their lists show that builder none.
        (await SearchAsync(ada)).Should().Equal(("solution", "orders"), ("solution", "orders-archive"), ("design", "orders-intake"), ("design", "orders-old"), ("app", "orders-desk"));
        (await SearchAsync(bo)).Should().Equal(("app", "orders-desk"));
        (await ListAsync(bo, "solutions")).Should().BeEmpty();

        // A grant on a solution reaches its designs (L08, section 3.1); a design shared with the workspace in a solution that is not, is not listed
        // and so is not found.
        await WorkspaceRoutesTests.ExecuteAsync(rig, """
            INSERT INTO prism_studio.resource_grants (id, workspace_id, resource_kind, resource_id, principal_kind, principal_id, role, granted_by, granted_at)
            SELECT gen_random_uuid(), 'acme', 'solution', id::text, 'user', @u, 'reader', 'test', now() FROM prism_studio.solutions WHERE slug = 'orders'
            """, ("u", boId));
        await WorkspaceRoutesTests.ExecuteAsync(rig, "UPDATE prism_studio.designs SET sharing_scope = 'workspace' WHERE slug = 'orders-old'");

        (await SearchAsync(bo)).Should().Equal(("solution", "orders"), ("design", "orders-intake"), ("app", "orders-desk"));
        (await ListAsync(bo, "solutions")).Should().Equal("orders");
        (await ListAsync(bo, "solutions/orders/designs")).Should().Equal("orders-intake");
        (await ListAsync(bo, "apps")).Where(slug => slug!.StartsWith("orders", StringComparison.Ordinal)).Should().Equal("orders-desk");

        // A viewer finds what is shared with the workspace; a key and no credential find nothing.
        Found((await rig.SendAsync(HttpMethod.Get, "search?q=orders", ServerRig.Viewer)).Body).Should().Equal(("app", "orders-desk"));
        (await rig.SendAsync(HttpMethod.Get, "search?q=orders", ServerRig.Key)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await rig.SendAsync(HttpMethod.Get, "search?q=orders", key: null)).Response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_run_is_found_by_its_identifier_by_who_may_read_it_and_another_workspace_finds_nothing()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await SeedAsync(rig);
        var run = await rig.LinkedRunAsync();

        var (_, mine) = await rig.SendAsync(HttpMethod.Get, $"search?q={run}", ServerRig.Builder);
        var (_, admins) = await rig.SendAsync(HttpMethod.Get, $"search?q={run}", ServerRig.Admin);
        var (_, others) = await rig.SendAsync(HttpMethod.Get, $"search?q={run}", ServerRig.Viewer);
        var (_, part) = await rig.SendAsync(HttpMethod.Get, $"search?q={run[..12]}", ServerRig.Builder);

        var hit = mine.GetProperty("items").EnumerateArray().Should().ContainSingle().Which;
        (hit.GetProperty("kind").GetString(), hit.GetProperty("id").GetString(), hit.GetProperty("name").GetString()).Should().Be(("run", run, run));
        hit.GetProperty("app").GetProperty("slug").GetString().Should().Be("plain");
        Found(admins).Should().Equal(("run", null));
        Found(others).Should().BeEmpty("a viewer reads neither another's run nor the runs of the app");
        Found(part).Should().BeEmpty("a run is found by its whole identifier");

        // Row-level security and the workspace of the path: globex has none of acme's objects.
        var (response, globex) = await rig.SendAsync(HttpMethod.Get, "/api/v1/workspaces/globex/search?q=orders", ServerRig.GlobexAdmin);
        response.StatusCode.Should().Be(HttpStatusCode.OK, globex.ToString());
        Found(globex).Should().BeEmpty();
        Found((await rig.SendAsync(HttpMethod.Get, $"/api/v1/workspaces/globex/search?q={run}", ServerRig.GlobexAdmin)).Body).Should().BeEmpty();
    }
}
