using System.Text.Json.Nodes;
using AwesomeAssertions;
using Prism.Agents.Cli;
using Prism.Agents.Storage;

namespace Prism.Agents.IntegrationTests;

/// <summary>WP-3.11, <c>CliDatabaseTests</c> (design 11, section 10; STO-6, SEC-15): the tool alone creates a database, verifies an audit chain
/// and names the first bad sequence, exports and verifies an export, and purges with an anchor; on PostgreSQL in a container.</summary>
[Trait("Category", "Integration")]
public sealed class CliDatabaseTests(PostgresFixture db)
{
    [Fact]
    public async Task Migrate_creates_an_empty_database_and_dry_run_changes_nothing()
    {
        var owner = await db.NewDatabaseAsync();

        var plain = await RunAsync("migrate", "--connection", owner);
        var dry = await RunAsync("migrate", "--connection", owner, "--dry-run", "--json", "--allow-insecure-transport");
        (await PostgresFixture.ScalarAsync(owner, "SELECT to_regclass('prism_agents.schema_info') IS NULL")).Should().Be(true, "a dry run changes nothing");
        var applied = await RunAsync("migrate", "--connection", owner, "--json", "--allow-insecure-transport");
        var again = await RunAsync("migrate", "--connection", owner, "--allow-insecure-transport");

        // WP-9.4, R-15: the owner's connection is held to the TLS rule; the container has no TLS, so plain text needs the tool's own opt-in.
        plain.Code.Should().NotBe(0);
        (plain.Out + plain.Err).Should().Contain("TLS").And.Contain("--allow-insecure-transport");
        dry.Code.Should().Be(0);
        JsonNode.Parse(dry.Out)!["pending"]!.AsArray().Select(n => (string?)n).Should().Equal(MigrationScriptNames());
        applied.Code.Should().Be(0);
        JsonNode.Parse(applied.Out)!["applied"]!.AsArray().Select(n => (string?)n).Should().Equal(MigrationScriptNames());
        (await PostgresFixture.ScalarAsync(owner, "SELECT version FROM prism_agents.schema_info")).Should().Be(Stores.PostgreSql.MigrationRunner.SchemaVersion);
        again.Out.Should().Contain("no script applied");
        (dry.Out + applied.Out + again.Out).Should().NotContain("Password=", "no output names the connection");
    }

    [Fact]
    public async Task Audit_verify_passes_on_a_good_chain_and_fails_with_the_sequence_on_a_bad_one()
    {
        var tenant = AuditFixtures.NewTenant();
        await AuditFixtures.AppendAsync(db.Stores.PostgreSql.Audit, tenant, 4);

        var good = await RunAsync("audit", "verify", "--connection", db.AppConnectionString, "--tenant", tenant.Value, "--allow-insecure-transport", "--json");
        await PostgresFixture.ExecuteAsync(db.OwnerConnectionString, "UPDATE prism_agents.audit_records SET target_id = 'forged' WHERE tenant_id = $1 AND sequence = 3", tenant.Value);
        var bad = await RunAsync("audit", "verify", "--connection", db.AppConnectionString, "--tenant", tenant.Value, "--allow-insecure-transport");

        good.Code.Should().Be(0);
        ((bool?)JsonNode.Parse(good.Out)!["intact"], (long?)JsonNode.Parse(good.Out)!["checked"]).Should().Be((true, 4L));
        bad.Code.Should().Be(PrismAgentsCli.Failure);
        bad.Out.Should().Contain("broken at sequence 3");
        var chain = await db.Stores.PostgreSql.Audit.ReadAsync(tenant, AuditRange.All, TestContext.Current.CancellationToken).ToListAsync(TestContext.Current.CancellationToken);
        chain.Where(r => r.Action == "audit.verify").Select(r => (r.ActorKind, r.ActorId, r.Outcome)).Should()
            .Equal(("service", "prism-agents-cli", "succeeded"), ("service", "prism-agents-cli", "failed"));
    }

    [Fact]
    public async Task Audit_export_writes_an_export_that_audit_verify_verifies_by_itself()
    {
        var tenant = AuditFixtures.NewTenant();
        await AuditFixtures.AppendAsync(db.Stores.PostgreSql.Audit, tenant, 5);
        var path = Path.Combine(Path.GetTempPath(), $"prism-agents-cli-{Guid.NewGuid():N}.ndjson");
        try
        {
            var export = await RunAsync("audit", "export", "--connection", db.AppConnectionString, "--tenant", tenant.Value, "--from", "2", "--to", "4", "--output", path,
                "--allow-insecure-transport");
            var verify = await RunAsync("audit", "verify", "--file", path);

            export.Code.Should().Be(0);
            export.Out.Should().Contain("Exported 3 record(s)");
            (verify.Code, verify.Out.Trim()).Should().Be((0, "The chain is intact: 3 record(s) verified."));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Audit_purge_removes_whole_months_and_leaves_a_chain_that_verifies()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app);
        var tenant = AuditFixtures.NewTenant();
        await AuditFixtures.AppendAsync(stores.Audit, tenant, 3, new DateTimeOffset(2023, 6, 1, 0, 0, 0, TimeSpan.Zero));
        await AuditFixtures.AppendAsync(stores.Audit, tenant, 2, new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero));

