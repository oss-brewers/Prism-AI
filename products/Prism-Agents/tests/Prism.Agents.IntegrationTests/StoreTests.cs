using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Tenancy;

namespace Prism.Agents.IntegrationTests;

/// <summary>Values of runs, steps and commits for the integration tests of the PostgreSQL stores.</summary>
internal static class Make
{
    private static long _ticks = new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero).UtcTicks;

    public static DateTimeOffset Next() => new(Interlocked.Add(ref _ticks, TimeSpan.TicksPerMillisecond * 7), TimeSpan.Zero);

    public static TenantId Tenant(string prefix) => new($"{prefix}-{Guid.NewGuid().ToString("N")[..10]}");

    public static NewRun Run(SessionId? session = null, string agent = "support", string? key = null, DateTimeOffset? at = null)
    {
        var created = at ?? Next();
        var id = new RunId(Guid.NewGuid().ToString("N"));
        return new NewRun
        {
            Id = id,
            Session = session ?? new SessionId(Guid.NewGuid().ToString("N")),
            SessionDefaults = new NewSession { EntryAgent = agent, CreatedAt = created },
            AgentName = agent,
            AgentVersion = "1",
            ConfigHash = "c0ffee",
            IdempotencyKey = key,
            RequestHash = "request",
            Limits = RunLimits.Default,
            Input = [Message("user", "Where is my order?", created, id)],
            CreatedAt = created,
        };
    }

    public static NewMessage Message(string role, string text, DateTimeOffset at, RunId? run = null, int? step = null, int ordinal = 0) => new()
    {
        Run = run,
        Step = step,
        Ordinal = ordinal,
        Role = role,
        Content = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["text"] = text }),
        CreatedAt = at,
    };

    public static ModelResponseRecord Response() => new()
    {
        AgentName = "support",
        Model = "scripted/model",
        Response = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["text"] = "calling" }),
        Usage = new StepUsage { InputTokens = 100, OutputTokens = 20, Cost = 0.01m, Currency = "USD" },
        RequestManifest = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["instructions_sha256"] = "ab" }),
        StartedAt = Next(),
        RespondedAt = Next(),
    };

    public static ToolCallRecord Call(string id) => new()
    {
        CallId = id,
        Tool = "cancel_order",
        Risk = Tools.ToolRisk.StateChanging,
        Arguments = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["number"] = "ORD-1" }),
    };

    public static ToolResultRecord Result() => new() { Succeeded = true, Result = JsonSerializer.SerializeToElement("cancelled"), CompletedAt = Next() };

    public static AuditRecordDraft Audit(string call) => new()
    {
        ActorKind = "agent",
        ActorId = "support",
        Action = "tool.call",
        TargetKind = "tool",
        TargetId = call,
        Outcome = "succeeded",
        Details = new Dictionary<string, string> { ["arguments_sha256"] = "ab", ["étape"] = "0" },
        At = Next(),
    };

    public static StepCommit Commit(string writer, RunId run, int step, RunEnd? end = null) => new()
    {
        Writer = writer,
        Messages = [Message("assistant", "done", Next(), run, step)],
        Usage = new StepUsage { InputTokens = 100, OutputTokens = 20 },
        ActiveTime = TimeSpan.FromMilliseconds(1500),
        End = end,
        CommittedAt = Next(),
    };
}

