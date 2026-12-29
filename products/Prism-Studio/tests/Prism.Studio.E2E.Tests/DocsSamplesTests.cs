using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Prism.Studio.Cli;
using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests;

/// <summary>T12.6: the builders' guide's delivery pipeline (the block under <c>&lt;!-- e2e: pipeline --&gt;</c> in <c>docs/builders/README.md</c>) runs,
/// line by line as the guide writes it, against the end-to-end host, and the live version then answers. DocsBuildTests checks the rest of the
/// documents' samples without a host.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "E2E")]
public sealed partial class DocsSamplesTests(PostgreSqlFixture postgres) : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("prism-studio-docs-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task The_builders_delivery_pipeline_runs_as_the_guide_writes_it()
    {
        var lines = PipelineSample();
        lines.Should().HaveCountGreaterThan(2).And.OnlyContain(l => l.StartsWith("prism-studio ", StringComparison.Ordinal));

        var (host, model, _) = await ClientLibraryTests.StartAsync(postgres);
        await using var _host = host;
        await using var _model = model;

        // What the guide's pipeline assumes exists: the design support/helper, its evaluation set helper-checks and its app help.
        await SendAsync(host, HttpMethod.Post, "solutions", new { slug = "support", name = "Support" });
        await SendAsync(host, HttpMethod.Post, "solutions/support/designs", new { slug = "helper", name = "helper", kind = "agent" });
        var draft = await SendAsync(host, HttpMethod.Get, "solutions/support/designs/helper/draft", null);
        await SendAsync(host, HttpMethod.Put, "solutions/support/designs/helper/draft",
            new { baseHash = draft.GetProperty("documentHash").GetString(), document = ClientLibraryTests.Agent("Answer in one sentence.") });
        await SendAsync(host, HttpMethod.Post, "apps", new { slug = "help", name = "Help", kind = "api", design = "support/helper" });
        await SendAsync(host, HttpMethod.Post, "evaluation-sets", new { name = "Helper checks", design = "support/helper" });
        await SendAsync(host, HttpMethod.Post, "evaluation-sets/helper-checks/cases",
            new { id = "present", input = "Are you there?", expect = new { output = new { contains = new[] { "answering" } } } });
        model.Then(new ScriptedModelServer.Turn("Yes, I am answering."));

        foreach (var line in lines)
        {
            var (exit, output, error) = await RunAsync(host, Arguments(line["prism-studio ".Length..]));
            exit.Should().Be(0, $"{line}: {output}{error}");
            JsonElement.Parse(output).ValueKind.Should().Be(JsonValueKind.Object, line);
        }

        model.Then(new ScriptedModelServer.Turn("Released and answering."));
        var run = await SendAsync(host, HttpMethod.Post, "apps/help/runs", new { input = new { text = "Are you there?" }, wait = "PT60S" });
        run.GetProperty("run").GetProperty("status").GetString().Should().Be("completed", run.ToString());
    }

    /// <summary>The command lines of the guide's pipeline block.</summary>
    private static List<string> PipelineSample()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Prism.Studio.slnx")))
        {
            root = root.Parent;
        }

        var text = File.ReadAllText(Path.Combine(root!.FullName, "docs", "builders", "README.md")).ReplaceLineEndings("\n");
        var block = PipelineBlock().Match(text);
        block.Success.Should().BeTrue("docs/builders/README.md holds the pipeline under <!-- e2e: pipeline -->");
        return [.. block.Groups["code"].Value.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0)];
    }

    private async Task<(int Exit, string Out, string Error)> RunAsync(HostProcess host, string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var environment = new CliEnvironment
        {
            Out = output,
            Error = error,
            In = new StringReader(string.Empty),
            ConfigurationDirectory = Path.Combine(_folder, "config"),
            WorkingDirectory = _folder,
            Variables = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [CliEnvironment.ServerVariable] = host.Address.ToString(),
                [CliEnvironment.WorkspaceVariable] = "acme",
                [CliEnvironment.KeyVariable] = HandPublishedAgentTests.MemberKey,
            },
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

    /// <summary>A command line's arguments, split at spaces outside double quotes.</summary>
    private static string[] Arguments(string line) =>
        [.. ArgumentPattern().Matches(line).Select(m => m.Groups["quoted"].Success ? m.Groups["quoted"].Value : m.Value)];

    [GeneratedRegex(@"<!-- e2e: pipeline -->\n```shell\n(?<code>.*?)\n```", RegexOptions.Singleline)]
    private static partial Regex PipelineBlock();

    [GeneratedRegex(@"""(?<quoted>[^""]*)""|\S+")]
    private static partial Regex ArgumentPattern();
}
