using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;
using PrismRag.Migration.Execution;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Nodes;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Migration.Tests;

/// <summary>
/// The migration toolkit's acceptance (FR-MIG-001…003; exit criterion E5-2): the fixture export is imported into the API
/// host, as production builds it, with PostgreSQL in a container, the shipped text parsers and chunkers, the node types and
/// the scripted models; its documents are ingested again, and the imported dataset answers the fixture's questions through
/// retrieval and through the imported assistant. A run that fails part-way carries on after the cause is fixed, and a
/// further run creates nothing.
/// </summary>
[Trait("Category", "Integration")]
public sealed class MigrationAcceptanceTests : IAsyncLifetime
{
    private const string Operator = "operator@example.com";

    // The fixture's questions: each is answered by one document of the imported "Product manuals".
    private static readonly (string Question, string Document, string Passage)[] _questions =
    [
        ("How long does the warranty of an appliance last?", "warranty.txt", "two years from the date of delivery"),
        ("Within how many days can a product be returned?", "returns.md", "returned within thirty days"),
    ];

    private readonly PostgresFixture _server = new();
    private readonly ScriptedCompletions _script = new() { ScriptRetrieval = false };
    private ApiTestHost? _host;
    private DirectoryInfo? _export;

    public async ValueTask InitializeAsync()
    {
        await _server.InitializeAsync();
        _host = await ApiTestHost.StartAsync(
            _server,
            new ApiTestHostOptions
            {
                Settings = new Dictionary<string, string?>(ScriptedCompletions.Settings)
                {
                    ["PrismRag:Host:Roles"] = "ingestion",
                    ["PrismRag:Jobs:Queues:ingestion:Concurrency"] = "2",
                    ["PrismRag:Plugins:Load:Enabled:1"] = "parsing.text",
                    ["PrismRag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                    ["PrismRag:Plugins:Load:Enabled:6"] = NodesPlugin.PluginId,
                    ["PrismRag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
                    ["PrismRag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
                },
                Plugins = [.. ScriptedCompletions.Plugins, typeof(ParsingTextPlugin).Assembly, typeof(ChunkingPlugin).Assembly, typeof(NodesPlugin).Assembly],
                Configure = _script.Configure,
            },
            TestContext.Current.CancellationToken);
        _export = TestExports.Copy();
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _server.DisposeAsync();
        _export?.Delete(recursive: true);
    }

    [Fact]
    public async Task Imported_dataset_answers_the_fixture_questions_after_re_ingestion()
    {
        var host = _host!;
        var cancellationToken = TestContext.Current.CancellationToken;
        using var operatorClient = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = host.Address, Transport = host.CreateHandler(), Cookies = new CookieContainer() });
        await operatorClient.V1.Auth.Bootstrap.PostAsync(new BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Operator, Password = ApiTestHost.Password, DisplayName = "Operator" }, cancellationToken: cancellationToken);
        await operatorClient.V1.Auth.SignIn.PostAsync(new SignInRequest { Email = Operator, Password = ApiTestHost.Password }, cancellationToken: cancellationToken);
        var options = Path.Combine(_export!.FullName, "options.json");
        await File.WriteAllTextAsync(options, JsonSerializer.Serialize(new { providers = new { FixtureAI = ScriptedModelProvider.ProviderId }, credentials = new { FixtureAI = ScriptedModelProvider.ValidKey } }), cancellationToken);

        // The first run imports everything but Bob's dataset: his workspace has no embedding model to give it.
        var first = await ImportAsync(options);
        first.ExitCode.Should().Be(MigrationExitCodes.StepsFailed, first.Error);
        var ledger = ImportLedger.Open(Path.Combine(_export.FullName, "prismrag-migration-ledger.json"));
        var report = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(_export.FullName, "prismrag-migration-report.json"), cancellationToken))!;
        Outcomes(report).Where(step => step.Value is not "created").Should().BeEquivalentTo(
            new Dictionary<string, string> { ["dataset:kb-bob"] = "failed", ["document:doc-bob"] = "blocked" },
            await File.ReadAllTextAsync(Path.Combine(_export.FullName, "prismrag-migration-report.md"), cancellationToken));
        var markdown = await File.ReadAllTextAsync(Path.Combine(_export.FullName, "prismrag-migration-report.md"), cancellationToken);
        markdown.Should().Contain("## Not carried over (unmapped)").And.Contain("YahooFinance").And.Contain("mystery_option").And.NotContain(ScriptedModelProvider.ValidKey);
        (await File.ReadAllTextAsync(Path.Combine(_export.FullName, "prismrag-migration-ledger.json"), cancellationToken)).Should().NotContain(ScriptedModelProvider.ValidKey);

        // The users, the workspaces and the invitations.
        var users = await ApiAsync(operatorClient, HttpMethod.Get, "api/v1/admin/users?limit=50", null, null);
        users!["items"]!.AsArray().Select(user => user!["email"]!.GetValue<string>()).Should().BeEquivalentTo([Operator, "alice@example.com", "bob@example.com", "carol@example.com"]);
        users["items"]!.AsArray().Single(user => user!["email"]!.GetValue<string>() == "carol@example.com")!["status"]!.GetValue<string>().Should().NotBe("active");
        var alice = ledger.Find("workspace:u-alice")!.Target;
        var bob = ledger.Find("workspace:u-bob")!.Target;
        var invitations = await ApiAsync(operatorClient, HttpMethod.Get, $"api/v1/workspaces/{alice}/invitations", null, null);
        (invitations as JsonArray ?? invitations!["items"]!.AsArray()).Select(item => (item!["email"]!.GetValue<string>(), item["role"]!.GetValue<string>()))
            .Should().BeEquivalentTo([("alice@example.com", "admin"), ("bob@example.com", "editor"), ("carol@example.com", "editor")]);

        // The model configuration, with the key the options gave and no other.
        var defaults = await ApiAsync(operatorClient, HttpMethod.Get, "api/v1/default-models", null, alice);
        defaults!.ToJsonString().Should().Contain($"{ScriptedModelProvider.EmbeddingModel}@fixtureai@{ScriptedModelProvider.ProviderId}").And.Contain($"{ScriptedModelProvider.ChatModel}@fixtureai@{ScriptedModelProvider.ProviderId}");

        // The dataset keeps its settings, and its documents are ingested again.
        var manuals = ledger.Find("dataset:kb-manuals")!.Target;
        var dataset = await ApiAsync(operatorClient, HttpMethod.Get, $"api/v1/datasets/{manuals}", null, alice);
        dataset!["name"]!.GetValue<string>().Should().Be("Product manuals");
        dataset["priority"]!.GetValue<int>().Should().Be(10);
        dataset["sharingScope"]!.GetValue<string>().Should().Be("workspace");
        dataset["parsingMode"]!.ToJsonString().Should().Contain("\"chunkSize\":256").And.Contain("\"overlapPercent\":10").And.Contain("\"filenameWeight\":0.2");
        await IngestedAsync(operatorClient, manuals, alice, 2);

        foreach (var (question, document, passage) in _questions)
        {
            var found = await ApiAsync(operatorClient, HttpMethod.Post, "api/v1/retrieval", new JsonObject { ["question"] = question, ["datasets"] = new JsonArray(manuals) }, alice);
            var best = found!["chunks"]!.AsArray()[0]!;
            best.ToJsonString().Should().Contain(document, question).And.Contain(passage, question);
        }

        // The imported assistant answers from the imported dataset, and cites its document.
        _script.AnswerStreaming("The warranty lasts two years ", "from delivery [ID:1].");
        operatorClient.Workspace = alice;
        var events = new List<AssistantEvent>();
        await foreach (var item in operatorClient.Assistants.AskAsync(ledger.Find("assistant:dlg-support")!.Target, _questions[0].Question, cancellationToken))
        {
            events.Add(item);
        }

        operatorClient.Workspace = null;
        events.Should().Contain(item => item.Kind == AssistantEventKind.Completed, string.Join(", ", events.Select(item => item.Name)));
        string.Concat(events.Where(item => item.Kind == AssistantEventKind.Content).Select(item => item.Text)).Should().StartWith("The warranty lasts two years");
        events.Where(item => item.Kind is AssistantEventKind.Citations or AssistantEventKind.Retrieval or AssistantEventKind.Completed).Select(item => item.Data.GetRawText()).Should().Contain(data => data.Contains("warranty.txt", StringComparison.Ordinal));

        // The converted agent validates in Prism-RAG's checklist.
        var agent = ledger.Find("agent:cv-qa")!.Target;
        var validation = await ApiAsync(operatorClient, HttpMethod.Post, $"api/v1/agents/{agent}:validate", new JsonObject(), alice);
        validation!["hasErrors"]!.GetValue<bool>().Should().BeFalse(validation.ToJsonString());

        // The operator gives Bob's workspace an embedding model; the second run carries on with what failed, and only that.
        var instance = await ApiAsync(operatorClient, HttpMethod.Post, "api/v1/provider-instances", new JsonObject { ["providerId"] = ScriptedModelProvider.ProviderId, ["name"] = "main", ["apiKey"] = ScriptedModelProvider.ValidKey }, bob);
        instance!["id"].Should().NotBeNull();
        await ApiAsync(operatorClient, HttpMethod.Put, "api/v1/default-models/embedding", new JsonObject { ["model"] = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" }, bob);
        var datasetsBefore = await CountDatasetsAsync(operatorClient, alice);

        var second = await ImportAsync(options);

        second.ExitCode.Should().Be(MigrationExitCodes.Success, second.Error);
        report = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(_export.FullName, "prismrag-migration-report.json"), cancellationToken))!;
        Outcomes(report).Where(step => step.Value != "unchanged").Should().BeEquivalentTo(new Dictionary<string, string> { ["dataset:kb-bob"] = "created", ["document:doc-bob"] = "created" });
        await IngestedAsync(operatorClient, ImportLedger.Open(Path.Combine(_export.FullName, "prismrag-migration-ledger.json")).Find("dataset:kb-bob")!.Target, bob, 1);

        // A third run creates nothing: no duplicate user, workspace, dataset, document, assistant or agent.
        var third = await ImportAsync(options);

        third.ExitCode.Should().Be(MigrationExitCodes.Success, third.Error);
        report = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(_export.FullName, "prismrag-migration-report.json"), cancellationToken))!;
        Outcomes(report).Values.Should().AllBe("unchanged");
        (await CountDatasetsAsync(operatorClient, alice)).Should().Be(datasetsBefore);
        (await ApiAsync(operatorClient, HttpMethod.Get, $"api/v1/datasets/{manuals}/documents", null, alice))!["items"]!.AsArray().Should().HaveCount(2);
        (await ApiAsync(operatorClient, HttpMethod.Get, "api/v1/admin/users?limit=50", null, null))!["items"]!.AsArray().Should().HaveCount(4);
        var workspaces = await ApiAsync(operatorClient, HttpMethod.Get, "api/v1/workspaces", null, null);
        (workspaces as JsonArray ?? workspaces!["items"]!.AsArray()).Should().HaveCount(3, "the operator's own and the two imported");
        var agents = await ApiAsync(operatorClient, HttpMethod.Get, "api/v1/agents", null, alice);
        agents!["items"]!.AsArray().Select(item => item!["name"]!.GetValue<string>()).Should().BeEquivalentTo(["Manual helper", "Feedback router"]);

        // The source changes before a last run: what an import can change is brought up to date, in place.
        await ChangeAsync("tenant", "Bob's space", "Bob's notes");
        await ChangeAsync("knowledgebase", "Warranty and returns", "Warranty, returns and repairs");
        await ChangeAsync("dialog", "Hello! Ask me about our products.", "Welcome! Ask me about our products.");
        await ChangeAsync("user_canvas", "Ask me about the manuals.", "Ask me anything about the manuals.");

        var fourth = await ImportAsync(options);

        fourth.ExitCode.Should().Be(MigrationExitCodes.Success, await File.ReadAllTextAsync(Path.Combine(_export.FullName, "prismrag-migration-report.md"), cancellationToken));
        report = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(_export.FullName, "prismrag-migration-report.json"), cancellationToken))!;
        Outcomes(report).Where(step => step.Value != "unchanged").Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["workspace:u-bob"] = "updated",
            ["dataset:kb-manuals"] = "updated",
            ["assistant:dlg-support"] = "updated",
            ["agent:cv-qa"] = "updated",
        });
        (await ApiAsync(operatorClient, HttpMethod.Get, $"api/v1/workspaces/{bob}", null, null))!["name"]!.GetValue<string>().Should().Be("Bob's notes");
        (await ApiAsync(operatorClient, HttpMethod.Get, $"api/v1/datasets/{manuals}", null, alice))!["description"]!.GetValue<string>().Should().Be("Warranty, returns and repairs");
        (await ApiAsync(operatorClient, HttpMethod.Get, $"api/v1/assistants/{ledger.Find("assistant:dlg-support")!.Target}", null, alice))!["greeting"]!.GetValue<string>().Should().Be("Welcome! Ask me about our products.");
        var draft = await ApiAsync(operatorClient, HttpMethod.Get, $"api/v1/agents/{agent}/draft", null, alice);
        draft!.ToJsonString().Should().Contain("Ask me anything about the manuals.").And.Contain(manuals, "a draft names its datasets by id");
        (await CountDatasetsAsync(operatorClient, alice)).Should().Be(datasetsBefore);
    }

    private async Task ChangeAsync(string table, string from, string to)
    {
        var path = Path.Combine(_export!.FullName, "tables", table + ".tsv");
        var text = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        text.Should().Contain(from);
        await File.WriteAllTextAsync(path, text.Replace(from, to, StringComparison.Ordinal), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Plan_needs_no_deployment__and_a_wrong_command_line_or_sign_in_is_refused()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var plan = await RunAsync(["plan", "--export", _export!.FullName]);

        plan.ExitCode.Should().Be(MigrationExitCodes.Success, plan.Error);
        plan.Output.Should().Contain("elements were not carried over").And.Contain("prismrag-migration-report.md");
        var markdown = await File.ReadAllTextAsync(Path.Combine(_export.FullName, "prismrag-migration-report.md"), cancellationToken);
        markdown.Should().StartWith("# Migration plan").And.Contain("| agent | 0 | 0 | 0 | 2 | 0 | 0 |");
        File.Exists(Path.Combine(_export.FullName, "prismrag-migration-ledger.json")).Should().BeFalse("a plan makes nothing");

        var address = _host!.Address.ToString();
        (await RunAsync(["plan", "--export", Path.Combine(_export.FullName, "missing")])).ExitCode.Should().Be(MigrationExitCodes.Usage);
        (await RunAsync(["import", "--export", _export.FullName, "--server", address])).Error.Should().Contain("Sign in with --api-key-stdin");
        (await RunAsync(["import", "--export", _export.FullName, "--server", address, "--email", Operator])).Error.Should().Contain("--password-stdin");
        var refused = await RunAsync(["import", "--export", _export.FullName, "--server", address, "--email", Operator, "--password-stdin"], "not the password");
        refused.ExitCode.Should().Be(MigrationExitCodes.NotSignedIn);
        refused.Error.Should().Contain("The deployment refused the sign-in");
        var key = await RunAsync(["import", "--export", _export.FullName, "--server", address, "--api-key-stdin"], "prismrag_not_a_key");
        key.ExitCode.Should().Be(MigrationExitCodes.NotSignedIn);
        await File.WriteAllTextAsync(Path.Combine(_export.FullName, "broken-ledger.json"), "[]", cancellationToken);
        (await RunAsync(["import", "--export", _export.FullName, "--server", address, "--api-key-stdin", "--ledger", Path.Combine(_export.FullName, "broken-ledger.json")], "prismrag_not_a_key")).ExitCode.Should().Be(MigrationExitCodes.Usage);
    }

    private Task<MigrationRun> ImportAsync(string options) =>
        RunAsync(["import", "--export", _export!.FullName, "--server", _host!.Address.ToString(), "--email", Operator, "--password-stdin", "--options", options], ApiTestHost.Password);

    private async Task<MigrationRun> RunAsync(string[] args, string? input = null)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var reader = new StringReader(input ?? string.Empty);
        var environment = new MigrationEnvironment { Out = output, Error = error, In = reader, Transport = _host!.CreateHandler };
        var exitCode = await MigrationCommand.RunAsync(args, environment, TestContext.Current.CancellationToken);
        return new MigrationRun(exitCode, output.ToString(), error.ToString());
    }

    private static Dictionary<string, string> Outcomes(JsonNode report) =>
        report["steps"]!.AsArray().ToDictionary(step => step!["key"]!.GetValue<string>(), step => step!["outcome"]!.GetValue<string>());

    private static async Task<int> CountDatasetsAsync(PrismRagClient client, string workspace) =>
        (await ApiAsync(client, HttpMethod.Get, "api/v1/datasets?limit=100", null, workspace))!["items"]!.AsArray().Count;

    // Waits until every document of the dataset is ingested, and fails on one that failed.
    private static Task IngestedAsync(PrismRagClient client, string dataset, string workspace, int documents) =>
        Eventually.BecomesTrueAsync(
            async () =>
            {
                var page = await ApiAsync(client, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents", null, workspace);
                var statuses = page!["items"]!.AsArray().Select(item => item!["status"]!.GetValue<string>()).ToList();
                statuses.Should().NotContain(["failed", "cancelled"]);
                return statuses.Count == documents && statuses.All(status => status == "succeeded");
            },
            $"the {documents} documents of {dataset} are ingested",
            TimeSpan.FromSeconds(90),
            TestContext.Current.CancellationToken);

    private static async Task<JsonNode?> ApiAsync(PrismRagClient client, HttpMethod method, string path, JsonNode? body, string? workspace)
    {
        using var request = new HttpRequestMessage(method, new Uri(client.Http.BaseAddress!, path));
        if (workspace is not null)
        {
            request.Headers.Add(PrismRagClient.WorkspaceHeader, workspace);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.IsSuccessStatusCode.Should().BeTrue($"{method} {path} answered {(int)response.StatusCode}: {text}");
        return text.Length == 0 ? null : JsonNode.Parse(text);
    }

    private sealed record MigrationRun(int ExitCode, string Output, string Error);
}
