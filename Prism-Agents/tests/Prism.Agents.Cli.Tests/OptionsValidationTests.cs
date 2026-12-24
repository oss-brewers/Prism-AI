using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace Prism.Agents.Cli.Tests;

/// <summary>WP-3.11, <c>OptionsValidationTests</c> (adds to WP-0.3; EXT-3; design 11, section 8): <c>prism-agents config explain</c> reports the
/// same errors as a host's start, with their settings and fixes; prints every effective value with its source; and prints no secret.</summary>
[Trait("Category", "Unit")]
public sealed class OptionsValidationTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("prism-agents-config-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task Config_explain_reports_the_same_errors_as_the_start()
    {
        var file = Write("invalid.json", """
            {
              "Prism": { "Agents": {
                "Secrets": { "MaxAge": "-00:01:00" },
                "Limits": { "MaxSteps": 500, "Ceiling": { "MaxSteps": 100 } }
              } }
            }
            """);

        var explained = await ExplainAsync(file);
        var started = await StartAsync(file);

        explained.Code.Should().Be(PrismAgentsCli.Failure);
        var errors = JsonNode.Parse(explained.Out)!["errors"]!.AsArray().Select(e => ((string)e!["setting"]!, (string)e["message"]!, (string)e["fix"]!)).ToList();
        errors.Should().NotBeEmpty();
        errors.Should().BeEquivalentTo(started.Select(e => (e.Setting, e.Message, e.Fix)), "the tool runs the start-up check itself");
        errors.Select(e => e.Item1).Should().Contain("Prism:Agents:Secrets:MaxAge");
    }

    [Fact]
    public async Task A_configuration_that_starts_is_reported_valid_with_each_value_and_its_source()
    {
        var file = Write("appsettings.json", """
            { "Prism": { "Agents": { "Tenancy": { "Mode": "SingleTenant" }, "Stores": { "InMemory": { "AllowInProduction": true } }, "Limits": { "MaxSteps": 12 } } } }
            """);
        var later = Write("appsettings.Production.json", """{ "Prism": { "Agents": { "Limits": { "MaxSteps": 14 } } } }""");

        var result = await ExplainAsync([file, later], new Dictionary<string, string?> { ["Prism__Agents__Limits__MaxToolCallsPerStep"] = "3", ["PATH"] = "/bin" }, json: false);

        result.Code.Should().Be(PrismAgentsCli.Success);
        result.Out.Should().Contain("Prism:Agents:Limits:MaxSteps = 14  (file 'appsettings.Production.json')", "the later file wins");
        result.Out.Should().Contain("Prism:Agents:Limits:MaxToolCallsPerStep = 3  (environment variable Prism__Agents__Limits__MaxToolCallsPerStep)");
        result.Out.Should().MatchRegex(@"Prism:Agents:Limits:Ceiling:MaxSteps = \d+  \(default\)");
        result.Out.Should().Contain("The configuration is valid");
        result.Out.Should().NotContain("/bin");
    }

    [Fact]
    public async Task No_secret_is_printed_by_config_explain()
    {
        var file = Write("secrets.json", """
            { "Prism": { "Agents": {
                "Tenancy": { "Mode": "SingleTenant" },
                "Stores": { "PostgreSql": { "ConnectionString": "Host=db;Username=app;Password=hunter2-secret", "TenantConnectionStrings": { "acme": "Host=acme;Password=acme-secret" } } }
            } } }
            """);

        var text = await ExplainAsync([file], new Dictionary<string, string?> { ["Prism__Agents__Stores__PostgreSql__ConnectionString"] = "Host=db;Password=env-secret" }, json: false);
        var json = await ExplainAsync([file], new Dictionary<string, string?>(), json: true);

        foreach (var output in new[] { text.Out + text.Err, json.Out + json.Err })
        {
            output.Should().NotContain("hunter2-secret").And.NotContain("acme-secret").And.NotContain("env-secret");
        }

        text.Out.Should().Contain("Prism:Agents:Stores:PostgreSql:ConnectionString = ***").And.Contain("Prism:Agents:Stores:PostgreSql:TenantConnectionStrings:acme = ***");
    }

    [Fact]
    public async Task A_missing_or_broken_configuration_file_is_invalid_usage()
    {
        (await ExplainAsync([Path.Combine(_directory, "absent.json")], new Dictionary<string, string?>(), json: false)).Code.Should().Be(PrismAgentsCli.InvalidUsage);
        (await ExplainAsync([Write("broken.json", "{ \"Prism\": ")], new Dictionary<string, string?>(), json: false)).Code.Should().Be(PrismAgentsCli.InvalidUsage);
    }

    [Fact]
    public async Task Arrays_nulls_and_the_environment_option_are_read_as_a_host_reads_them()
    {
        var file = Write("lists.json", """
            { "Prism": { "Agents": { "Tenancy": { "Mode": "SingleTenant" }, "Tools": { "Allowed": [ "find_order", "refund_order" ] }, "Telemetry": null } } }
            """);
        var result = await ExplainAsync([file], new Dictionary<string, string?>(), json: false, hostEnvironment: "Development");
        result.Out.Should().Contain("Prism:Agents:Tools:Allowed:1 = refund_order  (file 'lists.json')");
        result.Code.Should().Be(PrismAgentsCli.Success, "in development the in-memory stores are allowed");
    }

    private string Write(string name, string json)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, json);
        return path;
    }

    private Task<(int Code, string Out, string Err)> ExplainAsync(string file) => ExplainAsync([file], new Dictionary<string, string?>(), json: true);

    private static async Task<(int Code, string Out, string Err)> ExplainAsync(string[] files, Dictionary<string, string?> environment, bool json, string? hostEnvironment = null)
    {
        var args = new List<string> { "config", "explain" };
        foreach (var file in files)
        {
            args.AddRange(["--config", file]);
        }

        if (json)
        {
            args.Add("--json");
        }

        if (hostEnvironment is { } name)
        {
            args.AddRange(["--environment", name]);
        }

        var output = new StringWriter();
        var error = new StringWriter();
        var code = await new CliHost(output, error, environment, new FakeTimeProvider(), Substitute.For<ICliDatabase>()).RunAsync(args, Ct);
        return (code, output.ToString(), error.ToString());
    }

    // A host built the way an application builds one, in production, with the same file: the errors its start stops on.
    private static async Task<IReadOnlyList<ConfigurationError>> StartAsync(string file)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production, DisableDefaults = true });
        builder.Configuration.AddJsonFile(file);
        builder.Services.AddPrismAgents(builder.Configuration);
        using var host = builder.Build();
        try
        {
            await host.StartAsync(Ct);
        }
        catch (AgentConfigurationException e)
        {
            return e.Errors;
        }

        await host.StopAsync(Ct);
        return [];
    }
}
