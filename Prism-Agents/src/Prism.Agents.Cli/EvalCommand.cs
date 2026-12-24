using System.Globalization;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI.Evaluation.Reporting.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents.Evaluation;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;

namespace Prism.Agents.Cli;

/// <summary><c>prism-agents eval</c> (EVL-3, EVL-4; design 11, section 10; design 13, section 7; WP-8.7): runs an agent of the host's composition
/// over an evaluation set with the harness of <c>PrismAI.Agents.Evaluation</c>, prints the report, writes it as JSON and Markdown and to the
/// library's reporting store, and sets the exit code: 1 when the set's score is under <c>--fail-under</c>, or falls more than
/// <c>--tolerance</c> below a committed <c>--baseline</c>, so that a pipeline fails a pull request that makes the agent worse.</summary>
/// <remarks>Live by default: the composition's container, started, with its own models, tools and stores. With <c>--cassette</c> the models
/// replay from a cassette on the testing package's host, with the composition's agents and tools and no model of its own called.</remarks>
internal static class EvalCommand
{
    public static CliCommand Command { get; } = new("eval",
        "Runs an agent of the host's composition over an evaluation set, prints the report, and fails under a score or on a regression from a baseline.",
    [
        new("set", "The evaluation set: a .json or .jsonl file of cases, or a folder of them."),
        new("agent", "The agent to evaluate; the one the set names when not given."),
        new("tag", "Runs only the cases with this tag; may be repeated.", Repeatable: true),
        new("cassette", "Replays the models from this cassette (PrismAI.Agents.Testing), offline, in place of the composition's models."),
        new("judge", "The judging model of the model-graded evaluators, connection/model, reached through the host's Prism Gateway."),
        new("tenant", "The tenant of the runs with --cassette, and of the judging model's calls; default when not given."),
        new("claim", "A claim of the runs' caller, type=value, from which the host resolves their tenant; may be repeated.", Repeatable: true),
        new("concurrency", "How many cases run at once; 1 when not given."),
        new("case-timeout", "How many seconds a case's run may take; 300 when not given."),
        new("report", "A folder to write the report to, as <set>.json and <set>.md."),
        new("store", "A folder for the reporting store of Microsoft.Extensions.AI.Evaluation, whose tools render the results."),
        new("baseline", "A baseline file to compare the report with; the command fails on a regression."),
        new("tolerance", "How far the score may fall below the baseline's, from 0 to 1, before it is a regression; 0 when not given."),
        new("update-baseline", "Writes the report as the baseline when it is no worse, or when the baseline file does not exist.", TakesValue: false),
        new("fail-under", "The score, from 0 to 1, under which the command fails."),
        .. ComposedServices.Options,
    ], RunAsync);

