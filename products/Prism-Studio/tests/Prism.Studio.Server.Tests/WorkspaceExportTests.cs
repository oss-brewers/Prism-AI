using System.Net;
using System.Text;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>T12.1 (moved from T11.6): a workspace's package, for moving a workspace between deployments. An exported workspace imports into an
/// empty deployment with its solutions, its catalogue, its policy and its retention, and its designs validate; the package holds no secret's value.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class WorkspaceExportTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task An_exported_workspace_imports_into_an_empty_deployment_and_its_designs_validate()
    {
        byte[] package;
        await using (var source = await ServerRig.CreateAsync(postgres))
        {
            await SolutionPackageTests.CatalogueAndSolutionAsync(source);
            (await source.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { tools = new { maxRisk = "StateChanging" } })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await source.SendAsync(HttpMethod.Put, "retention", ServerRig.Admin, new { runsDays = 30, sessionsDays = 60 })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await source.SendAsync(HttpMethod.Post, "package:export", ServerRig.Builder)).Response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "only an administrator moves a whole workspace");

            var (exported, operation) = await source.SendAsync(HttpMethod.Post, "package:export", ServerRig.Admin);
            exported.StatusCode.Should().Be(HttpStatusCode.Accepted, operation.ToString());
            operation.GetProperty("result").GetProperty("fileName").GetString().Should().Be("acme.prism-workspace.zip");
            package = Convert.FromBase64String(operation.GetProperty("result").GetProperty("blob").GetString()!);
        }

        var unpacked = SolutionPackageTests.Unpacked(package);
        unpacked.Should().NotContain(SolutionPackageTests.Marker, "a package never holds a secret's value");
        unpacked.Should().Contain("settings.json").And.Contain("\"maxRisk\": \"StateChanging\"");

        // A new deployment: its own database, with an empty workspace whose administrator adds the credentials the package names.
        await using var target = await ServerRig.CreateAsync(postgres);
        var blob = Convert.ToBase64String(package);
        var (refused, problem) = await target.SendAsync(HttpMethod.Post, "package:import", ServerRig.Admin, new { blob });
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, problem.ToString());
        var header = problem.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("field").GetString()!).Single(f => f != "credential:orders-key")["credential:".Length..];
        (await target.SendAsync(HttpMethod.Put, "tool-credentials/orders-key", ServerRig.Admin, new { kind = "bearer", value = "target" })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await target.SendAsync(HttpMethod.Put, $"secrets/{header}", ServerRig.Admin, new { value = "target" })).Response.IsSuccessStatusCode.Should().BeTrue();

        var (imported, operationView) = await target.SendAsync(HttpMethod.Post, "package:import", ServerRig.Admin, new { blob });
        imported.StatusCode.Should().Be(HttpStatusCode.Accepted, operationView.ToString());
        operationView.GetProperty("result").GetProperty("solutions").EnumerateArray().Select(s => s.GetString()).Should().Equal("support");

        foreach (var design in new[] { "assistant", "plain" })
        {
            var (validated, findings) = await target.SendAsync(HttpMethod.Post, $"solutions/support/designs/{design}/draft:validate", ServerRig.Admin, new { });
            validated.StatusCode.Should().Be(HttpStatusCode.OK, findings.ToString());
            findings.GetProperty("counts").GetProperty("error").GetInt32().Should().Be(0, $"{design}: {findings}");
        }

        var (_, policy) = await target.SendAsync(HttpMethod.Get, "policy", ServerRig.Admin);
        policy.GetProperty("policy").GetProperty("tools").GetProperty("maxRisk").GetString().Should().Be("StateChanging");
        var (_, retention) = await target.SendAsync(HttpMethod.Get, "retention", ServerRig.Admin);
        (retention.GetProperty("runsDays").GetInt32(), retention.GetProperty("sessionsDays").GetInt32()).Should().Be((30, 60));
        (await target.SendAsync(HttpMethod.Get, "tools/orders", ServerRig.Admin)).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await target.SendAsync(HttpMethod.Get, "prompts/greeting/versions/1", ServerRig.Admin)).Body.GetProperty("text").GetString().Should().Be("Greet the customer warmly.");
        Encoding.UTF8.GetString(package).Should().NotContain(SolutionPackageTests.Marker);
    }

    [Fact]
    public async Task A_refused_import_changes_nothing_whether_a_design_is_unreadable_or_the_settings_are_out_of_bounds()
    {
        byte[] package;
        await using (var source = await ServerRig.CreateAsync(postgres))
        {
            await SolutionPackageTests.CatalogueAndSolutionAsync(source);
            (await source.SendAsync(HttpMethod.Put, "policy", ServerRig.Admin, new { tools = new { maxRisk = "StateChanging" } })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
            (await source.SendAsync(HttpMethod.Put, "retention", ServerRig.Admin, new { runsDays = 30, sessionsDays = 60 })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
            var (_, operation) = await source.SendAsync(HttpMethod.Post, "package:export", ServerRig.Admin);
            package = Convert.FromBase64String(operation.GetProperty("result").GetProperty("blob").GetString()!);
        }

        // A target that has everything the package names, so that only what the test breaks refuses it.
        await using var target = await ServerRig.CreateAsync(postgres);
        var (unmapped, problem) = await target.SendAsync(HttpMethod.Post, "package:import", ServerRig.Admin, new { blob = Convert.ToBase64String(package) });
        unmapped.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, problem.ToString());
        var header = problem.GetProperty("errors").EnumerateArray().Select(e => e.GetProperty("field").GetString()!).Single(f => f != "credential:orders-key")["credential:".Length..];
        (await target.SendAsync(HttpMethod.Put, "tool-credentials/orders-key", ServerRig.Admin, new { kind = "bearer", value = "target" })).Response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await target.SendAsync(HttpMethod.Put, $"secrets/{header}", ServerRig.Admin, new { value = "target" })).Response.IsSuccessStatusCode.Should().BeTrue();
        var before = await StateAsync(target);

        // The last design of the package cannot be read: before, the settings and the catalogue were in by then, and the designs before it.
        var content = Prism.Studio.Design.Packages.PackageArchive.Read(package).Content!;
        var last = content.Manifest.Solutions[^1].Designs[^1];
        var unreadable = Repacked(content, last.Document, "{ \"kind\": \"nothing a canvas has\" }"u8.ToArray());
        var (refused, why) = await target.SendAsync(HttpMethod.Post, "package:import", ServerRig.Admin, new { blob = Convert.ToBase64String(unreadable) });
        refused.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, why.ToString());
        why.GetProperty("code").GetString().Should().Be(StudioErrors.DesignUnreadable);
        why.GetProperty("detail").GetString().Should().Contain(last.Slug);
        (await StateAsync(target)).Should().Be(before, "a package with a design that cannot be read is refused before anything is written");

        // The settings ask for more than the target deployment keeps: refused before the catalogue and the solutions, not after them.
        var settings = System.Text.Json.Nodes.JsonNode.Parse(content.Entries[content.Manifest.Settings!])!;
        settings["retention"]!["runsDays"] = 100_000;
        var greedy = Repacked(content, content.Manifest.Settings!, Encoding.UTF8.GetBytes(settings.ToJsonString()));
        var (bounded, bounds) = await target.SendAsync(HttpMethod.Post, "package:import", ServerRig.Admin, new { blob = Convert.ToBase64String(greedy) });
        bounded.StatusCode.Should().Be(HttpStatusCode.BadRequest, bounds.ToString());
        bounds.GetProperty("errors")[0].GetProperty("field").GetString().Should().Be("runsDays");
        (await StateAsync(target)).Should().Be(before, "settings the deployment refuses are refused before anything is written");

        // Nothing was left behind: the package as it was exported imports whole.
        var (imported, done) = await target.SendAsync(HttpMethod.Post, "package:import", ServerRig.Admin, new { blob = Convert.ToBase64String(package) });
        imported.StatusCode.Should().Be(HttpStatusCode.Accepted, done.ToString());
        (await StateAsync(target)).Should().NotBe(before);
    }

    // What an import changes, as its routes answer it: the solutions, the tools that are not built in, the prompts, the policy's version and the retention.
    private static async Task<string> StateAsync(ServerRig rig)
    {
        var (_, solutions) = await rig.SendAsync(HttpMethod.Get, "solutions", ServerRig.Admin);
        var (_, tools) = await rig.SendAsync(HttpMethod.Get, "tools", ServerRig.Admin);
        var (_, prompts) = await rig.SendAsync(HttpMethod.Get, "prompts", ServerRig.Admin);
        var (_, policy) = await rig.SendAsync(HttpMethod.Get, "policy", ServerRig.Admin);
        var (_, retention) = await rig.SendAsync(HttpMethod.Get, "retention", ServerRig.Admin);
        return string.Join("\n",
            "solutions: " + string.Join(",", solutions.GetProperty("items").EnumerateArray().Select(s => s.GetProperty("slug").GetString())),
            "tools: " + string.Join(",", tools.GetProperty("items").EnumerateArray().Where(t => !t.GetProperty("builtin").GetBoolean()).Select(t => t.GetProperty("slug").GetString())),
            "prompts: " + prompts,
            "policy: " + policy.GetProperty("version"),
            "retention: " + retention);
    }

    private static byte[] Repacked(Prism.Studio.Design.Packages.PackageContent content, string path, byte[] replacement)
    {
        var files = content.Entries.Where(e => e.Key != "manifest.json").ToDictionary(e => e.Key, e => e.Key == path ? replacement : e.Value);
        return Prism.Studio.Design.Packages.PackageArchive.Write(content.Manifest, files);
    }
}
