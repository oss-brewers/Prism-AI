using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Audit;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Cli.Tests;

/// <summary>WP-3.11, <c>CliTests</c> (design 11, section 10): each command parses its options, an unknown option exits with 2, help lists every
/// command, JSON output is valid, and no secret is printed; the database is a substitute.</summary>
[Trait("Category", "Component")]
public sealed class CliTests
{
    private const string Owner = "Host=db;Username=owner;Password=owner-secret-1";
    private const string App = "Host=db;Username=app;Password=app-secret-2";

    private readonly ICliDatabase _database = Substitute.For<ICliDatabase>();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Help_lists_every_command_and_no_command_is_invalid_usage()
    {
        var help = await RunAsync("--help");
        help.Code.Should().Be(PrismAgentsCli.Success);
        foreach (var command in CliHost.Commands)
        {
            help.Out.Should().Contain(command.Words);
        }

        help.Out.Should().Contain("migrate").And.Contain("audit verify").And.Contain("audit export").And.Contain("audit purge").And.Contain("retention purge")
            .And.Contain("content rekey").And.Contain("config explain");
        (await RunAsync()).Code.Should().Be(PrismAgentsCli.InvalidUsage);
        (await RunAsync("help", "audit", "purge")).Out.Should().Contain("--retention-months");
    }

    [Fact]
    public async Task A_commands_help_lists_its_options()
    {
        var help = await RunAsync("migrate", "--help");
        (help.Code, help.Out).Should().Match<(int Code, string Out)>(h => h.Code == 0 && h.Out.Contains("--dry-run") && h.Out.Contains("--to <value>") && h.Out.Contains("--json"));
    }

    [Theory]
    [InlineData("migrate", "--bogus")]
    [InlineData("audit", "verify", "--tenant", "acme", "--frm", "2")]
    [InlineData("config", "explain", "--configuration", "x.json")]
    [InlineData("audit", "export", "stray")]
    [InlineData("frobnicate")]
    [InlineData("audit")]
    public async Task An_unknown_option_or_command_exits_with_2(params string[] args)
    {
        var result = await RunAsync(args);
        result.Code.Should().Be(PrismAgentsCli.InvalidUsage);
        result.Err.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("migrate", "--to")]
    [InlineData("migrate", "--connection", "x", "--to", "zero")]
    [InlineData("migrate", "--connection", "x", "--to", "0")]
    [InlineData("migrate", "--dry-run", "--dry-run", "--connection", "x")]
    [InlineData("audit", "verify", "--connection", "x")]
    [InlineData("audit", "verify", "--connection", "x", "--tenant", "not a tenant!")]
    [InlineData("audit", "verify", "--connection", "x", "--tenant", "acme", "--from", "5", "--to", "2")]
    [InlineData("audit", "verify", "--file", "x.ndjson", "--tenant", "acme")]
    [InlineData("audit", "export", "--connection", "x", "--tenant", "acme")]
    [InlineData("audit", "purge", "--connection", "x", "--before", "yesterday")]
    [InlineData("audit", "purge", "--connection", "x", "--before", "2025-01-01", "--retention-months", "3")]
    [InlineData("audit", "purge", "--before", "2025-01-01")]
    public async Task A_missing_or_malformed_value_exits_with_2(params string[] args)
    {
        (await RunAsync(args)).Code.Should().Be(PrismAgentsCli.InvalidUsage);
    }

