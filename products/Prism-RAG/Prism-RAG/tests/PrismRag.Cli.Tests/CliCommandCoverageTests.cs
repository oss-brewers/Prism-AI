using System.CommandLine;
using System.Net;
using System.Text;
using System.Text.Json;

namespace PrismRag.Cli.Tests;

/// <summary>
/// FR-API-030 (WP-9.4): every command area of product document 05, section 9 and the operations interface of design
/// document 07, section 11 exists, with list, get, create and delete where they apply; every command takes
/// <c>--output json</c> and writes one JSON document with it; and the shells complete the commands.
/// </summary>
[Trait("Category", "Unit")]
public sealed class CliCommandCoverageTests
{
    /// <summary>The documented commands, each with the least it needs to parse.</summary>
    public static TheoryData<string> Documented { get; } = new(
        "auth login --server https://rag.example.com --api-key-stdin",
        "auth logout",
        "auth status",
        "workspace list",
        "workspace use personal",
        "workspace members list",
        "workspace members invite --email a@example.com --role editor",
        "workspace members remove a@example.com --yes",
        "provider catalog",
        "provider instance list",
        "provider instance add openai --name main --api-key-stdin",
        "provider instance check main",
        "provider instance remove main --yes",
        "provider models list main",
        "provider models enable main gpt-4o",
        "provider models disable main gpt-4o",
        "provider models add main my-model --capability chat --context-window 8192 --max-output-tokens 1024",
        "provider models remove main my-model --yes",
        "provider default get",
        "provider default set chat gpt-4o@main@openai",
        "provider default reset chat",
        "dataset list",
        "dataset create --name Handbook",
        "dataset get Handbook",
        "dataset update Handbook --name Policies",
        "dataset delete Handbook --yes",
        "dataset stats Handbook",
        "dataset reembed Handbook --model e@main@openai",
        "document list Handbook",
        "document upload Handbook leave.txt",
        "document parse Handbook doc_1",
        "document cancel Handbook doc_1",
        "document status Handbook doc_1",
        "document delete Handbook doc_1 --yes",
        "document download Handbook doc_1 --out leave.txt",
        "chunk list Handbook doc_1",
        "chunk get Handbook doc_1 chunk_1",
        "chunk update Handbook doc_1 chunk_1 --text Edited",
        "chunk delete Handbook doc_1 chunk_1 --yes",
        "retrieve What-is-leave --dataset Handbook --top-n 4 --keyword-weight 0.3 --threshold 0.1 --fusion rrf --trace",
        "assistant list",
        "assistant get Helper",
        "assistant create --name Helper --dataset Handbook",
        "assistant delete Helper --yes",
        "assistant ask Helper How long is annual leave?",
        "agent list",
        "agent get Support",
        "agent create --name Support --template customer-support",
        "agent delete Support --yes",
        "agent export Support --out support.json",
        "agent import support.json",
        "agent publish Support --notes first",
        "agent run Support Where is my order?",
        "agent runs list Support",
        "agent runs get Support run_1",
        "agent runs cancel Support run_1",
        "pipeline list",
        "pipeline get Contracts",
        "pipeline delete Contracts --yes",
        "pipeline export Contracts --out contracts.json",
        "pipeline import contracts.json",
        "pipeline publish Contracts",
        "pipeline test Contracts sample.pdf",
        "key list",
        "key create --name ci --scope datasets:read",
        "key revoke 0198c8f5-1b2c-7000-8000-000000000001 --yes",
        "source list",
        "model chat --model gpt-4o@main@openai Hello",
        "model embed one two",
        "model rerank --query leave first second",
        "model transcribe meeting.wav",
        "model speak Hello --out hello.mp3",
        "admin status",
        "admin bootstrap --server https://rag.example.com --code abc --email a@example.com --display-name Admin --password-stdin",
        "admin migrate --dry-run",
        "admin config explain",
        "admin users list --search priya",
        "admin users create --email p@example.com --display-name Priya --password-stdin",
        "admin users activate p@example.com",
        "admin users deactivate p@example.com",
        "admin users grant-admin p@example.com",
        "admin users revoke-admin p@example.com",
        "admin users delete p@example.com --yes",
        "admin workspaces list",
        "admin workspaces delete ws_1 --yes",
        "admin settings list",
        "admin settings get logging.level",
        "admin settings set logging.level Debug",
        "admin settings reset logging.level",
        "admin plugins list",
        "admin jobs list --queue ingestion",
        "admin jobs redrive dl_1",
        "admin jobs discard dl_1 --yes",
        "admin search migrate --target qdrant",
        "admin search verify --target qdrant",
        "admin search rebuild",
        "admin models install",
        "admin secrets rotate --yes",
        "admin diagnostics --out bundle.zip",
        "completion bash");

    private static CliEnvironment Environment => new()
    {
        Out = TextWriter.Null,
        Error = TextWriter.Null,
        In = TextReader.Null,
        ConfigurationDirectory = Path.GetTempPath(),
    };

    private static RootCommand Root => CommandTree.Build(Environment);

