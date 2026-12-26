using System.Net;
using System.Text.Json;

namespace PrismRag.Cli.Tests;

/// <summary>
/// <c>agent</c> and <c>pipeline</c> (WP-9.4) against a scripted deployment: names resolved to ids, exports written and
/// read back, imports that report what is missing, published versions, streamed runs and tests, and what is refused.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AgentAndPipelineCommandsTests : IDisposable
{
    private const string Agents = """{"items":[{"id":"agt_1","name":"Support","publishedVersion":2,"sharingScope":"workspace","tags":["help","orders"]},{"id":"agt_2","name":"Draft","publishedVersion":null,"sharingScope":"private","tags":[]}],"nextCursor":null}""";

    private const string Pipelines = """[{"id":"pl_1","name":"Contracts","kind":"ingestion","latestVersion":1},{"id":"pl_2","name":"Scratch","kind":"ingestion","latestVersion":null}]""";

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("prismrag-agents-");

    public void Dispose() => _folder.Delete(recursive: true);

    private static JsonElement Json(CliResult result)
    {
        result.ExitCode.Should().Be(0, result.Error);
        using var document = JsonDocument.Parse(result.Output);
        return document.RootElement.Clone();
    }

    private static string Envelope(string run, string? node = null, string? text = null) =>
        JsonSerializer.Serialize(new { run, nodeId = node, data = new { text } });

    [Fact]
    public async Task Agent_list_and_get__show_the_published_version_or_draft_only__and_the_tags()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/agents", Agents)
            .Json("GET /api/v1/agents/agt_1", """{"id":"agt_1","name":"Support","publishedVersion":2,"sharingScope":"workspace"}""")
            .Json("GET /api/v1/agents/agt_2", """{"id":"agt_2","name":"Draft","sharingScope":"private"}""");
        using var cli = await deployment.SignedInAsync();

        var table = await cli.RunAsync("agent list --tag help");
        var published = await cli.RunAsync("agent get support");
        var draft = await cli.RunAsync("agent get agt_2");

        table.Output.Should().Contain("v2").And.Contain("draft only").And.Contain("help, orders");
        deployment.Requests.First().Query.Should().Be("?limit=200&tag=help");
        published.Output.Should().Contain("Support (agt_1): version 2 published, shared with workspace.");
        draft.Output.Should().Contain("Draft (agt_2): not published, shared with private.");
    }

    [Fact]
    public async Task Agent_create_and_publish__send_what_was_given__and_delete_needs_yes()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/agents", Agents)
            .Json("POST /api/v1/agents", """{"id":"agt_3","name":"Helper"}""", HttpStatusCode.Created)
            .Json("POST /api/v1/agents/agt_1:publish", """{"number":3}""")
            .Json("DELETE /api/v1/agents/agt_1", string.Empty);
        using var cli = await deployment.SignedInAsync();

        var created = await cli.RunAsync("agent create --name Helper --description Helps --template customer-support");
        var publishedVersion = await cli.RunAsync("agent publish Support --notes first");
        var refused = await cli.RunAsync("agent delete Support");
        var deleted = await cli.RunAsync("agent delete Support --yes");

        created.Output.Should().Contain("Created the agent Helper (agt_3).");
        deployment.Requests.Single(request => request.Route == "POST /api/v1/agents").Body.Should().Be("""{"name":"Helper","description":"Helps","template":"customer-support"}""");
        publishedVersion.Output.Should().Contain("Published version 3 of the agent agt_1.");
        deployment.Requests.Single(request => request.Path.EndsWith(":publish", StringComparison.Ordinal)).Body.Should().Be("""{"notes":"first"}""");
        refused.ExitCode.Should().Be(2);
        refused.Error.Should().Contain("--yes");
        deleted.Output.Should().Contain("Deleted the agent agt_1.");
    }

    [Fact]
    public async Task Agent_export__writes_to_standard_output_or_a_file__and_import_reads_it_back_with_what_is_missing()
    {
        var file = Path.Combine(_folder.FullName, "support.json");
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/agents", Agents)
            .Json("GET /api/v1/agents/agt_1:export", """{"name":"Support","canvas":{"nodes":[]}}""")
            .Json("POST /api/v1/agents:import", """{"agent":{"id":"agt_9","name":"Support"},"missing":[{"name":"Handbook"},{"id":"tool_7"}]}""");
        using var cli = await deployment.SignedInAsync();

        var printed = Json(await cli.RunAsync("agent export Support"));
        var written = await cli.RunAsync($"agent export Support --out {file}");
        var imported = await cli.RunAsync($"agent import {file}");

        printed.GetProperty("name").GetString().Should().Be("Support");
        written.Output.Should().Contain($"Wrote Support to {file}.");
        imported.Output.Should().Contain("Imported the agent Support (agt_9); 2 resource(s) it refers to are missing here: Handbook, tool_7.");
        using var sent = JsonDocument.Parse(deployment.Requests.Last().Body);
        sent.RootElement.GetProperty("canvas").ValueKind.Should().Be(JsonValueKind.Object, "the file is sent as it was written");
    }

    [Fact]
    public async Task An_import__refuses_a_file_that_is_not_there_or_not_json__before_any_call()
    {
        var notJson = Path.Combine(_folder.FullName, "broken.json");
        await File.WriteAllTextAsync(notJson, "{ not json", TestContext.Current.CancellationToken);
        using var deployment = new ScriptedDeployment();
        using var cli = await deployment.SignedInAsync();

        var missing = await cli.RunAsync($"agent import {Path.Combine(_folder.FullName, "absent.json")}");
        var broken = await cli.RunAsync($"pipeline import {notJson}");

        missing.ExitCode.Should().Be(2);
        missing.Error.Should().Contain("There is no file");
        broken.ExitCode.Should().Be(2);
        broken.Error.Should().Contain("is not JSON");
        deployment.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Agent_run__streams_the_answer__tells_the_steps__and_ends_with_the_trace_command()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/agents", Agents)
            .Events(
                "POST /api/v1/agents/agt_1/runs",
                ("run.started", Envelope("run_1")),
                ("node.started", Envelope("run_1", "begin")),
                ("tool.started", Envelope("run_1", "search")),
                ("content.delta", Envelope("run_1", "answer", "Your order ")),
                ("content.delta", Envelope("run_1", "answer", "ships today.")),
                ("run.completed", Envelope("run_1")));
        using var cli = await deployment.SignedInAsync();

        var result = await cli.RunAsync("agent run Support Where is my order?");

        result.ExitCode.Should().Be(0, result.Error);
        result.Output.Should().StartWith("Your order ships today.");
        result.Error.Should().Contain("node.started begin").And.Contain("tool.started search").And.Contain("Run run_1: run.completed. Its trace: prism-rag agent runs get agt_1 run_1");
        using var sent = JsonDocument.Parse(deployment.Requests.Last().Body);
        sent.RootElement.GetProperty("query").GetString().Should().Be("Where is my order?");
    }

    [Fact]
    public async Task Agent_run_as_json__with_inputs_a_session_and_the_draft__reports_a_failed_run_with_exit_one()
    {
        var session = Guid.Parse("0198c8f5-1b2c-7000-8000-000000000042");
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/agents", Agents)
            .Events(
                "POST /api/v1/agents/agt_2/runs",
                ("run.started", Envelope("run_2")),
                ("content.delta", Envelope("run_2", "answer", "Partial")),
                ("run.failed", Envelope("run_2")));
        using var cli = await deployment.SignedInAsync();

        var result = await cli.RunAsync($"agent run Draft --input order=42 --input region=eu --session {session} --test -o json");

        result.ExitCode.Should().Be(1);
        using var output = JsonDocument.Parse(result.Output);
        output.RootElement.GetProperty("run").GetString().Should().Be("run_2");
        output.RootElement.GetProperty("status").GetString().Should().Be("run.failed");
        output.RootElement.GetProperty("answer").GetString().Should().Be("Partial");
        output.RootElement.GetProperty("events").GetArrayLength().Should().Be(3);
        using var sent = JsonDocument.Parse(deployment.Requests.Last().Body);
        sent.RootElement.GetProperty("inputs").GetProperty("order").GetString().Should().Be("42");
        sent.RootElement.GetProperty("mode").GetString().Should().Be("test");
        sent.RootElement.GetProperty("session").GetString().Should().Be(session.ToString());
    }

    [Theory]
    [InlineData("agent run Support --input order")]
    [InlineData("agent run Support --input =42")]
    public async Task Agent_run__refuses_an_input_that_is_not_name_value(string commandLine)
    {
        using var deployment = new ScriptedDeployment();
        using var cli = await deployment.SignedInAsync();

        var result = await cli.RunAsync(commandLine);

        result.ExitCode.Should().Be(2);
        result.Error.Should().Contain("Give --input as name=value");
        deployment.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task Agent_runs__list_get_and_cancel_by_the_agent_name()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/agents", Agents)
            .Json("GET /api/v1/agents/agt_1/runs", """{"items":[{"id":"run_1","status":"failed","mode":"published","steps":3,"createdAt":"2026-12-06T10:00:00Z"}]}""")
            .Json("GET /api/v1/agents/agt_1/runs/run_1", """{"id":"run_1","status":"succeeded","steps":4,"content":"It ships today."}""")
            .Json("GET /api/v1/agents/agt_1/runs/run_2", """{"id":"run_2","status":"running","steps":1}""")
            .Json("POST /api/v1/agents/agt_1/runs/run_2:cancel", """{"id":"run_2","status":"cancelling"}""");
        using var cli = await deployment.SignedInAsync();

        var listed = await cli.RunAsync("agent runs list Support --status failed");
        var finished = await cli.RunAsync("agent runs get Support run_1");
        var running = await cli.RunAsync("agent runs get Support run_2");
        var cancelled = await cli.RunAsync("agent runs cancel Support run_2");

        listed.Output.Should().Contain("run_1").And.Contain("published").And.Contain("2026-12-06T10:00:00Z");
        deployment.Requests[1].Query.Should().Be("?limit=200&status=failed");
        finished.Output.Should().Contain("run_1: succeeded, 4 steps").And.Contain("It ships today.");
        running.Output.Trim().Should().Be("run_2: running, 1 steps");
        cancelled.Output.Should().Contain("Asked to cancel the run run_2.");
    }

    [Fact]
    public async Task Pipeline_list_get_publish_and_delete__by_name()
    {
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/pipelines", Pipelines)
            .Json("GET /api/v1/pipelines/pl_1", """{"id":"pl_1","name":"Contracts","latestVersion":1}""")
            .Json("GET /api/v1/pipelines/pl_2", """{"id":"pl_2","name":"Scratch"}""")
            .Json("POST /api/v1/pipelines/pl_2:publish", """{"number":1}""")
            .Json("DELETE /api/v1/pipelines/pl_2", string.Empty);
        using var cli = await deployment.SignedInAsync();

        var table = await cli.RunAsync("pipeline list");
        var published = await cli.RunAsync("pipeline get contracts");
        var draft = await cli.RunAsync("pipeline get Scratch");
        var version = await cli.RunAsync("pipeline publish Scratch --notes first");
        var refused = await cli.RunAsync("pipeline delete Scratch");
        var deleted = await cli.RunAsync("pipeline delete Scratch --yes");
        var unknown = await cli.RunAsync("pipeline get Nothing");

        table.Output.Should().Contain("Contracts").And.Contain("draft only");
        published.Output.Should().Contain("Contracts (pl_1): version 1 published.");
        draft.Output.Should().Contain("Scratch (pl_2): not published.");
        version.Output.Should().Contain("Published version 1 of the pipeline pl_2.");
        refused.ExitCode.Should().Be(2);
        deleted.Output.Should().Contain("Deleted the pipeline pl_2.");
        unknown.ExitCode.Should().Be(1);
        unknown.Error.Should().Contain("There is no pipeline 'Nothing' here; see prism-rag pipeline list.");
    }

    [Fact]
    public async Task Pipeline_export_of_a_version__and_import__report_the_missing_models()
    {
        var file = Path.Combine(_folder.FullName, "contracts.json");
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/pipelines", Pipelines)
            .Json("GET /api/v1/pipelines/pl_1/export?version=1", """{"name":"Contracts","nodes":[]}""")
            .Json("POST /api/v1/pipelines/import", """{"pipeline":{"id":"pl_7","name":"Contracts"},"missing":[]}""");
        using var cli = await deployment.SignedInAsync();

        var written = await cli.RunAsync($"pipeline export Contracts --version 1 --out {file}");
        var imported = await cli.RunAsync($"pipeline import {file}");
        deployment.Json("POST /api/v1/pipelines/import", """{"pipeline":{"id":"pl_8","name":"Contracts"},"missing":[{"model":"e@main@openai"}]}""");
        var lacking = await cli.RunAsync($"pipeline import {file}");

        written.Output.Should().Contain($"Wrote Contracts to {file}.");
        imported.Output.Should().Contain("Imported the pipeline Contracts (pl_7).");
        lacking.Output.Should().Contain("Imported the pipeline Contracts (pl_8); 1 model(s) it names are missing here.");
    }

    [Fact]
    public async Task Pipeline_test__streams_each_step__and_a_failed_node_ends_with_exit_one()
    {
        var sample = Path.Combine(_folder.FullName, "sample.txt");
        await File.WriteAllTextAsync(sample, "Annual leave is 25 days.", TestContext.Current.CancellationToken);
        using var deployment = new ScriptedDeployment()
            .Json("GET /api/v1/pipelines", Pipelines)
            .Events("POST /api/v1/pipelines/pl_1:test", ("node.started", """{"nodeId":"parse"}"""), ("node.completed", """{"nodeId":"parse"}"""), ("test.completed", string.Empty))
            .Events("POST /api/v1/pipelines/pl_2:test", ("node.started", """{"nodeId":"chunk"}"""), ("node.failed", """{"nodeId":"chunk"}"""));
        using var cli = await deployment.SignedInAsync();

        var passed = await cli.RunAsync($"pipeline test Contracts {sample} --version 1");
        var failed = await cli.RunAsync($"pipeline test Scratch {sample}");
        var json = await cli.RunAsync($"pipeline test Contracts {sample} -o json");
        var missing = await cli.RunAsync($"pipeline test Contracts {Path.Combine(_folder.FullName, "absent.txt")}");

        passed.ExitCode.Should().Be(0, passed.Error);
        passed.Error.Should().Contain("node.started parse").And.Contain("node.completed parse");
        passed.Output.Should().Contain("The test ran 3 step(s).");
        deployment.Requests.Single(request => request.Path == "/api/v1/pipelines/pl_1:test" && request.Query.Contains("version", StringComparison.Ordinal)).Query.Should().Be("?name=sample.txt&version=1");
        failed.ExitCode.Should().Be(1);
        failed.Output.Should().Contain("The test failed; see the events above.");
        failed.Error.Should().Contain("node.failed chunk");
        json.ExitCode.Should().Be(0);
        Json(json).GetArrayLength().Should().Be(3);
        json.Error.Should().BeEmpty("the steps are told to a person only");
        missing.ExitCode.Should().Be(2);
    }
}