    private static async Task<CliResult> RunAsync(CliHost host, CliArguments arguments, CancellationToken ct)
    {
        var setPath = arguments.Required("set", "the evaluation set, a file or a folder of cases");
        var failUnder = Fraction(arguments, "fail-under");
        var tolerance = Fraction(arguments, "tolerance") ?? 0;
        var concurrency = (int)(arguments.Number("concurrency") ?? 1);
        var timeout = TimeSpan.FromSeconds(arguments.Number("case-timeout") ?? 300);
        var tenant = arguments.Value("tenant") is { } named ? Tenant(named) : TenantId.Default;
        var claims = arguments.Values("claim").Select(Claim).ToList();
        var baselinePath = arguments.Value("baseline");
        if (arguments.Has("update-baseline") && baselinePath is null)
        {
            throw new CliUsageException("'--update-baseline' writes the file named by '--baseline', which is not given.");
        }

        EvaluationSet set;
        try
        {
            set = (await EvaluationSet.LoadAsync(setPath, ct)).WithTags([.. arguments.Values("tag")]);
        }
        catch (Exception e) when (e is FileNotFoundException or InvalidDataException)
        {
            throw new CliUsageException(e.Message);
        }

        var agent = arguments.Value("agent") ?? set.Agent
            ?? throw new CliUsageException($"'--agent' is required: the set '{set.Name}' names no agent.");
        const string Why = "the agents, their tools and their models are the host's, which its composition registers";
        EvaluationReport report;
        if (arguments.Value("cassette") is { } cassette)
        {
            var composition = ComposedServices.Composition(host, arguments, Why)!;
            var configuration = ComposedServices.Configuration(host, arguments);
            if (!File.Exists(cassette))
            {
                throw new CliUsageException($"The cassette '{cassette}' does not exist: record it with PrismAI.Agents.Testing first.");
            }

            await using var testHost = await AgentTestHost.Create()
                .WithTenant(tenant.Value)
                .WithServices(s =>
                {
                    s.AddSingleton(configuration);
                    s.AddSingleton(ComposedServices.Environment(arguments));
                })
                .WithComposition(agents =>
                {
                    // A replay is a host of the process alone: its stores are the testing host's own, in memory, unless the composition
                    // registers others, and they are meant to keep nothing beyond the evaluation.
                    agents.Services.AddOptions<PrismAgentsOptions>().Bind(configuration.GetSection(PrismAgentsOptions.SectionName))
                        .Configure(o => o.Stores.InMemory.AllowInProduction = true);
                    composition.Compose(agents, configuration);
                })
                .WithCassette(cassette, CassetteMode.Replay)
                .BuildAsync(ct);
            report = await Configure(EvaluationRunner.For(testHost, agent), set, arguments, concurrency, timeout, claims).RunAsync(ct);
        }
        else
        {
            await using var composed = ComposedServices.Create(host, arguments, Why);
            var started = await StartAsync(composed.Services, ct);
            try
            {
                report = await Configure(EvaluationRunner.ForServices(composed.Services, agent, tenant), set, arguments, concurrency, timeout, claims).RunAsync(ct);
            }
            finally
            {
                await StopAsync(started);
            }
        }

        var json = new JsonObject { ["report"] = JsonNode.Parse(report.ToJson()) };
        var text = new List<string>
        {
            string.Create(CultureInfo.InvariantCulture, $"Evaluated {report.Agent} on {report.Set}: score {report.Score:0.0000}; {report.Passed} of {report.Cases.Count} case(s) passed."),
        };
        foreach (var result in report.Cases)
        {
            text.Add(string.Create(CultureInfo.InvariantCulture, $"  {result.Case}: {(result.Passed ? "passed" : "failed")} ({result.Score:0.0000})"));
            text.AddRange(result.Metrics.Where(m => !m.Passed).Select(m => $"    {m.Name}: {m.Reason}"));
            if (result.Run is null && result.Error is { } error)
            {
                text.Add($"    {error}");
            }
        }

        var failed = false;
        if (failUnder is { } minimum)
        {
            var under = EvaluationReport.Round(report.Score) < minimum;
            failed |= under;
            json["failUnder"] = new JsonObject { ["minimum"] = minimum, ["passed"] = !under };
            text.Add(string.Create(CultureInfo.InvariantCulture, $"Score {report.Score:0.0000} {(under ? "is under" : "meets")} the minimum {minimum:0.####}."));
        }

        if (baselinePath is not null)
        {
            failed |= await CompareAsync(report, baselinePath, tolerance, arguments.Has("update-baseline"), json, text, ct);
        }

        if (arguments.Value("report") is { } folder)
        {
            var (jsonFile, markdownFile) = await report.SaveAsync(folder, ct: ct);
            json["files"] = new JsonObject { ["json"] = jsonFile, ["markdown"] = markdownFile };
            text.Add($"Report written to {jsonFile} and {markdownFile}.");
        }

        if (arguments.Value("store") is { } store)
        {
            await report.WriteToAsync(new DiskBasedResultStore(store), ct);
            json["store"] = new JsonObject { ["path"] = store, ["execution"] = report.Execution };
            text.Add($"Results written to the reporting store {store}, execution {report.Execution}.");
        }

        return new CliResult(failed ? PrismAgentsCli.Failure : PrismAgentsCli.Success, json, text);
    }

    private static EvaluationRunner Configure(EvaluationRunner runner, EvaluationSet set, CliArguments arguments, int concurrency, TimeSpan timeout, List<Claim> claims)
    {
        runner.WithCases(set).WithConcurrency(concurrency).WithCaseTimeout(timeout);
        if (arguments.Value("judge") is { } judge)
        {
            runner.WithJudge(judge);
        }

        if (claims.Count > 0)
        {
            runner.WithCaller(new ClaimsPrincipal(new ClaimsIdentity(claims, "prism-agents-eval")));
        }

        return runner;
    }