/// <summary>WP-3.2: two connections commit the same step and exactly one wins; the loser reads <c>Superseded</c>; a commit repeated after a lost
/// acknowledgement reads <c>AlreadyCommitted</c> (adds to WP-1.3).</summary>
[Trait("Category", "Integration")]
public sealed class StepCommitTests(PostgresFixture db)
{
    [Fact]
    public async Task Two_hosts_commit_the_same_step_and_exactly_one_wins()
    {
        await using var first = PostgresFixture.StoresOver(db.AppConnectionString);
        await using var second = PostgresFixture.StoresOver(db.AppConnectionString);
        var tenant = Make.Tenant("commit");
        var run = (await first.Runs.CreateAsync(tenant, Make.Run(), default)).Run!;
        await first.Journal.RecordResponseAsync(tenant, run.Id, 0, Make.Response(), [], default);

        var results = await Task.WhenAll(
            Task.Run(async () => await first.Journal.CommitStepAsync(tenant, run.Id, 0, Make.Commit("host-1", run.Id, 0), default)),
            Task.Run(async () => await second.Journal.CommitStepAsync(tenant, run.Id, 0, Make.Commit("host-2", run.Id, 0), default)));

        results.Should().BeEquivalentTo([StepCommitResult.Committed, StepCommitResult.Superseded]);
        var winner = results[0] == StepCommitResult.Committed ? "host-1" : "host-2";
        (await second.Journal.ReadAsync(tenant, run.Id, 0, default)).Step!.CommittedBy.Should().Be(winner);
        (await first.Sessions.ReadMessagesAsync(tenant, run.Session, MessageRange.All, default).ToListAsync()).Should().HaveCount(2, "the input and the winner's one message");
    }

    [Fact]
    public async Task A_commit_repeated_after_a_lost_acknowledgement_is_already_committed_and_writes_nothing()
    {
        await using var stores = PostgresFixture.StoresOver(db.AppConnectionString);
        var tenant = Make.Tenant("commit");
        var run = (await stores.Runs.CreateAsync(tenant, Make.Run(), default)).Run!;
        await stores.Journal.RecordResponseAsync(tenant, run.Id, 0, Make.Response(), [], default);
        var commit = Make.Commit("host-1", run.Id, 0, new RunEnd { Reason = RunEndReason.Completed, Status = RunStatus.Completed, Output = "done", StructuredOutput = JsonSerializer.SerializeToElement(new { ok = true }) });
        (await stores.Journal.CommitStepAsync(tenant, run.Id, 0, commit, default)).Should().Be(StepCommitResult.Committed);

        (await stores.Journal.CommitStepAsync(tenant, run.Id, 0, commit, default)).Should().Be(StepCommitResult.AlreadyCommitted);

        var read = await stores.Runs.GetAsync(tenant, run.Id, default);
        (read!.NextStep, read.StepCount, read.Status, read.Output, read.StructuredOutput!.Value.GetProperty("ok").GetBoolean(), read.ActiveTime)
            .Should().Be((1, 1, RunStatus.Completed, "done", true, TimeSpan.FromMilliseconds(1500)));
        read.Cost.Should().BeNull("the commit reported no cost, and unknown is not zero");
        (await stores.Sessions.ReadMessagesAsync(tenant, run.Session, MessageRange.All, default).ToListAsync()).Should().HaveCount(2);
    }

    [Fact]
    public async Task A_step_of_a_state_changing_call_keeps_its_manifest_usage_and_attempts()
    {
        await using var stores = PostgresFixture.StoresOver(db.AppConnectionString);
        var tenant = Make.Tenant("journal");
        var run = (await stores.Runs.CreateAsync(tenant, Make.Run(), default)).Run!;
        var response = Make.Response();
        await stores.Journal.RecordResponseAsync(tenant, run.Id, 0, response, [Make.Call("c1")], default);
        (await stores.Journal.MarkCallStartedAsync(tenant, run.Id, 0, "c1", Make.Next(), default)).Should().Be(1);
        await stores.Journal.RecordResultAsync(tenant, run.Id, 0, "c1", Make.Result(), Make.Audit("c1"), default);

        var step = (await stores.Journal.ReadAsync(tenant, run.Id, 0, default)).Step!;

        step.Response.Should().BeEquivalentTo(response with { Response = step.Response.Response, RequestManifest = step.Response.RequestManifest });
        step.Response.RequestManifest!.Value.GetProperty("instructions_sha256").GetString().Should().Be("ab");
        var call = step.Calls.Single();
        (call.Risk, call.State, call.Attempts, call.Result!.Value.GetString(), call.ResultSha256!.Length).Should().Be((Tools.ToolRisk.StateChanging, ToolCallState.Completed, 1, "cancelled", 64));
        var audit = await stores.Audit.ReadAsync(tenant, AuditRange.All, default).SingleAsync();
        (audit.Run, audit.Details["étape"]).Should().Be((null, "0"));
        (await stores.Audit.VerifyAsync(tenant, AuditRange.All, default)).Intact.Should().BeTrue("a record whose details are not ASCII verifies");
    }
}