    [Theory]
    [MemberData(nameof(Documented))]
    public void Every_documented_command__exists_and_parses_with_output_json(string commandLine)
    {
        var parsed = Root.Parse([.. commandLine.Split(' '), "-o", "json"]);

        parsed.Errors.Should().BeEmpty("the command line {0} is documented", commandLine);
        parsed.CommandResult.Command.Action.Should().NotBeNull("the command does something: {0}", commandLine);
        parsed.GetValue(CommandTree.OutputOption).Should().Be(OutputFormat.Json);
    }

    [Theory]
    [InlineData("dataset", "list get create delete")]
    [InlineData("document", "list status upload delete")]
    [InlineData("chunk", "list get update delete")]
    [InlineData("assistant", "list get create delete")]
    [InlineData("agent", "list get create delete")]
    [InlineData("agent runs", "list get cancel")]
    [InlineData("pipeline", "list get import delete")]
    [InlineData("key", "list create revoke")]
    [InlineData("provider instance", "list add check remove")]
    [InlineData("provider models", "list add remove")]
    [InlineData("source", "list add remove")]
    [InlineData("workspace", "list use")]
    [InlineData("workspace members", "list invite remove")]
    [InlineData("admin users", "list create delete")]
    [InlineData("admin workspaces", "list delete")]
    [InlineData("admin settings", "list get set reset")]
    [InlineData("admin jobs", "list redrive discard")]
    public void Every_area__has_its_list_get_create_and_delete_where_they_apply(string area, string verbs)
    {
        var command = area.Split(' ').Aggregate((Command)Root, (parent, name) => parent.Subcommands.Should().ContainSingle(child => child.Name == name, "the area {0} exists", area).Which);

        command.Subcommands.Select(child => child.Name).Should().Contain(verbs.Split(' '));
    }

    [Fact]
    public void Every_command__takes_output_json()
    {
        var leaves = Leaves(Root, []).ToList();

        leaves.Should().HaveCountGreaterThan(90, "the documented areas are all there");
        foreach (var path in leaves)
        {
            var parsed = Root.Parse([.. path, "--output", "json"]);
            parsed.GetValue(CommandTree.OutputOption).Should().Be(OutputFormat.Json, string.Join(' ', path));
            parsed.Errors.Should().NotContain(error => error.Message.Contains("--output", StringComparison.Ordinal), string.Join(' ', path));
        }
    }

    [Fact]
    public async Task The_new_commands__write_one_json_document_with_output_json()
    {
        using var deployment = new StubDeployment();
        using var cli = new CliRunner(() => deployment);
        (await cli.RunAsync("auth login --server https://rag.example.com --api-key-stdin", "prismrag_placeholder")).ExitCode.Should().Be(0);

        foreach (var commandLine in new[]
        {
            "assistant list", "assistant get Helper", "agent list", "agent runs list Support", "pipeline list", "workspace members list",
            "admin users list", "admin workspaces list", "admin settings list", "admin settings get logging.level", "admin plugins list",
            "admin jobs list", "admin jobs redrive dl_1", "admin secrets rotate --yes", "admin status", "completion zsh",
        })
        {
            var result = await cli.RunAsync($"{commandLine} -o json");
            result.ExitCode.Should().Be(0, $"{commandLine}: {result.Error}");
            var parse = () => JsonDocument.Parse(result.Output).Dispose();
            parse.Should().NotThrow($"{commandLine} writes JSON: {result.Output}");
        }

        deployment.Requests.Should().Contain("POST /api/v1/admin/secrets/rotate").And.Contain("POST /api/v1/admin/jobs/dead-letters/dl_1/redrive");
    }

    [Fact]
    public async Task A_name__resolves_to_its_id_and_an_unknown_one_says_where_to_look()
    {
        using var deployment = new StubDeployment();
        using var cli = new CliRunner(() => deployment);
        (await cli.RunAsync("auth login --server https://rag.example.com --api-key-stdin", "prismrag_placeholder")).ExitCode.Should().Be(0);

        (await cli.RunAsync("assistant get helper")).Output.Should().Contain("asst_1");
        var unknown = await cli.RunAsync("agent get Nobody");
        unknown.ExitCode.Should().Be(1);
        unknown.Error.Should().Contain("There is no agent 'Nobody'").And.Contain("prism-rag agent list");
        (await cli.RunAsync("admin secrets rotate")).ExitCode.Should().Be(2, "rotating without a person asks for --yes");
        (await cli.RunAsync("admin users delete ops@example.com")).ExitCode.Should().Be(2, "deleting without a person asks for --yes");
    }

    [Theory]
    [InlineData("bash", "complete -o default -F _prismrag_complete prismrag")]
    [InlineData("zsh", "compdef _prismrag_complete prismrag")]
    [InlineData("fish", "complete -c prismrag")]
    [InlineData("pwsh", "Register-ArgumentCompleter -Native -CommandName prismrag")]
    public async Task Completion__writes_the_script_of_each_shell(string shell, string expected)
    {
        using var cli = new CliRunner();

        var result = await cli.RunAsync($"completion {shell}");

        result.ExitCode.Should().Be(0);
        result.Output.Should().Contain(expected).And.Contain("[suggest:");
        (await cli.RunAsync("completion tcsh")).ExitCode.Should().NotBe(0);
    }

