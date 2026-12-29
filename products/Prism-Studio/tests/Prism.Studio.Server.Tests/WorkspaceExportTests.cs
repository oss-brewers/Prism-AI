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
}