/// <summary>WP-3.2: two tenants on two databases keep each run's rows in its own (TEN-12); a tenant with no database is refused where one is required;
/// a data source is reused, not made per call.</summary>
[Trait("Category", "Integration")]
public sealed class TenantDatabaseResolverTests(PostgresFixture db)
{
    [Fact]
    public async Task Each_tenants_rows_are_in_its_own_database()
    {
        var (sharedOwner, sharedApp) = await db.NewMigratedDatabaseAsync();
        var (ownOwner, ownApp) = await db.NewMigratedDatabaseAsync();
        var (placed, shared) = (Make.Tenant("placed"), Make.Tenant("shared"));
        await using var stores = PostgresFixture.StoresOver(sharedApp, configure: o => o.TenantConnectionStrings[placed.Value] = ownApp);
        foreach (var database in await stores.Connections.ListDatabasesAsync(default))
        {
            await SchemaGuard.CheckAsync(database, new PostgreSqlStoreOptions(), default);
        }

        var placedRun = (await stores.Runs.CreateAsync(placed, Make.Run(), default)).Run!;
        var sharedRun = (await stores.Runs.CreateAsync(shared, Make.Run(), default)).Run!;

        (await PostgresFixture.ScalarAsync(ownOwner, "SELECT string_agg(tenant_id, ',') FROM prism_agents.runs")).Should().Be(placed.Value);
        (await PostgresFixture.ScalarAsync(sharedOwner, "SELECT string_agg(tenant_id, ',') FROM prism_agents.runs")).Should().Be(shared.Value);
        (await stores.Runs.GetAsync(placed, placedRun.Id, default)).Should().NotBeNull();
        (await stores.Runs.GetAsync(shared, sharedRun.Id, default)).Should().NotBeNull();
        (await stores.Connections.ListDatabasesAsync(default)).Should().HaveCount(2);
    }

    [Fact]
    public async Task A_tenant_with_no_database_is_refused_where_one_is_required()
    {
        await using var stores = PostgresFixture.StoresOver(db.AppConnectionString, configure: o => o.RequireTenantDatabase = true);
        var create = () => stores.Runs.CreateAsync(Make.Tenant("unplaced"), Make.Run(), default).AsTask();
        (await create.Should().ThrowAsync<PermanentPortException>()).Which.Message.Should().Contain("RequireTenantDatabase");
    }

    [Fact]
    public async Task A_data_source_is_reused_not_made_per_call()
    {
        var (_, ownApp) = await db.NewMigratedDatabaseAsync();
        var placed = Make.Tenant("placed");
        await using var stores = PostgresFixture.StoresOver(db.AppConnectionString, configure: o => o.TenantConnectionStrings[placed.Value] = ownApp);
        var first = await stores.Connections.ResolveAsync(placed, default);
        for (var i = 0; i < 5; i++)
        {
            await stores.Tenants.CreateAsync(placed, new NewTenant { CreatedAt = Make.Next() }, default);
            (await stores.Connections.ResolveAsync(placed, default)).Should().BeSameAs(first);
        }

        (await stores.Connections.ResolveAsync(Make.Tenant("other"), default)).Should().BeSameAs(stores.Connections.SharedDatabase);
    }
}

