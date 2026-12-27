using System.Net;
using System.Text.Json;

namespace PrismRag.Cli.Tests;

/// <summary>
/// <c>admin status</c> against a scripted deployment: the state of a deployment as a platform administrator and as anyone
/// else sees it.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AdminStatusCommandsTests
{
    private static JsonElement Json(CliResult result)
    {
        result.ExitCode.Should().Be(0, result.Error);
        using var document = JsonDocument.Parse(result.Output);
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task Admin_status__shows_the_dependencies_hosts_and_queues_to_a_platform_administrator()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/system/info", """{"product":"Prism-RAG","version":"1.0.0","environment":"Production","roles":["api","worker"],"plugins":[{"id":"parsing.text","version":"1.0.0","status":"loaded","health":"healthy"}]}""")
            .Json("GET /api/v1/admin/status", """{"state":"degraded","dependencies":[{"name":"database","provider":"postgres","state":"healthy","description":"Answers."}],"hosts":[{"hostId":"api-1","kind":"api","version":"1.0.0","state":"up","lastSeenAt":"2026-12-06T10:00:00Z"}],"queues":[{"queue":"ingestion","ready":3,"leased":1,"delayed":0,"deadLettered":2}]}""");
        using var cli = await deployment.SignedInAsync();

        var result = await cli.RunAsync("admin status");

        result.ExitCode.Should().Be(0, result.Error);
        result.Output.Should().Contain($"Prism-RAG 1.0.0 (Production) at {ScriptedDeployment.Server}/; host roles: api, worker")
            .And.Contain("State: degraded").And.Contain("postgres").And.Contain("api-1").And.Contain("ingestion").And.Contain("parsing.text");
    }

    [Fact]
    public async Task Admin_status__tells_anyone_else_that_the_health_is_for_administrators()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/system/info", """{"product":"Prism-RAG","version":"1.0.0","environment":"Production","roles":["api"]}""")
            .Problem("GET /api/v1/admin/status", HttpStatusCode.Forbidden, "auth.forbidden", "Platform administrators only.");
        using var cli = await deployment.SignedInAsync();

        var table = await cli.RunAsync("admin status");
        var json = Json(await cli.RunAsync("admin status -o json"));

        table.ExitCode.Should().Be(0, table.Error);
        table.Error.Should().Contain("shown to platform administrators only");
        table.Output.Should().NotContain("State:");
        json.GetProperty("status").ValueKind.Should().Be(JsonValueKind.Null);
        json.GetProperty("roles").GetArrayLength().Should().Be(1);
    }
}
