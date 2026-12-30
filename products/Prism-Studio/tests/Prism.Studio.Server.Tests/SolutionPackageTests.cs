using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Prism.Studio.Design.Packages;
using Prism.Studio.Planes;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T12.1: the solution package (design 04, section 10; STU-SOL-7). A solution exported from one workspace and imported into another gives
/// designs with equal document hashes, with the catalogue items they use; a package holds no secret's value whatever the workspace keeps; an import
/// that needs what the target lacks is refused with every missing thing named, and a mapping makes it pass.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class SolutionPackageTests(PostgreSqlFixture postgres)
{
    internal const string Marker = "s3cr3t-package-marker-77";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static object Assistant() => new
    {
        schemaVersion = "2.0",
        kind = "agent",
        nodes = new object[]
        {
            new { id = "agent", type = "agent", config = new { instructions = "Help with orders.", model = "default", prompt = "greeting" } },
            new { id = "orders", type = "tool", config = new { tool = "orders" } },
            new { id = "crm", type = "mcp-server", config = new { server = "crm" } },
            new { id = "py", type = "sandbox", config = new { profile = "py" } },
        },
        edges = new object[]
        {
            new { from = "orders", to = "agent", port = "tools" }, new { from = "crm", to = "agent", port = "tools" }, new { from = "py", to = "agent", port = "sandbox" },
        },
    };

    /// <summary>A workspace's catalogue with a secret behind every credential: a tool's credential, a secret, an MCP server's header value; a prompt
    /// and a sandbox profile; and a solution whose agent uses them all.</summary>
    internal static async Task CatalogueAndSolutionAsync(ServerRig rig, string key = ServerRig.Admin, string prefix = "/api/v1/workspaces/acme/")
    {
        async Task Ok(HttpMethod method, string path, object? body = null)
        {
            var (response, json) = await rig.SendAsync(method, prefix + path, key, body);
            ((int)response.StatusCode).Should().BeLessThan(300, $"{method} {path}: {json}");
        }

        rig.Agents.McpServers[McpServerRoutesTests.Url] = [new McpToolInfo("find_customer", "ReadOnly") { Description = "Finds a customer." }];
        await Ok(HttpMethod.Put, "tool-credentials/orders-key", new { kind = "bearer", value = Marker });
        await Ok(HttpMethod.Put, "secrets/billing-token", new { value = Marker + "-secret" });
        await Ok(HttpMethod.Post, "tools", new { slug = "orders", name = "Orders", description = "Looks up an order.", request = new { method = "GET", url = "https://orders.example/{id}", credentialPlacement = "bearer" }, credential = "orders-key" });
        await Ok(HttpMethod.Post, "mcp-servers", new { slug = "crm", name = "CRM", url = McpServerRoutesTests.Url, headerValues = new { Authorization = Marker + "-header" } });
        await Ok(HttpMethod.Post, "mcp-servers/crm:refresh");
        await Ok(HttpMethod.Post, "mcp-servers/crm:accept-tools", new { tools = new[] { "find_customer" } });
        await Ok(HttpMethod.Post, "prompts/greeting/versions", new { name = "Greeting", text = "Greet the customer warmly." });
        await Ok(HttpMethod.Put, "sandboxes/py", new { isolation = "UserSpaceKernel" });
        await Ok(HttpMethod.Post, "solutions", new { slug = "support", name = "Support", description = "Customer support." });
        await Ok(HttpMethod.Post, "solutions/support/designs", new { slug = "assistant", name = "Assistant", kind = "agent" });
        await Ok(HttpMethod.Post, "solutions/support/designs", new { slug = "plain", name = "Plain", kind = "agent" });
        await SaveAsync(rig, key, prefix + "solutions/support/designs/assistant", Assistant());
        await SaveAsync(rig, key, prefix + "solutions/support/designs/plain", PublishRoutesTests.Agent("Answer briefly."));
    }

    internal static async Task<string> SaveAsync(ServerRig rig, string key, string design, object document)
    {
        var (_, draft) = await rig.SendAsync(HttpMethod.Get, $"{design}/draft", key);
        var (saved, result) = await rig.SendAsync(HttpMethod.Put, $"{design}/draft", key, new { baseHash = draft.GetProperty("documentHash").GetString(), document });
        saved.StatusCode.Should().Be(HttpStatusCode.OK, result.ToString());
        return result.GetProperty("documentHash").GetString()!;
    }

    /// <summary>Every entry of a package as text, for a search.</summary>
    internal static string Unpacked(byte[] package)
    {
        using var archive = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        var text = new StringBuilder();
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            text.Append(entry.FullName).Append('\n').Append(reader.ReadToEnd()).Append('\n');
        }

        return text.ToString();
    }

    private static async Task<(byte[] Package, JsonElement File)> ExportAsync(ServerRig rig)
    {
        var (exported, operation) = await rig.SendAsync(HttpMethod.Post, "solutions/support:export", ServerRig.Admin, new { });
        exported.StatusCode.Should().Be(HttpStatusCode.Accepted, operation.ToString());
        operation.GetProperty("state").GetString().Should().Be("succeeded");
        var file = operation.GetProperty("result");
        file.GetProperty("fileName").GetString().Should().Be("support.prism-solution.zip");
        file.GetProperty("contentType").GetString().Should().Be("application/zip");
        return (Convert.FromBase64String(file.GetProperty("blob").GetString()!), file);
    }

    [Fact]
    public async Task A_solution_exported_and_imported_into_another_workspace_gives_designs_with_equal_document_hashes_and_brings_its_catalogue()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await rig.WorkspaceAsync("active", "globex");
        await CatalogueAndSolutionAsync(rig);
        var (package, file) = await ExportAsync(rig);

        var requires = file.GetProperty("requires");
        requires.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).Should().Equal("sandbox");
        requires.GetProperty("models").EnumerateArray().Select(c => c.GetString()).Should().Contain("default:chat");
        requires.GetProperty("toolSources").EnumerateArray().Select(c => c.GetString()).Should().Equal("http");
        var credentials = requires.GetProperty("credentials").EnumerateArray().Select(c => c.GetString()!).ToList();
        credentials.Should().Contain("orders-key");
        var header = credentials.Single(c => c != "orders-key");
        var unpacked = Unpacked(package);
        unpacked.Should().Contain("catalogue/tool/orders.json").And.Contain("catalogue/mcp-server/crm.json").And.Contain("catalogue/prompt/greeting.json")
            .And.Contain("catalogue/sandbox/py.json").And.Contain("solutions/support/designs/assistant.json");

        // The target lacks the credentials: refused, with each named.
        var blob = Convert.ToBase64String(package);
        var (refused, problem) = await rig.SendAsync(HttpMethod.Post, "/api/v1/workspaces/globex/solutions:import", ServerRig.GlobexAdmin, new { blob });
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, problem.ToString());
        problem.GetProperty("code").GetString().Should().Be(StudioErrors.ImportUnmapped);
        problem.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("field").GetString()).Should().BeEquivalentTo([$"credential:orders-key", $"credential:{header}"]);

        // With the target's own credentials mapped, it imports: the designs are drafts with the same hashes, and the catalogue items are the same.
        (await rig.SendAsync(HttpMethod.Put, "/api/v1/workspaces/globex/tool-credentials/globex-orders", ServerRig.GlobexAdmin, new { kind = "bearer", value = "other" })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await rig.SendAsync(HttpMethod.Put, "/api/v1/workspaces/globex/secrets/crm-token", ServerRig.GlobexAdmin, new { value = "other" })).Response.IsSuccessStatusCode.Should().BeTrue();
        var mapping = new { credentials = new Dictionary<string, string> { ["orders-key"] = "globex-orders", [header] = "crm-token" } };
        var (imported, operation) = await rig.SendAsync(HttpMethod.Post, "/api/v1/workspaces/globex/solutions:import", ServerRig.GlobexAdmin, new { blob, mapping });
        imported.StatusCode.Should().Be(HttpStatusCode.Accepted, operation.ToString());
        var result = operation.GetProperty("result");
        result.GetProperty("solution").GetString().Should().Be("support");
        result.GetProperty("designs").EnumerateArray().Select(d => d.GetString()).Should().BeEquivalentTo(["support/assistant", "support/plain"]);
        result.GetProperty("catalogue").GetProperty("created").EnumerateArray().Select(d => d.GetString()).Should().BeEquivalentTo(["tool:orders", "mcp-server:crm", "prompt:greeting", "sandbox:py"]);

        foreach (var design in new[] { "assistant", "plain" })
        {
            var (_, source) = await rig.SendAsync(HttpMethod.Get, $"solutions/support/designs/{design}/draft", ServerRig.Admin);
            var (_, target) = await rig.SendAsync(HttpMethod.Get, $"/api/v1/workspaces/globex/solutions/support/designs/{design}/draft", ServerRig.GlobexAdmin);
            target.GetProperty("documentHash").GetString().Should().Be(source.GetProperty("documentHash").GetString(), design);
            var (_, view) = await rig.SendAsync(HttpMethod.Get, $"/api/v1/workspaces/globex/solutions/support/designs/{design}", ServerRig.GlobexAdmin);
            (view.TryGetProperty("latestVersion", out var latest) && latest.ValueKind != JsonValueKind.Null).Should().BeFalse("an imported design is a draft");
        }

        var (_, sourceTool) = await rig.SendAsync(HttpMethod.Get, "tools/orders", ServerRig.Admin);
        var (_, targetTool) = await rig.SendAsync(HttpMethod.Get, "/api/v1/workspaces/globex/tools/orders", ServerRig.GlobexAdmin);
        targetTool.GetProperty("registrationHash").GetString().Should().Be(sourceTool.GetProperty("registrationHash").GetString());
        targetTool.GetProperty("credential").GetString().Should().Be("globex-orders", "the mapping renames the tool's credential");
        var (_, crm) = await rig.SendAsync(HttpMethod.Get, "/api/v1/workspaces/globex/mcp-servers/crm", ServerRig.GlobexAdmin);
        crm.GetProperty("headers").EnumerateObject().Select(h => h.Value.GetString()).Should().Equal(["crm-token"], crm.ToString());
        var (_, validated) = await rig.SendAsync(HttpMethod.Post, "/api/v1/workspaces/globex/solutions/support/designs/assistant/draft:validate", ServerRig.GlobexAdmin, new { });
        validated.GetProperty("counts").GetProperty("error").GetInt32().Should().Be(0, validated.ToString());

        // A second import of the same package keeps the catalogue items the workspace has now, and refuses a solution slug that is taken.
        var (again, taken) = await rig.SendAsync(HttpMethod.Post, "/api/v1/workspaces/globex/solutions:import", ServerRig.GlobexAdmin, new { blob, mapping });
        again.StatusCode.Should().Be(HttpStatusCode.BadRequest, taken.ToString());
        var (renamed, second) = await rig.SendAsync(HttpMethod.Post, "/api/v1/workspaces/globex/solutions:import", ServerRig.GlobexAdmin, new { blob, mapping, solution = "support-copy", name = "Support copy" });
        renamed.StatusCode.Should().Be(HttpStatusCode.Accepted, second.ToString());
        second.GetProperty("result").GetProperty("catalogue").GetProperty("kept").GetArrayLength().Should().Be(4);

        var records = (await rig.Agents.QueryAuditAsync(new Principal(ServerRig.Acme, "user:ada", PrincipalKind.User).WithPermissions(["audit.read"]), new AuditQuery { Limit = 500 }, Ct)).Records;
        records.Should().Contain(r => r.Entry.Action == "studio.solution.exported");
    }

    [Fact]
    public async Task A_package_with_a_marker_secret_on_every_credential_holds_no_marker()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        await CatalogueAndSolutionAsync(rig);
        var (package, file) = await ExportAsync(rig);

        Unpacked(package).Should().NotContain(Marker, "a package never holds a secret's value");
        Encoding.UTF8.GetString(package).Should().NotContain(Marker);
        file.ToString().Should().NotContain(Marker);
    }

    [Fact]
    public async Task A_package_that_needs_a_missing_capability_is_refused_with_what_is_missing()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var package = PackageArchive.Write(new PackageManifest
        {
            CreatedAt = DateTimeOffset.UtcNow,
            Solutions = [new PackageSolution("research", "Research", [])],
            Requires = new PackageRequirements { Capabilities = ["context"], Guardrails = ["no-such-guardrail"], ContextBindings = ["handbook"] },
        }, new Dictionary<string, byte[]>());

        var (refused, problem) = await rig.SendAsync(HttpMethod.Post, "solutions:import", ServerRig.Admin, new { blob = Convert.ToBase64String(package) });

        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, problem.ToString());
        problem.GetProperty("code").GetString().Should().Be(StudioErrors.ImportUnmapped);
        problem.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("field").GetString())
            .Should().BeEquivalentTo(["capability:context", "guardrail:no-such-guardrail", "binding:handbook"]);
        (await rig.SendAsync(HttpMethod.Get, "solutions/research", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.NotFound, "nothing is imported");

        var (unreadable, bad) = await rig.SendAsync(HttpMethod.Post, "solutions:import", ServerRig.Admin, new { blob = Convert.ToBase64String(Encoding.UTF8.GetBytes("not a zip")) });
        (unreadable.StatusCode, bad.GetProperty("code").GetString()).Should().Be((HttpStatusCode.UnprocessableEntity, StudioErrors.DesignUnreadable));
        (await rig.SendAsync(HttpMethod.Post, "solutions:import", ServerRig.Viewer, new { blob = Convert.ToBase64String(package) })).Response.StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "a viewer makes no design");
    }

    [Fact]
    public async Task An_import_refused_after_its_checks_says_exactly_what_it_left_in_the_workspace()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);

        // Another builder's private solution holds the slug: the importer cannot see it, so only the solution's own service refuses it.
        var (bea, beaId) = await WorkspaceRoutesTests.SignUpAsync(rig, "Bea");
        await WorkspaceRoutesTests.MemberAsync(rig, beaId, "builder");
        (await bea.SendAsync(HttpMethod.Post, "/api/v1/workspaces/acme/solutions", new { slug = "research", name = "Bea's research" })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        var package = PackageArchive.Write(new PackageManifest
        {
            CreatedAt = DateTimeOffset.UtcNow,
            Solutions = [new PackageSolution("research", "Research", [])],
        }, new Dictionary<string, byte[]>());

        var (refused, problem) = await rig.SendAsync(HttpMethod.Post, "solutions:import", ServerRig.Builder, new { blob = Convert.ToBase64String(package) });

        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest, problem.ToString());
        problem.GetProperty("detail").GetString().Should().EndWith("Nothing of the package was imported.");
        (await rig.SendAsync(HttpMethod.Get, "solutions", ServerRig.Builder)).Body.GetProperty("items").GetArrayLength().Should().Be(0, "the importer sees no solution: none was made");
    }
}