/// <summary>WP-3.5: a connection carries no tenant beyond its transaction: under contention on a pool of two connections, every operation sees its own
/// tenant's rows only (TEN-7; adds to WP-2.7).</summary>
[Trait("Category", "Integration")]
[Trait("Category", "Security")]
public sealed class TenantResourceIsolationTests(PostgresFixture db)
{
    [Fact]
    public async Task Pooled_connections_shared_by_tenants_never_show_one_tenant_another_tenants_rows()
    {
        await using var stores = PostgresFixture.StoresOver(new NpgsqlConnectionStringBuilder(db.AppConnectionString) { MaxPoolSize = 2 }.ConnectionString);
        var tenants = Enumerable.Range(0, 6).Select(_ => Make.Tenant("pool")).ToList();
        var runs = new Dictionary<TenantId, RunId>();
        foreach (var tenant in tenants)
        {
            runs[tenant] = (await stores.Runs.CreateAsync(tenant, Make.Run(), default)).Run!.Id;
        }

        var seen = await Task.WhenAll(Enumerable.Range(0, 120).Select(i => Task.Run(async () =>
        {
            var tenant = tenants[i % tenants.Count];
            var page = await stores.Runs.ListAsync(tenant, new RunQuery(), default);
            return (tenant, page.Items);
        })));

        seen.Should().OnlyContain(s => s.Items.Count == 1 && s.Items[0].Tenant == s.tenant && s.Items[0].Id == runs[s.tenant]);
    }
}

/// <summary>WP-3.2: the round trips of one step on the PostgreSQL stores, against the budget of design 02, section 12, counted by the stores' own
/// instrument: a read of the journal, T1, T3 and T4 for a call that can change state, and T5, each one round trip.</summary>
[Trait("Category", "Integration")]
public sealed class StepRoundTripTests(PostgresFixture db)
{
    [Fact]
    public async Task A_step_with_one_state_changing_call_costs_one_round_trip_per_write()
    {
        await using var stores = PostgresFixture.StoresOver(db.AppConnectionString);
        var tenant = Make.Tenant("budget");
        var run = (await stores.Runs.CreateAsync(tenant, Make.Run(), default)).Run!;
        using var trips = new RoundTrips(stores);

        await stores.Journal.ReadAsync(tenant, run.Id, 0, default);
        await stores.Journal.RecordResponseAsync(tenant, run.Id, 0, Make.Response(), [Make.Call("c1")], default);
        await stores.Journal.MarkCallStartedAsync(tenant, run.Id, 0, "c1", Make.Next(), default);
        await stores.Journal.RecordResultAsync(tenant, run.Id, 0, "c1", Make.Result(), Make.Audit("c1"), default);
        await stores.Journal.CommitStepAsync(tenant, run.Id, 0, Make.Commit("host", run.Id, 0), default);

        trips.ByOperation.Should().BeEquivalentTo(new Dictionary<string, long>
        {
            ["journal.read"] = 1,
            ["journal.record_response"] = 1,
            ["journal.mark_call_started"] = 1,
            ["journal.record_result"] = 1,
            ["journal.commit_step"] = 1,
        });
        trips.Durations.Should().HaveCount(5);
    }

    /// <summary>Collects the round trips and the store time the stores report.</summary>
    internal sealed class RoundTrips : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly Lock _gate = new();

        public RoundTrips(PostgreSqlStores stores)
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == PostgreSqlStores.MeterName && ReferenceEquals(instrument.Meter.Scope, stores))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
            {
                lock (_gate)
                {
                    var operation = (string)tags[0].Value!;
                    ByOperation[operation] = ByOperation.GetValueOrDefault(operation) + value;
                }
            });
            _listener.SetMeasurementEventCallback<double>((_, value, tags, _) =>
            {
                lock (_gate)
                {
                    Durations.Add(((string)tags[0].Value!, value));
                }
            });
            _listener.Start();
        }

        public Dictionary<string, long> ByOperation { get; } = [];

        public List<(string Operation, double Milliseconds)> Durations { get; } = [];

        public void Dispose() => _listener.Dispose();
    }
}