        var unsafeTransport = await RunAsync("audit", "purge", "--connection", owner, "--before", "2024-01-20");
        var purge = await RunAsync("audit", "purge", "--connection", owner, "--before", "2024-01-20", "--json", "--allow-insecure-transport");
        var verify = await RunAsync("audit", "verify", "--connection", app, "--tenant", tenant.Value, "--allow-insecure-transport");

        unsafeTransport.Code.Should().NotBe(0, "a plain-text owner's connection is refused without the opt-in (WP-9.4, R-15)");
        purge.Code.Should().Be(0);
        var purged = JsonNode.Parse(purge.Out)!["tenants"]!.AsArray().Single()!;
        ((string?)purged["tenant"], (long?)purged["anchorSequence"], (long?)purged["removed"]).Should().Be((tenant.Value, 3L, 3L));
        (verify.Code, verify.Out.Trim()).Should().Be((0, "The chain is intact: 2 record(s) verified."));
        var refused = await RunAsync("audit", "purge", "--connection", app, "--before", "2024-01-20", "--allow-insecure-transport");
        refused.Code.Should().Be(PrismAgentsCli.Failure, "the runtime role cannot purge");
    }

    [Fact]
    public async Task Retention_purge_deletes_the_runs_past_retention_and_keeps_the_others()
    {
        // WP-3.10: what RetentionTests expects, through the tool, on PostgreSQL: a finished run past its retention goes with its files; a run
        // within it and a run in flight stay; audit records are untouched.
        var (_, app) = await db.NewMigratedDatabaseAsync();
        var past = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow.AddDays(-10));
        await using var stores = PostgresFixture.StoresOver(app, past);
        var tenant = Make.Tenant("retention");
        await stores.Tenants.CreateAsync(tenant, new NewTenant { CreatedAt = past.GetUtcNow() }, default);
        var old = (await stores.Runs.CreateAsync(tenant, Make.Run(at: past.GetUtcNow()), default)).Run!;
        await stores.Runs.ProjectAsync(tenant, old.Id, Ended(past.GetUtcNow()), default);
        await stores.Files.WriteAsync(tenant, Streams.File(old.Id), new MemoryStream([1, 2, 3]), default);
        var live = (await stores.Runs.CreateAsync(tenant, Make.Run(at: past.GetUtcNow()), default)).Run!;
        await AuditFixtures.AppendAsync(stores.Audit, tenant, 2);
        past.SetUtcNow(DateTimeOffset.UtcNow);
        var recent = (await stores.Runs.CreateAsync(tenant, Make.Run(at: past.GetUtcNow()), default)).Run!;
        await stores.Runs.ProjectAsync(tenant, recent.Id, Ended(past.GetUtcNow()), default);

        var purge = await RunAsync("retention", "purge", "--connection", app, "--management-connection", PostgresFixture.ManagementOf(app), "--allow-insecure-transport", "--runs-days", "5", "--json");

        purge.Code.Should().Be(0, purge.Out + purge.Err);
        ((long?)JsonNode.Parse(purge.Out)!["runs"]).Should().Be(1);
        (await stores.Runs.GetAsync(tenant, old.Id, default)).Should().BeNull();
        (await stores.Files.ListAsync(tenant, new FileQuery(), default)).Items.Should().BeEmpty();
        (await stores.Runs.GetAsync(tenant, live.Id, default)).Should().NotBeNull("a run in flight is never past retention");
        (await stores.Runs.GetAsync(tenant, recent.Id, default)).Should().NotBeNull();
        (await stores.Audit.VerifyAsync(tenant, AuditRange.All, default)).Should().Match<AuditVerification>(v => v.Intact && v.Checked == 2);
        var one = await RunAsync("retention", "purge", "--connection", app, "--allow-insecure-transport", "--tenant", tenant.Value, "--runs-days", "1");
        (one.Code, one.Out.Trim()).Should().Be((0, "Purged 1 tenant(s): 0 run(s), 0 session(s) and 0 file(s) deleted."));
    }

    private static RunProjection Ended(DateTimeOffset at) => new()
    {
        Status = Runs.RunStatus.Completed,
        Sequence = 1,
        At = at,
        End = new RunEnd { Status = Runs.RunStatus.Completed, Reason = Runs.RunEndReason.Completed, Output = "done" },
    };

    private static IEnumerable<string> MigrationScriptNames() => Stores.PostgreSql.MigrationRunner.Scripts().Select(s => s.Name);

    private static async Task<(int Code, string Out, string Err)> RunAsync(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var code = await PrismAgentsCli.RunAsync(args, output, error, new Dictionary<string, string?>(), TestContext.Current.CancellationToken);
        return (code, output.ToString(), error.ToString());
    }
}
