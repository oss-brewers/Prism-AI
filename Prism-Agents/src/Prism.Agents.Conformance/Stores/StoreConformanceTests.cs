using System.Text.Json;
using AwesomeAssertions;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Xunit;

namespace Prism.Agents.Conformance.Stores;

/// <summary>What every suite of <c>TCK-STORE</c> shares: the adapter's fixture, two fresh tenants for each case, a clock that moves forward, and
/// the values of a run, a response and a commit.</summary>
/// <typeparam name="TFixture">The adapter's fixture.</typeparam>
/// <param name="fixture">The fixture.</param>
public abstract class StoreConformanceTests<TFixture>(TFixture fixture)
    where TFixture : IStoreFixture
{
    private long _ticks = new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero).UtcTicks;

    /// <summary>The adapter's fixture.</summary>
    protected TFixture Fixture { get; } = fixture;

    /// <summary>Two tenants of this case, apart from every other case's.</summary>
    protected TwoTenantFixture Tenants { get; } = new("tck");

    /// <summary>The cancellation of the case.</summary>
    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Makes the adapter's stores.</summary>
    /// <returns>The stores.</returns>
    private protected ValueTask<StoreSet> StoresAsync() => Fixture.CreateStoresAsync(Ct);

    /// <summary>A time later than every time this case took before.</summary>
    /// <returns>The time.</returns>
    protected DateTimeOffset Next() => new(Interlocked.Add(ref _ticks, TimeSpan.TicksPerSecond), TimeSpan.Zero);

    /// <summary>A run to create, in a session of its own unless one is given.</summary>
    /// <param name="key">The idempotency key.</param>
    /// <param name="hash">The request hash.</param>
    /// <param name="session">The session.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="limit">The quota on concurrent runs.</param>
    /// <returns>The run.</returns>
    protected NewRun NewRun(string? key = null, string hash = "request-1", SessionId? session = null, string agent = "support", int? limit = null)
    {
        var at = Next();
        var run = new RunId(Guid.NewGuid().ToString("N"));
        return new NewRun
        {
            Id = run,
            Session = session ?? new SessionId(Guid.NewGuid().ToString("N")),
            SessionDefaults = new NewSession { EntryAgent = agent, CreatedAt = at },
            AgentName = agent,
            AgentVersion = "1",
            ConfigHash = "c0ffee",
            IdempotencyKey = key,
            RequestHash = hash,
            Limits = RunLimits.Default,
            Input = [Message("user", "Where is my order?", at, run, ordinal: 0)],
            ConcurrentRunLimit = limit,
            CreatedAt = at,
        };
    }

    /// <summary>A message, with text content.</summary>
    /// <param name="role">The role.</param>
    /// <param name="text">The text.</param>
    /// <param name="at">When.</param>
    /// <param name="run">The run.</param>
    /// <param name="step">The step.</param>
    /// <param name="ordinal">Its place.</param>
    /// <returns>The message.</returns>
    protected static NewMessage Message(string role, string text, DateTimeOffset at, RunId? run = null, int? step = null, int ordinal = 0) => new()
    {
        Run = run,
        Step = step,
        Ordinal = ordinal,
        Role = role,
        Content = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["role"] = role, ["text"] = text }),
        CreatedAt = at,
    };

    /// <summary>A model's response.</summary>
    /// <param name="text">Its text.</param>
    /// <returns>The response.</returns>
    protected ModelResponseRecord Response(string text = "Let me look.") => new()
    {
        AgentName = "support",
        Model = "scripted/model",
        Response = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["text"] = text }),
        Usage = new StepUsage { InputTokens = 100, OutputTokens = 20, Cost = 0.01m, Currency = "USD" },
        StartedAt = Next(),
        RespondedAt = Next(),
    };

    /// <summary>A call of a response.</summary>
    /// <param name="id">The call's identifier.</param>
    /// <param name="ordinal">Its place.</param>
    /// <param name="verdict">The verdict.</param>
    /// <returns>The call.</returns>
    protected static ToolCallRecord Call(string id, int ordinal = 0, ToolVerdict verdict = ToolVerdict.Allow) => new()
    {
        CallId = id,
        Ordinal = ordinal,
        Tool = "find_order",
        Arguments = JsonSerializer.SerializeToElement(new Dictionary<string, string> { ["number"] = "ORD-1042" }),
        Verdict = verdict,
    };

    /// <summary>A result of a call.</summary>
    /// <param name="text">The result.</param>
    /// <returns>The result.</returns>
    protected ToolResultRecord Result(string text = "shipped") =>
        new() { Succeeded = true, Result = JsonSerializer.SerializeToElement(text), CompletedAt = Next() };

    /// <summary>The audit record of a call.</summary>
    /// <param name="call">The call.</param>
    /// <returns>The record.</returns>
    protected AuditRecordDraft Audit(string call) => new()
    {
        ActorKind = "agent",
        ActorId = "support",
        Action = "tool.call",
        TargetKind = "tool",
        TargetId = call,
        Outcome = "succeeded",
        At = Next(),
    };

    /// <summary>A step commit.</summary>
    /// <param name="writer">The segment that commits.</param>
    /// <param name="messages">The messages of the step.</param>
    /// <param name="end">How the run ends, when it does.</param>
    /// <returns>The commit.</returns>
    protected StepCommit Commit(string writer = "segment-1", IReadOnlyList<NewMessage>? messages = null, RunEnd? end = null) => new()
    {
        Writer = writer,
        Messages = messages ?? [],
        Usage = new StepUsage { InputTokens = 100, OutputTokens = 20, Cost = 0.01m, Currency = "USD" },
        ActiveTime = TimeSpan.FromSeconds(2),
        End = end,
        CommittedAt = Next(),
    };

    /// <summary>Creates a run, and checks that it was created.</summary>
    /// <param name="stores">The stores.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="run">The run; a new one when null.</param>
    /// <returns>The run.</returns>
    private protected async Task<RunRecord> CreatedAsync(StoreSet stores, Tenancy.TenantId tenant, NewRun? run = null)
    {
        ArgumentNullException.ThrowIfNull(stores);
        var admission = await stores.Runs.CreateAsync(tenant, run ?? NewRun(), Ct);
        admission.Outcome.Should().Be(RunAdmissionOutcome.Created);
        return admission.Run!;
    }
}