/// <summary>WP-3.2: the store time of a step at the 95th percentile, against the stores' part of the budget of design 02, section 12 (21 ms: the read,
/// T1, T3 and T4, and T5). Measured against the container of this run, which is not the reference deployment of design 13, section 9: a perf
/// test, run apart, that reports its numbers.</summary>
[Trait("Category", "Perf")]
public sealed class ReferenceDeploymentStepBenchmark(PostgresFixture db, ITestOutputHelper output)
{
    [Fact]
    public async Task The_store_time_of_a_step_stays_within_its_budget()
    {
        await using var stores = PostgresFixture.StoresOver(db.AppConnectionString);
        var tenant = Make.Tenant("bench");
        var times = new List<double>();
        for (var i = 0; i < 220; i++)
        {
            var run = (await stores.Runs.CreateAsync(tenant, Make.Run(), default)).Run!;
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            await stores.Journal.ReadAsync(tenant, run.Id, 0, default);
            await stores.Journal.RecordResponseAsync(tenant, run.Id, 0, Make.Response(), [Make.Call("c1")], default);
            await stores.Journal.MarkCallStartedAsync(tenant, run.Id, 0, "c1", Make.Next(), default);
            await stores.Journal.RecordResultAsync(tenant, run.Id, 0, "c1", Make.Result(), Make.Audit("c1"), default);
            await stores.Journal.CommitStepAsync(tenant, run.Id, 0, Make.Commit("host", run.Id, 0), default);
            if (i >= 20)
            {
                times.Add(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            }
        }

        times.Sort();
        var p50 = times[times.Count / 2];
        var p95 = times[(int)(times.Count * 0.95)];
        output.WriteLine($"PostgreSQL {db.ServerVersion}: store time of a step p50 {p50:F2} ms, p95 {p95:F2} ms over {times.Count} steps (budget 21 ms)");
        if (Environment.GetEnvironmentVariable("PRISM_AGENTS_REFERENCE_DEPLOYMENT") == "1")
        {
            // The budget holds on the reference deployment of design 13, section 9 (WP-9.1); elsewhere the numbers are reported, not judged.
            p95.Should().BeLessThan(21, "design 02, section 12 gives the stores 21 ms of a step at the 95th percentile");
        }
    }
}

/// <summary>WP-3.2: a host composed with <c>AddPostgreSqlStores</c> starts in production on durable stores, checks the schema before the engine's
/// start-up check writes the default tenant, and refuses a database that was not migrated; the versions of agents and the management reader work
/// on the shared database.</summary>
[Trait("Category", "Integration")]
public sealed class PostgreSqlCompositionTests(PostgresFixture db)
{
    [Fact]
    public async Task A_host_on_the_PostgreSQL_stores_starts_in_production_and_creates_its_tenant()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        using var host = Host(app);
        await host.StartAsync();

        host.Services.GetRequiredService<IRunStore>().Descriptor.Should().Be(PostgreSqlStores.Descriptor);
        host.Services.GetRequiredService<IAgentVersionStore>().Should().BeSameAs(host.Services.GetRequiredService<PostgreSqlStores>().AgentVersions);
        (await PostgresFixture.ScalarAsync(owner, "SELECT string_agg(tenant_id, ',') FROM prism_agents.tenants")).Should().Be("default");
        await host.StopAsync();
    }

    [Fact]
    public async Task A_host_against_a_database_that_was_not_migrated_refuses_to_start_and_writes_nothing()
    {
        var owner = await db.NewDatabaseAsync();
        await PostgresFixture.ExecuteAsync(owner, $"GRANT CONNECT ON DATABASE {new NpgsqlConnectionStringBuilder(owner).Database} TO {PostgresFixture.AppLogin}");
        using var host = Host(PostgresFixture.AppOf(owner));

        var start = () => host.StartAsync();

        (await start.Should().ThrowAsync<AgentConfigurationException>()).Which.Message.Should().Contain("prism-agents migrate");
    }