    // Compares the report with the baseline; writes the report as the baseline where asked and allowed. True when the comparison fails.
    private static async Task<bool> CompareAsync(EvaluationReport report, string path, double tolerance, bool update, JsonObject json, List<string> text, CancellationToken ct)
    {
        if (!File.Exists(path))
        {
            if (!update)
            {
                json["baseline"] = new JsonObject { ["path"] = path, ["exists"] = false };
                text.Add($"The baseline {path} does not exist: run with --update-baseline to write this report as the baseline.");
                return true;
            }

            await EvaluationBaseline.FromReport(report).SaveAsync(path, ct);
            json["baseline"] = new JsonObject { ["path"] = path, ["exists"] = false, ["updated"] = true };
            text.Add($"The baseline {path} did not exist; this report was written as the baseline.");
            return false;
        }

        EvaluationBaseline baseline;
        try
        {
            baseline = await EvaluationBaseline.LoadAsync(path, ct);
        }
        catch (InvalidDataException e)
        {
            throw new CliUsageException($"The baseline {path} cannot be read: {e.Message}");
        }

        var comparison = baseline.Compare(report, tolerance);
        var updated = update && comparison.Passed;
        if (updated)
        {
            await comparison.UpdatedBaseline().SaveAsync(path, ct);
        }

        json["baseline"] = new JsonObject
        {
            ["path"] = path,
            ["score"] = baseline.Score,
            ["tolerance"] = tolerance,
            ["passed"] = comparison.Passed,
            ["regressed"] = comparison.Regressed,
            ["regressions"] = new JsonArray([.. comparison.Regressions.Select(r => (JsonNode)new JsonObject
            {
                ["case"] = r.Case,
                ["before"] = r.Before,
                ["after"] = r.After,
                ["metrics"] = new JsonArray([.. r.Metrics.Select(m => (JsonNode)JsonValue.Create(m))]),
            })]),
            ["improvements"] = new JsonArray([.. comparison.Improvements.Select(r => (JsonNode)JsonValue.Create(r.Case))]),
            ["missing"] = new JsonArray([.. comparison.Missing.Select(m => (JsonNode)JsonValue.Create(m))]),
            ["added"] = new JsonArray([.. comparison.Added.Select(m => (JsonNode)JsonValue.Create(m))]),
            ["updated"] = updated,
        };
        text.AddRange(comparison.Describe());
        if (updated)
        {
            text.Add($"The baseline {path} was updated.");
        }

        return !comparison.Passed;
    }

    // The composition's hosted services, started as the generic host starts them: the run host among them.
    private static async Task<List<IHostedService>> StartAsync(IServiceProvider services, CancellationToken ct)
    {
        var started = new List<IHostedService>();
        try
        {
            foreach (var service in services.GetServices<IHostedService>())
            {
                if (service is IHostedLifecycleService lifecycle)
                {
                    await lifecycle.StartingAsync(ct);
                }

                await service.StartAsync(ct);
                started.Add(service);
            }
        }
        catch
        {
            await StopAsync(started);
            throw;
        }

        return started;
    }

    private static async Task StopAsync(List<IHostedService> started)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        foreach (var service in Enumerable.Reverse(started))
        {
            await service.StopAsync(deadline.Token);
        }
    }

    private static double? Fraction(CliArguments arguments, string name) => arguments.Value(name) is not { } text
        ? null
        : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value is >= 0 and <= 1
            ? value
            : throw new CliUsageException($"'--{name}' takes a number from 0 to 1, such as 0.9, not '{text}'.");

    private static TenantId Tenant(string text) =>
        TenantId.TryParse(text, out var tenant) ? tenant : throw new CliUsageException($"'--tenant' is not a tenant identifier: '{text}'.");

    private static Claim Claim(string text) => text.IndexOf('=', StringComparison.Ordinal) is var equals and > 0 && equals < text.Length - 1
        ? new Claim(text[..equals], text[(equals + 1)..])
        : throw new CliUsageException($"'--claim' takes type=value, such as tenant=acme, not '{text}'.");
}
