using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Prism.Studio.Cli;
using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests;

/// <summary>T12.1: the command line <c>prism-studio</c> against the end-to-end host: each command with its exit code, and a delivery pipeline's
/// sequence (validate, publish, evaluate, set live) as one script, with the key from the environment and JSON output.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "E2E")]
public sealed class CliTests(PostgreSqlFixture postgres) : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("prism-studio-cli-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private async Task<(int Exit, string Out, string Error)> RunAsync(HostProcess? host, IReadOnlyDictionary<string, string>? variables, string? input, params string[] args)
    {
        var all = new Dictionary<string, string>(StringComparer.Ordinal);
        if (host is not null)
        {
            all[CliEnvironment.ServerVariable] = host.Address.ToString();
            all[CliEnvironment.WorkspaceVariable] = "acme";
            all[CliEnvironment.KeyVariable] = HandPublishedAgentTests.MemberKey;
        }

        foreach (var (name, value) in variables ?? new Dictionary<string, string>())
        {
            if (value.Length == 0)
            {
                all.Remove(name);
            }
            else
            {
                all[name] = value;
            }
        }

        using var output = new StringWriter();
        using var error = new StringWriter();
        var environment = new CliEnvironment
        {
            Out = output,
            Error = error,
            In = new StringReader(input ?? string.Empty),
            ConfigurationDirectory = Path.Combine(_folder, "config"),
            WorkingDirectory = _folder,
            Variables = all,
            PollInterval = TimeSpan.FromMilliseconds(200),
        };
        var exit = await CommandTree.RunAsync(args, environment, Ct);
        return (exit, output.ToString(), error.ToString());
    }

    private static async Task<JsonElement> SendAsync(HostProcess host, HttpMethod method, string path, object? body)
    {
        using var client = new HttpClient { BaseAddress = host.Address, Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", HandPublishedAgentTests.MemberKey);
        using var request = new HttpRequestMessage(method, new Uri("/api/v1/workspaces/acme/" + path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        ((int)response.StatusCode).Should().BeLessThan(300, $"{method} {path}: {text}");
        return text.Length > 0 && text[0] is '{' or '[' ? JsonElement.Parse(text) : default;
    }

    private static async Task DesignAsync(HostProcess host, string solution, string design, object document, string kind = "agent")
    {
        await SendAsync(host, HttpMethod.Post, $"solutions/{solution}/designs", new { slug = design, name = design, kind });
        var draft = await SendAsync(host, HttpMethod.Get, $"solutions/{solution}/designs/{design}/draft", null);
        await SendAsync(host, HttpMethod.Put, $"solutions/{solution}/designs/{design}/draft", new { baseHash = draft.GetProperty("documentHash").GetString(), document });
    }

    private static object Broken() => new
    {
        schemaVersion = "2.0",
        kind = "agent",
        nodes = new object[] { new { id = "agent", type = "agent", config = new { instructions = "Help." } } },
        edges = Array.Empty<object>(),
    };

    [Fact]
    public async Task Each_command_runs_against_the_end_to_end_host_with_its_exit_code()
    {
        var (host, model, owner) = await ClientLibraryTests.StartAsync(postgres);
        await using var _host = host;
        await using var _model = model;
        var none = new Dictionary<string, string> { [CliEnvironment.KeyVariable] = string.Empty, [CliEnvironment.ServerVariable] = string.Empty, [CliEnvironment.WorkspaceVariable] = string.Empty };

        // login: a key from standard input, checked by the deployment and kept in the profile, which later commands use without the environment.
        (await RunAsync(null, none, "wrong-key-0123456789abcdef", "login", "--server", host.Address.ToString(), "--workspace", "acme", "--api-key-stdin")).Exit.Should().Be(3);
        var login = await RunAsync(null, none, HandPublishedAgentTests.MemberKey, "login", "--server", host.Address.ToString(), "--workspace", "acme", "--api-key-stdin");
        login.Exit.Should().Be(0, login.Error);
        File.ReadAllText(Path.Combine(_folder, "config", "profiles.json")).Should().Contain("acme");

        await SendAsync(host, HttpMethod.Post, "solutions", new { slug = "support", name = "Support" });
        await DesignAsync(host, "support", "helper", ClientLibraryTests.Agent("Answer briefly."));
        await DesignAsync(host, "support", "broken", Broken());

        // design validate: 0 without an error, 4 with one; a design that is not <solution>/<design> is a usage error.
        var valid = await RunAsync(null, none, null, "design", "validate", "support/helper", "--output", "json");
        valid.Exit.Should().Be(0, valid.Out + valid.Error);
        JsonElement.Parse(valid.Out).GetProperty("counts").GetProperty("error").GetInt32().Should().Be(0);
        var invalid = await RunAsync(host, null, null, "design", "validate", "support/broken");
        invalid.Exit.Should().Be(4, invalid.Out + invalid.Error);
        invalid.Out.Should().Contain("error");
        (await RunAsync(host, null, null, "design", "validate", "helper")).Exit.Should().Be(2);
        (await RunAsync(null, none, null, "design", "validate", "support/helper", "--profile", "nobody")).Exit.Should().Be(3, "a profile that does not exist has no deployment");

        // design publish, release create, app set-live.
        var published = await RunAsync(host, null, null, "design", "publish", "support/helper", "--notes", "From the command line.", "-o", "json");
        published.Exit.Should().Be(0, published.Error);
        JsonElement.Parse(published.Out).GetProperty("version").GetProperty("number").GetInt32().Should().Be(1);
        (await RunAsync(host, null, null, "design", "publish", "support/broken")).Exit.Should().Be(4, "a design with errors does not publish");
        await DesignAsync(host, "support", "second", ClientLibraryTests.Agent("Answer at length."));
        var released = await RunAsync(host, null, null, "release", "create", "support", "--design", "second", "--notes", "Together.");
        released.Exit.Should().Be(0, released.Error);
        await SendAsync(host, HttpMethod.Post, "apps", new { slug = "help", name = "Help", kind = "api", design = "support/helper" });
        var live = await RunAsync(host, null, null, "app", "set-live", "help", "--version", "1", "--reason", "First.");
        live.Exit.Should().Be(0, live.Error);
        (await RunAsync(host, null, null, "app", "set-live", "help", "--version", "9")).Exit.Should().Be(1, "a version that does not exist is refused");

        // solution export and import: a file, then drafts under another slug.
        var exported = await RunAsync(host, null, null, "solution", "export", "support", "--file", "support.zip", "-o", "json");
        exported.Exit.Should().Be(0, exported.Error);
        File.Exists(Path.Combine(_folder, "support.zip")).Should().BeTrue();
        JsonElement.Parse(exported.Out).GetProperty("requires").GetProperty("models").EnumerateArray().Select(m => m.GetString()).Should().Contain("default:chat");
        var imported = await RunAsync(host, null, null, "solution", "import", "support.zip", "--solution", "support-copy", "--name", "Support copy", "--map", "model.default:chat=default:chat", "-o", "json");
        imported.Exit.Should().Be(0, imported.Error);
        JsonElement.Parse(imported.Out).GetProperty("designs").GetArrayLength().Should().Be(3);
        (await RunAsync(host, null, null, "solution", "import", "support.zip", "--solution", "support-copy-2", "--map", "credential=nothing")).Exit.Should().Be(2);
        (await RunAsync(host, null, null, "solution", "import", "nowhere.zip")).Exit.Should().Be(2);
        var unmapped = await RunAsync(host, null, null, "solution", "import", "support.zip", "--solution", "support-copy-3", "--map", "model.default:chat=route:nowhere");
        unmapped.Exit.Should().Be(4, unmapped.Out + unmapped.Error);
        unmapped.Error.Should().Contain("studio.import.unmapped").And.Contain("model:default:chat");

        // migrate --all, by the migrator: run on a migrated database, it changes nothing and succeeds.
        var migrator = Path.Combine(Path.GetDirectoryName(HostProcess.HostDirectory)!.Replace("Prism.Studio.Host", "Prism.Studio.Migrator", StringComparison.Ordinal), "net11.0", "Prism.Studio.Migrator.dll");
        var migrated = await RunAsync(host, new Dictionary<string, string> { [CliEnvironment.MigratorVariable] = migrator }, null, "migrate", "--all", "--connection", owner, "--allow-insecure-transport");
        migrated.Exit.Should().Be(0, migrated.Out + migrated.Error);
        (await RunAsync(host, null, null, "migrate")).Exit.Should().Be(2, "--all is required");

        // admin plans: the live versions and their plan schemas; none the next release drops, and one when a schema is said to be dropped.
        var plans = await RunAsync(null, none, null, "admin", "plans", "--connection", owner, "-o", "json");
        plans.Exit.Should().Be(0, plans.Error);
        JsonElement.Parse(plans.Out).GetProperty("versions").EnumerateArray().Should().Contain(v => v.GetProperty("app").GetString() == "help" && v.GetProperty("schema").GetString() == "prism.studio/agent/1");
        (await RunAsync(null, none, null, "admin", "plans", "--connection", owner, "--unsupported-in-next")).Exit.Should().Be(0);
        var dropped = await RunAsync(null, none, null, "admin", "plans", "--connection", owner, "--unsupported-in-next", "--drops", "prism.studio/agent/1");
        dropped.Exit.Should().Be(4);
        dropped.Out.Should().Contain("acme/help");
    }

    [Fact]
    public async Task A_delivery_pipeline_validates_publishes_evaluates_and_sets_live_as_one_script()
    {
        var (host, model, _) = await ClientLibraryTests.StartAsync(postgres);
        await using var _host = host;
        await using var _model = model;
        await SendAsync(host, HttpMethod.Post, "solutions", new { slug = "support", name = "Support" });
        await DesignAsync(host, "support", "helper", ClientLibraryTests.Agent("Answer in one sentence."));
        await SendAsync(host, HttpMethod.Post, "apps", new { slug = "help", name = "Help", kind = "api", design = "support/helper" });

        // The pipeline: no profile, the key and the deployment from the environment, JSON for each step, and a step's exit code decides the next.
        // The evaluate step (T11.5): a set of one case, which the released version must pass before it is set live.
        await SendAsync(host, HttpMethod.Post, "evaluation-sets", new { name = "Helper checks", design = "support/helper" });
        await SendAsync(host, HttpMethod.Post, "evaluation-sets/helper-checks/cases",
            new { id = "present", input = "Are you there?", expect = new { output = new { contains = new[] { "answering" } } } });
        model.Then(new ScriptedModelServer.Turn("Yes, I am answering."));
        var script = new List<string[]>
        {
            new[] { "design", "validate", "support/helper", "-o", "json" },
            new[] { "release", "create", "support", "--design", "helper", "--notes", "From the pipeline.", "-o", "json" },
            new[] { "eval", "run", "helper-checks", "--version", "1", "--wait", "--timeout", "120", "-o", "json" },
            new[] { "app", "set-live", "help", "--version", "1", "--reason", "Released by the pipeline.", "-o", "json" },
        };
        foreach (var step in script)
        {
            var (exit, output, error) = await RunAsync(host, null, null, step);
            exit.Should().Be(0, $"{string.Join(' ', step)}: {output}{error}");
            JsonElement.Parse(output).ValueKind.Should().Be(JsonValueKind.Object, string.Join(' ', step));
        }

        // The live version answers.
        model.Then(new ScriptedModelServer.Turn("Released and answering."));
        var run = await SendAsync(host, HttpMethod.Post, "apps/help/runs", new { input = new { text = "Are you there?" }, wait = "PT60S" });
        run.GetProperty("run").GetProperty("status").GetString().Should().Be("completed", run.ToString());
    }

    [Fact]
    public async Task Flow_export_writes_a_workflow_document_or_lists_the_nodes_that_prevent_it()
    {
        var (host, model, _) = await ClientLibraryTests.StartAsync(postgres);
        await using var _host = host;
        await using var _model = model;
        await SendAsync(host, HttpMethod.Post, "solutions", new { slug = "orders", name = "Orders" });
        await DesignAsync(host, "orders", "settle", new
        {
            schemaVersion = "2.0",
            kind = "flow",
            nodes = new object[]
            {
                new { id = "begin", type = "begin", config = new { mode = "task" } },
                new { id = "fetch", type = "http-request", config = new { url = "https://orders.example.com/v1/orders/{{sys.query}}" } },
            },
            edges = new object[] { new { from = "begin", to = "fetch" } },
        }, "flow");
        await DesignAsync(host, "orders", "triage", new
        {
            schemaVersion = "2.0",
            kind = "flow",
            nodes = new object[] { new { id = "begin", type = "begin", config = new { mode = "task" } }, new { id = "triage", type = "agent", config = new { instructions = "Triage." } } },
            edges = new object[] { new { from = "begin", to = "triage" } },
        }, "flow");

        var written = await RunAsync(host, null, null, "flow", "export", "orders/settle", "--format", "prism-workflow");
        written.Exit.Should().Be(0, written.Out + written.Error);
        var document = JsonElement.Parse(File.ReadAllText(Path.Combine(_folder, "settle.workflow.json")));
        document.GetProperty("dsl").GetString().Should().Be("prism.workflow/1.0");
        document.GetProperty("nodes")[0].GetProperty("url").GetString().Should().Be("https://orders.example.com/v1/orders/{{ $ctx.query }}");

        var named = await RunAsync(host, null, null, "flow", "export", "orders/settle", "--file", "named.json", "-o", "json");
        named.Exit.Should().Be(0, named.Error);
        JsonElement.Parse(named.Out).GetProperty("version").GetString().Should().StartWith("0.0.0-draft.");
        File.Exists(Path.Combine(_folder, "named.json")).Should().BeTrue();

        var refused = await RunAsync(host, null, null, "flow", "export", "orders/triage");
        refused.Exit.Should().Be(4, refused.Out + refused.Error);
        refused.Out.Should().Contain("triage: ").And.Contain("STU-DEP-10");
        (await RunAsync(host, null, null, "flow", "export", "orders/settle", "--format", "yaml")).Exit.Should().Be(2, "prism-workflow is the one format");
    }
}