    [Fact]
    public async Task The_versions_of_agents_are_kept_in_the_shared_database()
    {
        await using var stores = PostgresFixture.StoresOver(db.AppConnectionString);
        var name = "agent-" + Guid.NewGuid().ToString("N")[..8];
        var definition = JsonElement.Parse("""{"z":1,"a":{"instructions":"Help."}}""");
        var first = await stores.AgentVersions.RecordAsync(new AgentVersionRecord { AgentName = name, Version = "1", ConfigHash = "h1", Definition = definition, FirstSeenAt = Make.Next(), LastSeenAt = Make.Next() }, default);
        var later = Make.Next();
        var again = await stores.AgentVersions.RecordAsync(first with { ConfigHash = "other", LastSeenAt = later }, default);
        await stores.AgentVersions.RecordAsync(first with { Version = "2", FirstSeenAt = Make.Next() }, default);

        (again.ConfigHash, again.LastSeenAt, again.FirstSeenAt).Should().Be(("h1", later, first.FirstSeenAt), "a conflict is the caller's to see, and only the last sighting moves");
        again.Definition.GetRawText().Should().Be(definition.GetRawText(), "the definition keeps the text its hash was made from");
        (await stores.AgentVersions.GetAsync(name, "1", default))!.LastSeenAt.Should().Be(later);
        (await stores.AgentVersions.ListAsync(name, default)).Select(v => v.Version).Should().Equal("1", "2");
        (await stores.AgentVersions.GetAsync(name, "9", default)).Should().BeNull();
    }

    [Fact]
    public async Task The_management_reader_reads_across_tenants_and_databases_in_one_keyset()
    {
        var (_, sharedApp) = await db.NewMigratedDatabaseAsync();
        var (_, ownApp) = await db.NewMigratedDatabaseAsync();
        var placed = Make.Tenant("placed");
        await using var stores = PostgresFixture.StoresOver(sharedApp, configure: o => o.TenantConnectionStrings[placed.Value] = ownApp);
        var tenants = new[] { placed, Make.Tenant("m"), Make.Tenant("m") };
        var created = new List<RunRecord>();
        foreach (var tenant in tenants)
        {
            await stores.Tenants.CreateAsync(tenant, new NewTenant { CreatedAt = Make.Next() }, default);
            for (var i = 0; i < 3; i++)
            {
                created.Add((await stores.Runs.CreateAsync(tenant, Make.Run(), default)).Run!);
            }
        }

        var scope = Scope();
        var pages = new List<RunRecord>();
        string? cursor = null;
        do
        {
            var page = await stores.Management.ListRunsAsync(scope, new ManagementRunQuery { Limit = 4, Cursor = cursor }, default);
            pages.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);

        pages.Select(r => r.Id).Should().Equal(created.OrderByDescending(r => r.CreatedAt).Select(r => r.Id));
        (await stores.Management.ListRunsAsync(scope, new ManagementRunQuery { Tenant = placed }, default)).Items.Should().HaveCount(3).And.OnlyContain(r => r.Tenant == placed);
        (await stores.Management.ListTenantsAsync(scope, new TenantQuery { Limit = 2 }, default)).Items.Should().HaveCount(2);
        var all = await stores.Management.ListTenantsAsync(scope, new TenantQuery(), default);
        all.Items.Select(t => t.Id).Should().BeEquivalentTo(tenants);
    }

    // The authorisation service of WP-3.6 makes a scope; until it exists, the test makes one the way that service will.
    private static ManagementScope Scope() => (ManagementScope)typeof(ManagementScope).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)[0]
        .Invoke(["test", "runs.read.all", "audit-1"]);

    private static IHost Host(string app)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Services.AddPrismAgents(o => o.Tenancy.SingleTenant()).AddPostgreSqlStores(configure: o =>
        {
            o.ConnectionString = app;
            o.AllowInsecureTransport = true;
            o.ManagementConnectionString = PostgresFixture.ManagementOf(app);
        });
        return builder.Build();
    }
}
