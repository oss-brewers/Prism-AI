using System.Net;
using System.Text.Json;

namespace PrismRag.Cli.Tests;

/// <summary>
/// <c>assistant</c>, <c>workspace members</c> and <c>admin status</c> against a scripted deployment: the streamed
/// answer with its progress and sources, the members of the workspace a profile acts in, and the state of a
/// deployment as a platform administrator and as anyone else sees it.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AssistantAndWorkspaceCommandsTests
{
    private const string Assistants = """{"items":[{"id":"asst_1","name":"Helper","chatModel":"c@main@openai","datasets":["ds_1","ds_2"]},{"id":"asst_2","name":"Bare","chatModel":"c@main@openai"}]}""";

    private const string Datasets = """{"items":[{"id":"ds_1","name":"Handbook","stats":{"documents":1,"chunks":2}},{"id":"ds_2","name":"Policies","stats":{"documents":0,"chunks":0}}]}""";

    private const string Members = """[{"userId":"usr_1","email":"ops@example.com","displayName":"Ops","role":"owner"},{"userId":"usr_2","email":"priya@example.com","displayName":"Priya","role":"editor"}]""";

    private static JsonElement Json(CliResult result)
    {
        result.ExitCode.Should().Be(0, result.Error);
        using var document = JsonDocument.Parse(result.Output);
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task Assistant_list_get_and_create__resolve_the_datasets_by_name()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/assistants", Assistants)
            .Json("GET /api/v1/assistants/asst_1", """{"id":"asst_1","name":"Helper","chatModel":"c@main@openai","datasets":["ds_1",{"id":"ds_2"}]}""")
            .Json("GET /api/v1/datasets", Datasets)
            .Json("POST /api/v1/assistants", """{"id":"asst_3","name":"Policy helper"}""", HttpStatusCode.Created);
        using var cli = await deployment.SignedInAsync();

        var table = await cli.RunAsync("assistant list");
        var shown = await cli.RunAsync("assistant get Helper");
        var created = await cli.RunAsync("assistant create --name Policy --dataset Handbook --dataset ds_2 --description Answers --chat-model c@main@openai --system-prompt Be-brief");

        table.Output.Should().Contain("asst_1").And.Contain("2").And.Contain("Bare");
        shown.Output.Should().Contain("Helper (asst_1)").And.Contain("chat model  c@main@openai").And.Contain("datasets    ds_1, ds_2");
        created.Output.Should().Contain("Created the assistant Policy helper (asst_3).");
        deployment.Requests.Last().Body.Should().Be("""{"name":"Policy","datasets":["ds_1","ds_2"],"description":"Answers","chatModel":"c@main@openai","systemPrompt":"Be-brief"}""");
    }

    [Fact]
    public async Task Assistant_delete__needs_yes()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/assistants", Assistants)
            .Json("DELETE /api/v1/assistants/asst_2", string.Empty);
        using var cli = await deployment.SignedInAsync();

        var refused = await cli.RunAsync("assistant delete Bare");
        var deleted = await cli.RunAsync("assistant delete Bare --yes -o json");

        refused.ExitCode.Should().Be(2);
        Json(deleted).GetProperty("id").GetString().Should().Be("asst_2");
        deployment.Routes.Should().ContainSingle(route => route.StartsWith("DELETE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Assistant_ask__streams_the_answer_and_its_progress__then_tells_the_conversation_and_its_sources()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/assistants", Assistants)
            .Events(
                "POST /api/v1/assistants/asst_1/completions",
                ("message.started", """{"conversation":"cnv_1","message":"msg_1"}"""),
                ("progress", """{"note":"Searching the handbook"}"""),
                ("progress", "{}"),
                ("content.delta", """{"text":"Annual leave "}"""),
                ("content.delta", """{"text":"is 25 days."}"""),
                ("citations", """{"citations":[{"id":"c1"},{"id":"c2"}]}"""),
                ("message.completed", """{"finishReason":"stop"}"""));
        using var cli = await deployment.SignedInAsync();

        var result = await cli.RunAsync("assistant ask Helper --conversation cnv_1 --mode agentic How long is annual leave?");

        result.ExitCode.Should().Be(0, result.Error);
        result.Output.Should().Be($"Annual leave is 25 days.{Environment.NewLine}");
        result.Error.Should().Contain("Searching the handbook").And.Contain("progress").And.Contain("Conversation cnv_1; 2 citation(s). Continue it with --conversation cnv_1.");
        using var sent = JsonDocument.Parse(deployment.Requests.Last().Body);
        sent.RootElement.GetProperty("question").GetString().Should().Be("How long is annual leave?");
        sent.RootElement.GetProperty("conversation").GetString().Should().Be("cnv_1");
        sent.RootElement.GetProperty("mode").GetString().Should().Be("agentic");
    }

    [Fact]
    public async Task Assistant_ask_as_json__gathers_the_answer__and_an_error_ends_with_exit_one()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/assistants", Assistants)
            .Events(
                "POST /api/v1/assistants/asst_1/completions",
                ("message.started", """{"conversation":"cnv_2","message":"msg_2"}"""),
                ("progress", """{"text":"Thinking"}"""),
                ("content.delta", """{"text":"Ten days."}"""),
                ("message.completed", """{"finishReason":"stop"}"""))
            .Events(
                "POST /api/v1/assistants/asst_2/completions",
                ("content.delta", """{"text":"Half"}"""),
                ("error", """{"code":"model.unavailable","detail":"The model is down."}"""));
        using var cli = await deployment.SignedInAsync();

        var answered = Json(await cli.RunAsync("assistant ask Helper -o json", "From standard input"));
        var failed = await cli.RunAsync("assistant ask Bare Hello");
        var nothing = await cli.RunAsync("assistant ask Helper", " ");

        answered.GetProperty("conversation").GetString().Should().Be("cnv_2");
        answered.GetProperty("message").GetString().Should().Be("msg_2");
        answered.GetProperty("answer").GetString().Should().Be("Ten days.");
        answered.GetProperty("finishReason").GetString().Should().Be("stop");
        answered.GetProperty("events").GetArrayLength().Should().Be(4);
        failed.ExitCode.Should().Be(1);
        failed.Output.Should().Be($"Half{Environment.NewLine}");
        failed.Error.Should().Contain("The answer stopped: The model is down. (model.unavailable)");
        nothing.ExitCode.Should().Be(2);
        nothing.Error.Should().Contain("Give a question");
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
