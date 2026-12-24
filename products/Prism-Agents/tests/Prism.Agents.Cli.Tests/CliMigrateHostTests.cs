using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Hosting;
using Prism.Agents.Stores.PostgreSql;

namespace Prism.Agents.Cli.Tests;

/// <summary>WP-4.12 (design 02, section 8; STO-6): <c>prism-agents migrate</c> with the host's composition migrates, after the schema
/// <c>prism_agents</c> and with the same owner's connection, every schema that the composition adds, such as the run host's
/// <c>prism_workflow</c>; without a host, or when it applies only part of <c>prism_agents</c>, it migrates <c>prism_agents</c> alone.</summary>
[Trait("Category", "Component")]
public sealed class CliMigrateHostTests
{
    private const string Owner = "Host=db;Username=owner;Password=owner-secret-1";

    private readonly ICliDatabase _database = Substitute.For<ICliDatabase>();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));
    private readonly RecordingMigration _workflow = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Migrate_with_the_host_migrates_the_schemas_its_composition_adds_after_its_own_with_the_owners_connection()
    {
        _database.MigrateAsync(Owner, _time.GetUtcNow(), null, false, Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _workflow.Calls.Should().BeEmpty("prism_agents is migrated first");
            return new MigrationResult(["V0001__baseline.sql"], 24, "1.0");
        });

        var (code, output, _) = await RunAsync([], "migrate", "--connection", Owner, "--host", "host.dll", "--json");

        code.Should().Be(PrismAgentsCli.Success);
        _workflow.Calls.Should().Equal([Owner], "the run host's schema is migrated with the owner's connection");
        var component = JsonNode.Parse(output)!["components"]!.AsArray().Should().ContainSingle().Subject!;
        (component["component"]!.GetValue<string>(), component["applied"]!.AsArray().Count).Should().Be(("prism_workflow", 3));
    }

    [Fact]
    public async Task Migrate_names_the_host_from_the_environment_and_says_what_each_schema_applied()
    {
        _database.MigrateAsync(default!, default, default, default, default).ReturnsForAnyArgs(new MigrationResult([], 0, "1.0"));

        var (code, output, _) = await RunAsync(new() { [ComposedServices.HostVariable] = "host.dll" }, "migrate", "--connection", Owner);

        code.Should().Be(PrismAgentsCli.Success);
        output.Should().Contain("no script applied").And.Contain("Applied 3 script(s) of the schema prism_workflow");
        _workflow.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task Migrate_without_a_host_or_up_to_a_script_migrates_prism_agents_alone()
    {
        _database.MigrateAsync(default!, default, default, default, default).ReturnsForAnyArgs(new MigrationResult([], 0, "1.0"));

        (await RunAsync([], "migrate", "--connection", Owner)).Code.Should().Be(PrismAgentsCli.Success);
        (await RunAsync([], "migrate", "--connection", Owner, "--to", "2", "--host", "host.dll")).Code.Should().Be(PrismAgentsCli.Success);
        (await RunAsync([], "migrate", "--connection", Owner, "--dry-run", "--host", "host.dll")).Code.Should().Be(PrismAgentsCli.Success);

        _workflow.Calls.Should().BeEmpty("a partial migration of prism_agents, and a dry run, migrate no other schema");
    }

    private async Task<(int Code, string Out, string Err)> RunAsync(Dictionary<string, string?> environment, params string[] args)
    {
        var output = new StringWriter { NewLine = "\n" };
        var error = new StringWriter { NewLine = "\n" };
        var composition = new TestComposition(b => b.Services.AddSingleton<ISchemaMigration>(_workflow));
        var host = new CliHost(output, error, environment, _time, _database) { Loader = new Loader(composition) };
        var code = await host.RunAsync(args, Ct);
        return (code, output.ToString(), error.ToString());
    }

    private sealed class Loader(IPrismAgentsComposition composition) : ICompositionLoader
    {
        public IPrismAgentsComposition Load(string path, string? typeName) => composition;
    }

    private sealed class RecordingMigration : ISchemaMigration
    {
        public List<string> Calls { get; } = [];

        public string Component => "prism_workflow";

        public ValueTask<IReadOnlyList<string>> MigrateAsync(string ownerConnectionString, CancellationToken ct)
        {
            Calls.Add(ownerConnectionString);
            return ValueTask.FromResult<IReadOnlyList<string>>(["0001_initial", "0002_row_level_security", "0003_messaging"]);
        }
    }
}
