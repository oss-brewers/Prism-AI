using System.Text.Json;
using Prism.Agents.Conformance.Stores;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;

namespace Prism.Agents.Conformance.Isolation;

/// <summary>What the seed wrote for one tenant: the identifiers that the other tenant tries.</summary>
/// <param name="Tenant">The tenant.</param>
/// <param name="Run">Its run, one step committed and a second responded with a call that waits.</param>
/// <param name="Session">The run's session.</param>
/// <param name="File">A file of the run.</param>
/// <param name="Messages">How many messages the session holds.</param>
/// <param name="AuditRecords">How many records the tenant's chain holds.</param>
public sealed record SeededTenant(TenantId Tenant, RunId Run, SessionId Session, FileId File, long Messages, long AuditRecords);

/// <summary>Two tenants with data of the same shape in every store (design 09, section 4; WP-3.5): a tenant record, settings and a quota, a session with
/// messages, a run whose journal holds a committed step with calls, a decision and results, and a second step that waits for a decision, audit
/// records, and a file. Both runs use the same idempotency key, so that a lookup by key shows whose run it finds.</summary>
/// <param name="First">The first tenant's data.</param>
/// <param name="Second">The second tenant's data.</param>
public sealed record TwoTenantSeed(SeededTenant First, SeededTenant Second)
{
    /// <summary>The idempotency key both runs carry.</summary>
    public const string SharedKey = "tck-shared-key";

    /// <summary>Seeds the two tenants of a fixture through the stores.</summary>
    /// <param name="stores">The stores under test.</param>
    /// <param name="tenants">The two tenants.</param>
    /// <param name="next">A clock that moves forward on every call.</param>
    /// <param name="ct">Cancels the seed.</param>
    /// <returns>What was written.</returns>
    public static async Task<TwoTenantSeed> SeedAsync(StoreSet stores, TwoTenantFixture tenants, Func<DateTimeOffset> next, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stores);
        ArgumentNullException.ThrowIfNull(tenants);
        ArgumentNullException.ThrowIfNull(next);
        return new TwoTenantSeed(await SeedOneAsync(stores, tenants.First, next, ct), await SeedOneAsync(stores, tenants.Second, next, ct));
    }

    private static async Task<SeededTenant> SeedOneAsync(StoreSet stores, TenantId tenant, Func<DateTimeOffset> next, CancellationToken ct)
    {
        await stores.Tenants.CreateAsync(tenant, new NewTenant { DisplayName = tenant.Value, CreatedAt = next() }, ct);
        await stores.Tenants.WriteSettingsAsync(tenant, new TenantSettings { LimitCeiling = RunLimits.Default with { MaxSteps = 7 } }, 0, $"seed:{tenant}", ct);
        await stores.Tenants.WriteQuotaAsync(tenant, new QuotaLimit(QuotaKind.ConcurrentRuns, 9), ct);

        var run = new RunId(Guid.NewGuid().ToString("N"));
        var session = new SessionId(Guid.NewGuid().ToString("N"));
        var created = next();
        var admission = await stores.Runs.CreateAsync(tenant, new NewRun
        {
            Id = run,
            Session = session,
            SessionDefaults = new NewSession { EntryAgent = "support", CreatedAt = created },
            AgentName = "support",
            AgentVersion = "1",
            ConfigHash = "c0ffee",
            IdempotencyKey = SharedKey,
            RequestHash = "request",
            Limits = RunLimits.Default,
            Mode = RunStartMode.Interactive,
            Input = [Message(tenant, "user", "secret of " + tenant.Value, created, run, null, 0)],
            CreatedAt = created,
        }, ct);
        if (admission.Outcome != RunAdmissionOutcome.Created)
        {
            throw new InvalidOperationException($"The seed's run for '{tenant}' was not created: {admission.Outcome}.");
        }

        await stores.Runs.SetHostReferenceAsync(tenant, run, "host-" + tenant.Value, ct);
        await stores.Journal.RecordResponseAsync(tenant, run, 0, Response(tenant, next), [Call("c1", 0, ToolVerdict.Allow), Call("c2", 1, ToolVerdict.Approval)], ct);
        await stores.Journal.RecordDecisionsAsync(tenant, run, 0, [new ToolCallDecision { CallId = "c2", Decision = ToolDecisionKind.Approved, DecidedBy = "user:seed", At = next() }], ct);
        foreach (var call in new[] { "c1", "c2" })
        {
            await stores.Journal.MarkCallStartedAsync(tenant, run, 0, call, next(), ct);
            await stores.Journal.RecordResultAsync(tenant, run, 0, call, new ToolResultRecord { Succeeded = true, Result = JsonSerializer.SerializeToElement("result of " + tenant.Value), CompletedAt = next() },
                new AuditRecordDraft { ActorKind = "agent", ActorId = "support", Action = "tool.call", TargetKind = "tool", TargetId = call, Outcome = "succeeded", Run = run, At = next() }, ct);
        }

        await stores.Journal.CommitStepAsync(tenant, run, 0, new StepCommit
        {
            Writer = "seed",
            Messages = [Message(tenant, "assistant", "answer for " + tenant.Value, next(), run, 0, 0)],
            SessionState = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["state"] = tenant.Value }),
            Usage = new StepUsage { InputTokens = 10, OutputTokens = 2 },
            ActiveTime = TimeSpan.FromSeconds(1),
            CommittedAt = next(),
        }, ct);
        await stores.Journal.RecordResponseAsync(tenant, run, 1, Response(tenant, next), [Call("c3", 0, ToolVerdict.Approval)], ct);
        await stores.Audit.AppendAsync(tenant, new AuditRecordDraft { ActorKind = "user", ActorId = "seed", Action = "settings.changed", TargetKind = "tenant", TargetId = tenant.Value, Outcome = "success", At = next() }, ct);
        var file = await stores.Files.WriteAsync(tenant, new NewFile { Name = "seed.txt", MediaType = "text/plain", Run = run, Session = session, Origin = FileOrigin.Tool, CreatedAt = next() },
            new MemoryStream(System.Text.Encoding.UTF8.GetBytes("file of " + tenant.Value)), ct);
        return new SeededTenant(tenant, run, session, file.Id, Messages: 2, AuditRecords: 3);
    }

    private static NewMessage Message(TenantId tenant, string role, string text, DateTimeOffset at, RunId run, int? step, int ordinal) => new()
    {
        Run = run,
        Step = step,
        Ordinal = ordinal,
        Role = role,
        Content = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["role"] = role, ["text"] = text, ["tenant"] = tenant.Value }),
        CreatedAt = at,
    };

    private static ModelResponseRecord Response(TenantId tenant, Func<DateTimeOffset> next) => new()
    {
        AgentName = "support",
        Model = "scripted/model",
        Response = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["text"] = "response for " + tenant.Value }),
        StartedAt = next(),
        RespondedAt = next(),
    };

    private static ToolCallRecord Call(string id, int ordinal, ToolVerdict verdict) => new()
    {
        CallId = id,
        Ordinal = ordinal,
        Tool = "find_order",
        Arguments = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["number"] = "ORD-" + id }),
        Verdict = verdict,
    };
}