    [Theory]
    [InlineData("prismrag ad", "admin")]
    [InlineData("prism-rag admin j", "jobs")]
    [InlineData("prism-rag agent runs c", "cancel")]
    [InlineData("prism-rag assistant a", "ask")]
    [InlineData("prism-rag completion p", "pwsh")]
    public async Task The_suggest_directive__completes_the_word_at_the_cursor(string line, string expected)
    {
        using var output = new StringWriter();
        var environment = new CliEnvironment { Out = output, Error = TextWriter.Null, In = TextReader.Null, ConfigurationDirectory = Path.GetTempPath() };

        await CommandTree.RunAsync([$"[suggest:{line.Length}]", line], environment, TestContext.Current.CancellationToken);

        output.ToString().Split('\n', StringSplitOptions.TrimEntries).Should().Contain(expected);
    }

    private static IEnumerable<string[]> Leaves(Command command, string[] path)
    {
        if (command.Subcommands.Count == 0)
        {
            yield return path;
            yield break;
        }

        foreach (var child in command.Subcommands)
        {
            foreach (var leaf in Leaves(child, [.. path, child.Name]))
            {
                yield return leaf;
            }
        }
    }

    /// <summary>A deployment that answers each route the commands above call with a small document of its shape.</summary>
    private sealed class StubDeployment : HttpMessageHandler
    {
        private static readonly Dictionary<string, string> _answers = new(StringComparer.Ordinal)
        {
            ["GET /api/v1/me"] = """{"id":"usr_1","email":"ops@example.com","displayName":"Ops","isPlatformAdmin":true}""",
            ["GET /api/v1/assistants"] = """{"items":[{"id":"asst_1","name":"Helper","chatModel":"c@main@openai","datasets":["ds_1"]}],"nextCursor":null}""",
            ["GET /api/v1/assistants/asst_1"] = """{"id":"asst_1","name":"Helper","chatModel":"c@main@openai","datasets":["ds_1"]}""",
            ["GET /api/v1/agents"] = """{"items":[{"id":"agt_1","name":"Support","publishedVersion":2,"sharingScope":"private","tags":["help"]}],"nextCursor":null}""",
            ["GET /api/v1/agents/agt_1/runs"] = """{"items":[{"id":"run_1","status":"completed","mode":"published","steps":3,"createdAt":"2026-12-06T10:00:00Z"}],"nextCursor":null}""",
            ["GET /api/v1/pipelines"] = """[{"id":"pl_1","name":"Contracts","kind":"ingestion","latestVersion":1}]""",
            ["GET /api/v1/workspaces"] = """[{"id":"ws_1","name":"Personal","role":"owner","isPersonal":true}]""",
            ["GET /api/v1/workspaces/ws_1/members"] = """[{"userId":"usr_1","email":"ops@example.com","displayName":"Ops","role":"owner","joinedAt":"2026-12-06T10:00:00Z"}]""",
            ["GET /api/v1/admin/users"] = """{"items":[{"id":"usr_1","email":"ops@example.com","displayName":"Ops","status":"active","isPlatformAdmin":true}],"nextCursor":null}""",
            ["GET /api/v1/admin/workspaces"] = """{"items":[{"id":"ws_1","name":"Personal","ownerEmail":"ops@example.com","memberCount":1}],"nextCursor":null}""",
            ["GET /api/v1/admin/settings"] = """[{"name":"logging.level","description":"The log level.","scope":"platform","default":"Information","value":null,"group":"Logging","type":"string","choices":[]}]""",
            ["GET /api/v1/admin/plugins"] = """[{"id":"parsing.text","version":"1.0.0","kind":"parser","status":"loaded","health":"healthy","configuration":"valid"}]""",
            ["GET /api/v1/admin/jobs/dead-letters"] = """{"supported":true,"items":[{"id":"dl_1","queue":"ingestion","jobType":"ingest","attempts":5,"deadAt":"2026-12-06T10:00:00Z","error":"The parser crashed."}],"nextCursor":null}""",
            ["POST /api/v1/admin/jobs/dead-letters/dl_1/redrive"] = string.Empty,
            ["POST /api/v1/admin/secrets/rotate"] = string.Empty,
            ["GET /api/v1/system/info"] = """{"product":"Prism-RAG","version":"0.1.0","environment":"Production","roles":["api"],"plugins":[]}""",
            ["GET /api/v1/admin/status"] = """{"at":"2026-12-06T10:00:00Z","state":"healthy","dependencies":[],"hosts":[],"queues":[],"active":[],"providers":[]}""",
        };

        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var key = $"{request.Method} {request.RequestUri!.AbsolutePath}";
            Requests.Add(key);
            var response = _answers.TryGetValue(key, out var body)
                ? new HttpResponseMessage(body.Length == 0 ? HttpStatusCode.NoContent : HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"title":"Not found.","status":404,"code":"test.not_found"}""", Encoding.UTF8, "application/problem+json") };
            return Task.FromResult(response);
        }
    }
}