    [Fact]
    public async Task Migrate_parses_its_options_and_prints_what_it_applied()
    {
        _database.MigrateAsync(Owner, _time.GetUtcNow(), 2, Arg.Any<CancellationToken>()).Returns(new MigrationResult(["V0001__baseline.sql", "V0002__x.sql"], 24, "1.0"));

        var result = await RunAsync("migrate", "--connection", Owner, "--to", "2");

        result.Code.Should().Be(0);
        result.Out.Should().Contain("Applied 2 script(s)").And.Contain("V0002__x.sql").And.Contain("24 audit partition(s)");
        await _database.Received(1).MigrateAsync(Owner, _time.GetUtcNow(), 2, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Migrate_on_a_current_database_says_so_and_dry_run_changes_nothing()
    {
        _database.MigrateAsync(default!, default, default, default).ReturnsForAnyArgs(new MigrationResult([], 0, "1.0"));
        _database.PendingAsync(Owner, Arg.Any<CancellationToken>()).Returns([new MigrationScript(3, "V0003__a.sql", "", new string('a', 64)), new MigrationScript(4, "V0004__b.sql", "", new string('b', 64))]);

        (await RunAsync("migrate", "--connection", Owner)).Out.Should().Contain("no script applied");
        var dry = await RunAsync("migrate", "--connection=" + Owner, "--dry-run", "--to", "3");
        dry.Out.Should().Contain("1 script(s) pending").And.Contain("V0003__a.sql").And.NotContain("V0004");
        await _database.ReceivedWithAnyArgs(1).MigrateAsync(default!, default, default, default);
        _database.PendingAsync(Owner, Arg.Any<CancellationToken>()).Returns([]);
        (await RunAsync("migrate", "--connection", Owner, "--dry-run")).Out.Should().Contain("no script is pending");
    }

    [Fact]
    public async Task The_connection_may_come_from_the_environment()
    {
        _database.PendingAsync(App, Arg.Any<CancellationToken>()).Returns([]);
        var result = await RunAsync(new Dictionary<string, string?> { [CliHost.ConnectionVariable] = App }, "migrate", "--dry-run");
        result.Code.Should().Be(0);
        (await RunAsync("migrate", "--dry-run")).Err.Should().Contain(CliHost.ConnectionVariable);
    }

    [Fact]
    public async Task Audit_verify_of_a_tenant_passes_on_a_good_chain_and_fails_with_the_sequence_on_a_bad_one()
    {
        _database.VerifyAsync(App, true, new TenantId("acme"), new AuditRange { FromSequence = 2, ToSequence = 9 }, _time, Arg.Any<CancellationToken>())
            .Returns(new AuditVerification(true, 8));
        _database.VerifyAsync(App, false, new TenantId("globex"), AuditRange.All, _time, Arg.Any<CancellationToken>())
            .Returns(new AuditVerification(false, 3, 3, "The record 3 does not match its hash: it was changed."));

        var good = await RunAsync("audit", "verify", "--connection", App, "--tenant", "acme", "--from", "2", "--to", "9", "--allow-insecure-transport");
        var bad = await RunAsync("audit", "verify", "--connection", App, "--tenant", "globex", "--json");

        (good.Code, good.Out.Trim()).Should().Be((0, "The chain is intact: 8 record(s) verified."));
        bad.Code.Should().Be(PrismAgentsCli.Failure);
        var json = JsonNode.Parse(bad.Out)!;
        ((bool?)json["intact"], (long?)json["firstBrokenSequence"], (string?)json["tenant"], (bool?)json["succeeded"]).Should().Be((false, 3L, "globex", false));
        (await RunAsync("audit", "verify", "--connection", App, "--tenant", "globex")).Out.Should().Contain("broken at sequence 3");
    }

    [Fact]
    public async Task Audit_verify_reads_the_system_chain()
    {
        _database.VerifyAsync(App, false, TenantId.System, AuditRange.All, _time, Arg.Any<CancellationToken>()).Returns(new AuditVerification(true, 1));
        (await RunAsync("audit", "verify", "--connection", App, "--tenant", "$system")).Code.Should().Be(0);
    }

    [Fact]
    public async Task Audit_verify_of_a_file_verifies_an_export_by_itself()
    {
        var path = await ExportFileAsync(3);
        try
        {
            var good = await RunAsync("audit", "verify", "--file", path, "--json");
            good.Code.Should().Be(0);
            ((long?)JsonNode.Parse(good.Out)!["checked"]).Should().Be(3);
            var lines = (await File.ReadAllLinesAsync(path, Ct)).ToList();
            lines.RemoveAt(2);
            await File.WriteAllTextAsync(path, string.Concat(lines.Select(l => l + "\n")), Ct);
            var bad = await RunAsync("audit", "verify", "--file", path);
            (bad.Code, bad.Out).Should().Match<(int Code, string Out)>(b => b.Code == 1 && b.Out.Contains("broken at sequence 2"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Audit_export_writes_a_file_or_the_standard_output()
    {
        _database.ExportAsync(App, false, new TenantId("acme"), Arg.Any<AuditRange>(), Arg.Any<Stream>(), _time, Arg.Any<CancellationToken>()).Returns(call =>
        {
            call.Arg<Stream>().Write("{\"kind\":\"anchor\"}\n"u8);
            return new AuditExportSummary(2, 0, 2, new string('d', 64));
        });
        var path = Path.Combine(Path.GetTempPath(), $"prism-agents-export-{Guid.NewGuid():N}.ndjson");
        try
        {
            var file = await RunAsync("audit", "export", "--connection", App, "--tenant", "acme", "--output", path);
            file.Out.Should().Contain("Exported 2 record(s)").And.Contain(new string('d', 64));
            (await File.ReadAllTextAsync(path, Ct)).Should().Be("{\"kind\":\"anchor\"}\n");
        }
        finally
        {
            File.Delete(path);
        }

        var stdout = await RunAsync("audit", "export", "--connection", App, "--tenant", "acme", "--output", "-", "--from", "1", "--to", "2");
        stdout.Out.Should().Be("{\"kind\":\"anchor\"}\n");
        await _database.Received().ExportAsync(App, false, new TenantId("acme"), new AuditRange { FromSequence = 1, ToSequence = 2 }, Arg.Any<Stream>(), _time, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Audit_purge_takes_a_date_or_a_retention_and_names_the_anchors()
    {
        var summary = new AuditPurgeSummary(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero), [new AuditPurgeResult(new TenantId("acme"), 41, new string('e', 64), 41)],
            ["audit_records_y2024m12"]);
        _database.PurgeAsync(default!, default, default, default).ReturnsForAnyArgs(summary);

        var byDate = await RunAsync("audit", "purge", "--connection", Owner, "--before", "2025-01-15");
        var byRetention = await RunAsync("audit", "purge", "--connection", Owner, "--retention-months", "6", "--tenant", "acme", "--json");
        var byDefault = await RunAsync("audit", "purge", "--connection", Owner);

        byDate.Out.Should().Contain("acme: 41 record(s)").And.Contain("sequence 41").And.Contain("audit_records_y2024m12");
        await _database.Received(1).PurgeAsync(Owner, new DateTimeOffset(2025, 1, 15, 0, 0, 0, TimeSpan.Zero), null, Arg.Any<CancellationToken>());
        await _database.Received(1).PurgeAsync(Owner, _time.GetUtcNow().AddMonths(-6), new TenantId("acme"), Arg.Any<CancellationToken>());
        await _database.Received(1).PurgeAsync(Owner, _time.GetUtcNow().AddMonths(-AuditCommands.DefaultRetentionMonths), null, Arg.Any<CancellationToken>());
        ((string?)JsonNode.Parse(byRetention.Out)!["tenants"]![0]!["anchorHash"]).Should().Be(new string('e', 64));
        byDefault.Code.Should().Be(0);
    }

    [Theory]
    [InlineData("eval", "--set", "cases.json")]
    public async Task A_command_whose_work_package_has_not_arrived_says_so_and_fails(params string[] args)
    {
        var result = await RunAsync(args);
        (result.Code, result.Out).Should().Match<(int Code, string Out)>(r => r.Code == PrismAgentsCli.Failure && r.Out.Contains("not available yet"));
    }

    [Fact]
    public async Task Retention_purge_runs_the_retention_service_with_the_periods_given_and_reports_what_it_deleted()
    {
        // WP-3.10: the command runs RetentionService once over the stores' own connection, every tenant or one.
        _database.PurgeRetentionAsync(default!, default, default!, default, default!, default)
            .ReturnsForAnyArgs(new Lifecycle.RetentionResult { Ran = true, Tenants = 2, Runs = 5, Sessions = 1, Files = 3 });

        var all = await RunAsync("retention", "purge", "--connection", App, "--runs-days", "30", "--unfinished-files-hours", "6");
        var one = await RunAsync("retention", "purge", "--connection", App, "--tenant", "acme", "--json");

        (all.Code, all.Out.Trim()).Should().Be((PrismAgentsCli.Success, "Purged 2 tenant(s): 5 run(s), 1 session(s) and 3 file(s) deleted."));
        await _database.Received(1).PurgeRetentionAsync(App, false, Arg.Is<RetentionOptions>(o => o.Runs == TimeSpan.FromDays(30) && o.UnfinishedFiles == TimeSpan.FromHours(6)),
            null, _time, Arg.Any<CancellationToken>());
        await _database.Received(1).PurgeRetentionAsync(App, false, Arg.Is<RetentionOptions>(o => o.Runs == TimeSpan.FromDays(90)), new TenantId("acme"), _time,
            Arg.Any<CancellationToken>());
        ((long?)JsonNode.Parse(one.Out)!["runs"], (string?)JsonNode.Parse(one.Out)!["tenant"]).Should().Be((5L, "acme"));
    }

    [Fact]
    public async Task Retention_purge_fails_when_another_process_holds_the_lock_or_a_tenant_failed_and_refuses_a_bad_option()
    {
        _database.PurgeRetentionAsync(default!, default, default!, default, default!, default).ReturnsForAnyArgs(
            new Lifecycle.RetentionResult { Ran = false },
            new Lifecycle.RetentionResult { Ran = true, Tenants = 1, Failed = [new TenantId("acme")] });

        var held = await RunAsync("retention", "purge", "--connection", App);
        var failed = await RunAsync("retention", "purge", "--connection", App);
        var bad = await RunAsync("retention", "purge", "--connection", App, "--runs-days", "0");
        var tenant = await RunAsync("retention", "purge", "--connection", App, "--tenant", "not a tenant");

        (held.Code, held.Out).Should().Match<(int Code, string Out)>(r => r.Code == PrismAgentsCli.Failure && r.Out.Contains("Another process is running retention"));
        (failed.Code, failed.Out).Should().Match<(int Code, string Out)>(r => r.Code == PrismAgentsCli.Failure && r.Out.Contains("acme"));
        (bad.Code, tenant.Code).Should().Be((PrismAgentsCli.InvalidUsage, PrismAgentsCli.InvalidUsage));
    }

    [Fact]
    public async Task A_failure_exits_with_1_and_masks_a_password_in_its_message()
    {
        _database.PendingAsync(default!, default).ReturnsForAnyArgs<Task<IReadOnlyList<MigrationScript>>>(_ =>
            throw new InvalidOperationException("could not connect with Host=db;Username=owner;Password=owner-secret-1"));

        var text = await RunAsync("migrate", "--connection", Owner, "--dry-run");
        var json = await RunAsync("migrate", "--connection", Owner, "--dry-run", "--json");

        text.Code.Should().Be(PrismAgentsCli.Failure);
        text.Err.Should().Contain("Password=***").And.NotContain("owner-secret-1");
        ((bool?)JsonNode.Parse(json.Out)!["succeeded"]).Should().BeFalse();
        (json.Out + json.Err).Should().NotContain("owner-secret-1");
    }

    [Fact]
    public async Task Every_commands_json_output_is_one_valid_document()
    {
        _database.PendingAsync(default!, default).ReturnsForAnyArgs([]);
        _database.VerifyAsync(default!, default, default, default!, default!, default).ReturnsForAnyArgs(new AuditVerification(true, 0));
        _database.PurgeAsync(default!, default, default, default).ReturnsForAnyArgs(new AuditPurgeSummary(DateTimeOffset.UnixEpoch, [], []));
        _database.PurgeRetentionAsync(default!, default, default!, default, default!, default).ReturnsForAnyArgs(new Lifecycle.RetentionResult { Ran = true });
        string[][] lines =
        [
            ["migrate", "--connection", Owner, "--dry-run", "--json"],
            ["audit", "verify", "--connection", App, "--tenant", "acme", "--json"],
            ["audit", "purge", "--connection", Owner, "--json"],
            ["retention", "purge", "--connection", App, "--json"],
            ["config", "explain", "--json", "--no-environment-variables"],
        ];
        foreach (var line in lines)
        {
            var result = await RunAsync(line);
            var document = JsonDocument.Parse(result.Out);
            document.RootElement.GetProperty("command").GetString().Should().NotBeNullOrEmpty();
            document.RootElement.GetProperty("succeeded").ValueKind.Should().BeOneOf(JsonValueKind.True, JsonValueKind.False);
        }
    }

    [Fact]
    public async Task The_scrubber_masks_every_kind_of_secret_pair()
    {
        CliHost.Scrub("Host=x;Password=p1;Pwd=p2; token = t3, api_key=k4 Secret=s5 password=\"q 6\"").Should()
            .Be("Host=x;Password=***;Pwd=***; token=***, api_key=*** Secret=*** password=***");
        await Task.CompletedTask;
    }

    internal async Task<(int Code, string Out, string Err)> RunAsync(params string[] args) => await RunAsync(new Dictionary<string, string?>(), args);

    internal async Task<(int Code, string Out, string Err)> RunAsync(Dictionary<string, string?> environment, params string[] args)
    {
        var output = new StringWriter { NewLine = "\n" };
        var error = new StringWriter { NewLine = "\n" };
        var code = await new CliHost(output, error, environment, _time, _database).RunAsync(args, Ct);
        return (code, output.ToString(), error.ToString());
    }

    private static async Task<string> ExportFileAsync(int records)
    {
        var store = new Storage.InMemory.InMemoryStores(TimeProvider.System).Audit;
        for (var i = 0; i < records; i++)
        {
            await store.AppendAsync(new TenantId("acme"), new AuditRecordDraft
            {
                ActorKind = AuditActorKinds.Agent,
                ActorId = "support",
                Action = AuditActions.ToolCall,
                TargetKind = "tool",
                TargetId = $"t{i}",
                Outcome = AuditOutcomes.Succeeded,
                At = DateTimeOffset.UnixEpoch.AddDays(i),
            }, Ct);
        }

        var path = Path.Combine(Path.GetTempPath(), $"prism-agents-export-{Guid.NewGuid():N}.ndjson");
        await using var file = File.Create(path);
        await AuditExport.WriteAsync(store, new TenantId("acme"), AuditRange.All, file, TimeProvider.System, Ct);
        return path;
    }
}
