using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using static Prism.Agents.Testing.ScriptedSteps;

namespace Prism.Agents.Cli.Tests;

/// <summary>WP-8.7, <c>prism-agents eval</c> (EVL-3, EVL-4; design 11, section 10; design 13, section 7): a pipeline runs an agent of the host's
/// composition over a set of cases, live or replayed from a cassette, and the command fails under <c>--fail-under</c> and on a regression from a
/// committed baseline, so that a pull request that makes the agent worse fails.</summary>
[Trait("Category", "Component")]
public sealed class CliEvalTests : IDisposable
{
    private const string Instructions = "You answer questions about orders.";

    private const string Set = """
        {"name": "orders", "agent": "support", "cases": [
          {"id": "where", "input": "Where is order 42?", "tags": ["orders"], "expect": {"output": {"contains": ["Monday"]}}},
          {"id": "thanks", "input": "Thanks.", "expect": {"output": {"matches": "(?i)welcome"}}}
        ]}
        """;

    private static readonly Dictionary<string, string?> Environment = new() { ["Prism__Agents__Tenancy__Mode"] = "SingleTenant" };

    private readonly ICliDatabase _database = Substitute.For<ICliDatabase>();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"prism-agents-eval-{Guid.NewGuid():N}");

    public CliEvalTests() => Directory.CreateDirectory(_folder);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string SetFile => Path.Combine(_folder, "orders.json");

    private string BaselineFile => Path.Combine(_folder, "baseline", "orders.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task A_pipeline_fails_a_change_that_makes_the_agent_worse()
    {
        await File.WriteAllTextAsync(SetFile, Set, Ct);
        await using var good = await ModelsAsync(Answer("It shipped on Monday."), Answer("You are welcome."));
        await using var worse = await ModelsAsync(Answer("It shipped on Monday."), Answer("Bye."));

        var first = await RunAsync(Live(good), "eval", "--set", SetFile, "--host", "h.dll", "--environment", "Development", "--baseline", BaselineFile,
            "--update-baseline", "--fail-under", "0.9", "--report", Path.Combine(_folder, "report"));
        var second = await RunAsync(Live(worse), "eval", "--set", SetFile, "--host", "h.dll", "--environment", "Development", "--baseline", BaselineFile, "--json");

        first.Code.Should().Be(PrismAgentsCli.Success, first.Err);
        first.Out.Should().Contain("Evaluated support on orders: score 1.0000; 2 of 2 case(s) passed.")
            .And.Contain("Score 1.0000 meets the minimum 0.9.")
            .And.Contain("did not exist; this report was written as the baseline.");
        File.Exists(BaselineFile).Should().BeTrue();
        File.Exists(Path.Combine(_folder, "report", "orders.md")).Should().BeTrue();
        second.Code.Should().Be(PrismAgentsCli.Failure, "the second answer got worse");
        var document = JsonNode.Parse(second.Out)!;
        ((bool?)document["succeeded"]).Should().BeFalse();
        ((bool?)document["baseline"]!["passed"]).Should().BeFalse();
        ((string?)document["baseline"]!["regressions"]![0]!["case"]).Should().Be("thanks");
        ((string?)document["baseline"]!["regressions"]![0]!["metrics"]![0]).Should().Be("Output matches");
        ((double?)document["report"]!["score"]).Should().Be(0.75);
        worse.Provider.ChatClient("helper").Requests.Should().HaveCount(2, "the composition's model answered the live runs");
    }

    [Fact]
    public async Task Fail_under_alone_sets_the_exit_code_and_a_regression_is_printed_with_its_cases()
    {
        await File.WriteAllTextAsync(SetFile, Set, Ct);
        await using var good = await ModelsAsync(Answer("It shipped on Monday."), Answer("You are welcome."));
        await RunAsync(Live(good), "eval", "--set", SetFile, "--host", "h.dll", "--environment", "Development", "--baseline", BaselineFile, "--update-baseline");
        await using var worse = await ModelsAsync(Answer("I do not know."), Answer("You are welcome."));
        await using var tagged = await ModelsAsync(Answer("It shipped on Monday."));

        var under = await RunAsync(Live(worse), "eval", "--set", SetFile, "--host", "h.dll", "--environment", "Development", "--fail-under", "0.9",
            "--baseline", BaselineFile, "--tolerance", "0.3", "--update-baseline");
        var onlyTagged = await RunAsync(Live(tagged), "eval", "--set", SetFile, "--host", "h.dll", "--environment", "Development", "--tag", "orders", "--json");

        under.Code.Should().Be(PrismAgentsCli.Failure);
        under.Out.Should().Contain("Score 0.7500 is under the minimum 0.9.")
            .And.Contain("  where: failed (0.5000)")
            .And.Contain("    Output contains: The answer does not contain \"Monday\"")
            .And.Contain("worse: where 1.0000 -> 0.5000; now failing: Output contains")
            .And.Contain("(tolerance 0.3): no regression.")
            .And.Contain("The baseline " + BaselineFile + " was updated.");
        onlyTagged.Code.Should().Be(PrismAgentsCli.Success);
        JsonNode.Parse(onlyTagged.Out)!["report"]!["results"]!.AsArray().Should().ContainSingle();
    }

    [Fact]
    public async Task A_set_replays_from_a_cassette_with_the_composition_s_agents_and_no_model_of_its_own()
    {
        await File.WriteAllTextAsync(SetFile, Set, Ct);
        var cassette = Path.Combine(_folder, "orders.cassette.json");
        await using (var recording = await AgentTestHost.Create()
            .WithModel("helper", Answer("It shipped on Monday."), Answer("You are welcome."))
            .WithAgent("support", Define)
            .WithCassette(cassette, CassetteMode.Record)
            .BuildAsync(Ct))
        {
            (await recording.RunAsync("support", "Where is order 42?", Ct)).Output.Should().Contain("Monday");
            (await recording.RunAsync("support", "Thanks.", Ct)).Output.Should().Contain("welcome");
        }

        var composition = new TestComposition(b => b.AddAgent("support", Define));
        var replayed = await RunAsync(composition, "eval", "--set", SetFile, "--host", "h.dll", "--cassette", cassette, "--concurrency", "2",
            "--store", Path.Combine(_folder, "store"));
        var missed = await RunAsync(new TestComposition(b => b.AddAgent("support", a => a.WithInstructions("Changed.").UseModel("scripted/helper"))),
            "eval", "--set", SetFile, "--host", "h.dll", "--cassette", cassette, "--fail-under", "1");

        replayed.Code.Should().Be(PrismAgentsCli.Success, replayed.Out + replayed.Err);
        replayed.Out.Should().Contain("score 1.0000; 2 of 2 case(s) passed").And.Contain("Results written to the reporting store");
        Directory.EnumerateFiles(Path.Combine(_folder, "store"), "*.json", SearchOption.AllDirectories).Should().NotBeEmpty();
        missed.Code.Should().Be(PrismAgentsCli.Failure, "a changed agent misses the cassette, its runs fail, and the score falls under the minimum");
        missed.Out.Should().Contain("failed (0.0000)").And.Contain("record the cassette again");
    }

    [Fact]
    public async Task A_command_line_it_cannot_run_is_invalid_usage()
    {
        await File.WriteAllTextAsync(SetFile, Set, Ct);
        var noAgent = Path.Combine(_folder, "anonymous.jsonl");
        await File.WriteAllTextAsync(noAgent, "{\"id\": \"a\", \"input\": \"Hi.\"}\n", Ct);
        var broken = Path.Combine(_folder, "broken.json");
        await File.WriteAllTextAsync(broken, """{"cases": [{"id": "a", "input": "Hi.", "expect": {"outptu": {}}}]}""", Ct);
        var composition = new TestComposition(_ => { });

        (await RunAsync(composition, "eval", "--host", "h.dll")).Err.Should().Contain("'--set' is required");
        (await RunAsync(composition, "eval", "--set", Path.Combine(_folder, "none.json"), "--host", "h.dll")).Err.Should().Contain("does not exist");
        (await RunAsync(composition, "eval", "--set", broken, "--host", "h.dll")).Err.Should().Contain("'outptu' is not a key here");
        (await RunAsync(composition, "eval", "--set", noAgent, "--host", "h.dll")).Err.Should().Contain("'--agent' is required");
        (await RunAsync(composition, "eval", "--set", SetFile, "--no-environment-variables")).Err.Should().Contain("'--host' is required");
        (await RunAsync(composition, "eval", "--set", SetFile, "--host", "h.dll", "--fail-under", "90")).Err.Should().Contain("a number from 0 to 1");
        (await RunAsync(composition, "eval", "--set", SetFile, "--host", "h.dll", "--claim", "tenant")).Err.Should().Contain("type=value");
        (await RunAsync(composition, "eval", "--set", SetFile, "--host", "h.dll", "--tenant", "a b")).Err.Should().Contain("not a tenant identifier");
        (await RunAsync(composition, "eval", "--set", SetFile, "--host", "h.dll", "--update-baseline")).Err.Should().Contain("'--baseline'");
        (await RunAsync(composition, "eval", "--set", SetFile, "--host", "h.dll", "--cassette", Path.Combine(_folder, "none.cassette.json"))).Err.Should().Contain("record it");
        var all = new[]
        {
            await RunAsync(composition, "eval", "--set", SetFile, "--host", "h.dll", "--concurrency", "0"),
        };
        all.Should().OnlyContain(r => r.Code == PrismAgentsCli.InvalidUsage);
        await File.WriteAllTextAsync(Path.Combine(_folder, "bad-baseline.json"), "{}", Ct);
        await using var good = await ModelsAsync(Answer("It shipped on Monday."), Answer("You are welcome."));
        var missing = await RunAsync(Live(good), "eval", "--set", SetFile, "--host", "h.dll", "--environment", "Development", "--baseline", Path.Combine(_folder, "nothing.json"));
        missing.Code.Should().Be(PrismAgentsCli.Failure);
        missing.Out.Should().Contain("run with --update-baseline");
        await using var again = await ModelsAsync(Answer("It shipped on Monday."), Answer("You are welcome."));
        var unreadable = await RunAsync(Live(again), "eval", "--set", SetFile, "--host", "h.dll", "--environment", "Development", "--baseline", Path.Combine(_folder, "bad-baseline.json"));
        (unreadable.Code, unreadable.Err).Should().Match<(int Code, string Err)>(r => r.Code == PrismAgentsCli.InvalidUsage && r.Err.Contains("cannot be read"));
        (await RunAsync(composition, "eval", "--help")).Out.Should().Contain("--fail-under").And.Contain("--baseline").And.Contain("--cassette");
    }

    private static void Define(Definition.AgentBuilder agent) => agent.WithInstructions(Instructions).UseModel("scripted/helper");

    // Prism Gateway's test host with the model scripted/helper, as the host's own gateway would serve its models.
    private Task<GatewayTestHost> ModelsAsync(params ScriptedResponse[] script) => GatewayTestHost.Create().StartingAt(_time.GetUtcNow()).WithModel("helper", script).BuildAsync();

    // The host's composition for a live evaluation: its agent, and its model gateway.
    private static TestComposition Live(GatewayTestHost models) => new(b =>
    {
        b.Services.AddSingleton(models.Gateway);
        b.Services.AddSingleton(models.Catalogue);
        b.AddAgent("support", Define);
    });

    private async Task<(int Code, string Out, string Err)> RunAsync(TestComposition composition, params string[] args)
    {
        var output = new StringWriter { NewLine = "\n" };
        var error = new StringWriter { NewLine = "\n" };
        var host = new CliHost(output, error, Environment, _time, _database) { Loader = new Loader(composition) };
        var code = await host.RunAsync(args, Ct);
        return (code, output.ToString(), error.ToString());
    }

    private sealed class Loader(IPrismAgentsComposition composition) : ICompositionLoader
    {
        public IPrismAgentsComposition Load(string path, string? typeName) => composition;
    }
}
