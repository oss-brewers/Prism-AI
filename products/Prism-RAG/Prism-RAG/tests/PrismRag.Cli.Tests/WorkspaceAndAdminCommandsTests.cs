using System.Net;
using System.Text.Json;

namespace PrismRag.Cli.Tests;

/// <summary>
/// <c>workspace members</c> and <c>admin status</c> against a scripted deployment: the members of the workspace a profile
/// acts in, and the state of a deployment as a platform administrator and as anyone else sees it.
/// </summary>
[Trait("Category", "Unit")]
public sealed class WorkspaceAndAdminCommandsTests
{
    private const string Members = """[{"userId":"usr_1","email":"ops@example.com","displayName":"Ops","role":"owner"},{"userId":"usr_2","email":"priya@example.com","displayName":"Priya","role":"editor"}]""";

    private static JsonElement Json(CliResult result)
    {
        result.ExitCode.Should().Be(0, result.Error);
        using var document = JsonDocument.Parse(result.Output);
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task Workspace_members__act_in_the_personal_workspace__list_invite_and_remove_by_address()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/workspaces/ws_1/members", Members)
            .Json("POST /api/v1/workspaces/ws_1/invitations", """{"email":"new@example.com","role":"member"}""")
            .Json("DELETE /api/v1/workspaces/ws_1/members/usr_2", string.Empty);
        using var cli = await deployment.SignedInAsync();

        var table = await cli.RunAsync("workspace members list");
        var invited = await cli.RunAsync("workspace members invite --email new@example.com");
        var refused = await cli.RunAsync("workspace members remove priya@example.com");
        var removed = await cli.RunAsync("workspace members remove priya@example.com --yes");

        table.Output.Should().Contain("priya@example.com").And.Contain("editor");
        invited.Output.Should().Contain("Invited new@example.com as member; an email is on its way.");
        refused.ExitCode.Should().Be(2);
        refused.Error.Should().Contain("Pass --yes to remove the member without a prompt.");
        removed.Output.Should().Contain("Removed priya@example.com from the workspace.");
        deployment.Routes.Should().Contain("DELETE /api/v1/workspaces/ws_1/members/usr_2");
    }

    [Fact]
    public async Task Workspace_members__act_in_the_workspace_the_profile_uses__and_an_invitation_without_email_gives_its_link()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/workspaces", """[{"id":"ws_1","name":"Personal","role":"owner","isPersonal":true},{"id":"ws_2","name":"Team","role":"owner","isPersonal":false}]""")
            .Json("POST /api/v1/workspaces/ws_2/invitations", """{"email":"new@example.com","role":"editor","link":"https://rag.example.com/invitations/abc"}""");
        using var cli = await deployment.SignedInAsync();
        (await cli.RunAsync("workspace use Team")).ExitCode.Should().Be(0);

        var invited = await cli.RunAsync("workspace members invite --email new@example.com --role editor");

        invited.Output.Should().Contain("Invited new@example.com as editor. No email is sent by this deployment: pass them the link https://rag.example.com/invitations/abc");
        deployment.Requests.Last().Body.Should().Be("""{"email":"new@example.com","role":"editor"}""");
    }

    [Fact]
    public async Task Workspace_members__without_a_personal_workspace__say_to_try_again()
    {
        using var deployment = new ScriptedDeployment();
        using var cli = await deployment.SignedInAsync();
        deployment.Json("GET /api/v1/workspaces", "[]");

        var result = await cli.RunAsync("workspace members list");

        result.ExitCode.Should().Be(1);
        result.Error.Should().Contain("You have no personal workspace yet");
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
