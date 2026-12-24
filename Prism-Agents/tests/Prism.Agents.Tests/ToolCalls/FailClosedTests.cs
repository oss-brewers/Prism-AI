using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tools.Pipeline;
using static Prism.Agents.Tests.Runtime.Steppers;
using StoredVerdict = Prism.Agents.Storage.ToolVerdict;
using ToolVerdict = Prism.Agents.Tools.Pipeline.ToolVerdict;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.2: screening fails closed (design 06, section 3; SEC-9). A stage that throws, or does not answer within its time, denies the
/// call with a reason that names the stage and nothing of why, and no failure of screening runs the tool.</summary>
[Trait("Category", "Component")]
public sealed partial class FailClosedTests
{
    public static TheoryData<string> Seams => ["hooks", "guardrails", "approvals"];

    [Theory]
    [MemberData(nameof(Seams))]
    public async Task A_stage_that_throws_denies_the_call(string seam)
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")]);
        var stage = new ThrowingStage($"the {seam} stage") { FailureCode = seam == "guardrails" ? AgentErrorCodes.GuardrailUnavailable : AgentErrorCodes.PolicyUnavailable };
        Add(rig, seam, stage);
        var cursor = await rig.StartAsync();

        (await rig.RunAsync(cursor)).Last().Should().BeOfType<StepOutcome.Finished>("a denial is a result, and the run goes on");

        rig.Refund.Calls.Should().BeEmpty();
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.Verdict, call.State).Should().Be((StoredVerdict.Deny, ToolCallState.Denied));
        call.VerdictReason.Should().Be($"{stage.FailureCode}: The call of 'refund_order' could not be checked (the {seam} stage failed), and it did not run.");
        call.VerdictReason.Should().NotContain("secret-db", "the failure's detail never reaches the model");
    }

    [Theory]
    [MemberData(nameof(Seams))]
    public async Task A_stage_that_does_not_answer_in_time_denies_the_call(string seam)
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")]);
        var stage = new HangingStage($"the {seam} stage", ignoresCancellation: seam == "approvals");
        Add(rig, seam, stage);
        var cursor = await rig.StartAsync();

        var advance = rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();
        await stage.Asked.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        rig.Host.Time.Advance(rig.Seams().StageTimeout + TimeSpan.FromSeconds(1));
        (await advance.WaitAsync(TimeSpan.FromSeconds(30), Ct)).Should().BeOfType<StepOutcome.Continue>();

        rig.Refund.Calls.Should().BeEmpty();
        (await rig.StepAsync(cursor, 0))!.Calls.Single().VerdictReason.Should()
            .Be("policy.unavailable: The call of 'refund_order' could not be checked (the " + seam + " stage did not answer in time), and it did not run.");
    }

    [Fact]
    public async Task The_tool_policy_that_cannot_be_read_denies_the_call()
    {
        var failing = new FailingSettingsStore();
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            host: h => h.WithServices(s => s.Decorate(failing)));
        var tenants = rig.Get<ITenantStore>();
        await tenants.CreateAsync(rig.Host.Tenant, new NewTenant { CreatedAt = rig.Host.Time.GetUtcNow() }, Ct);
        await tenants.WriteSettingsAsync(rig.Host.Tenant, new TenantSettings(), 0, "test", Ct);
        var cursor = await rig.StartAsync();

        // The settings the run started under leave the cache, and the store can no longer be read.
        rig.Host.Time.Advance(TimeSpan.FromMinutes(5));
        failing.Failing = true;
        await rig.RunAsync(cursor);

        rig.Refund.Calls.Should().BeEmpty();
        (await rig.StepAsync(cursor, 0))!.Calls.Single().VerdictReason.Should()
            .Be("policy.unavailable: The call of 'refund_order' could not be checked (the tool policy failed), and it did not run.");
    }

    [Fact]
    public async Task A_stage_that_answers_nothing_denies_the_call()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")]);
        rig.Seams().Hooks.Add(new StubStage("a hook", _ => null!));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        rig.Find.Calls.Should().BeEmpty();
        (await rig.StepAsync(cursor, 0))!.Calls.Single().VerdictReason.Should().StartWith("policy.unavailable:");
    }

    [Fact]
    public async Task No_failure_of_screening_runs_a_tool()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCalls(("find_order", new { number = "42" }, "c1"), ("refund_order", new { number = "42" }, "c2"), ("close_account", new { id = "7" }, "c3")),
            ScriptedSteps.Answer("Done.")]);
        rig.Seams().Hooks.Add(new ThrowingStage("a hook"));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        (rig.Find.Calls.Count, rig.Refund.Calls.Count, rig.Close.Calls.Count).Should().Be((0, 0, 0));
        (await rig.StepAsync(cursor, 0))!.Calls.Should().OnlyContain(c => c.State == ToolCallState.Denied);
    }

    private static void Add(Rig rig, string seam, IToolScreeningStage stage)
    {
        var seams = rig.Seams();
        (seam switch { "hooks" => seams.Hooks, "guardrails" => seams.Guardrails, _ => seams.Approvals }).Add(stage);
    }

    /// <summary>A tenant store whose settings cannot be read once it fails.</summary>
    internal sealed class FailingSettingsStore
    {
        public bool Failing { get; set; }

        public ITenantStore Wrap(ITenantStore inner) => new Store(inner, this);

        private sealed class Store(ITenantStore inner, FailingSettingsStore owner) : ITenantStore
        {
            public StoreDescriptor Descriptor => inner.Descriptor;

            public ValueTask<TenantRecord?> GetAsync(TenantId tenant, CancellationToken ct) => inner.GetAsync(tenant, ct);

            public ValueTask<TenantRecord> CreateAsync(TenantId tenant, NewTenant values, CancellationToken ct) => inner.CreateAsync(tenant, values, ct);

            public ValueTask<TenantSettingsVersion> WriteSettingsAsync(TenantId tenant, TenantSettings settings, int expectedVersion, string changedBy, CancellationToken ct) =>
                inner.WriteSettingsAsync(tenant, settings, expectedVersion, changedBy, ct);

            public ValueTask<TenantSettingsVersion?> ReadSettingsAsync(TenantId tenant, int? version, CancellationToken ct) =>
                owner.Failing ? throw new InvalidOperationException("the settings database is down") : inner.ReadSettingsAsync(tenant, version, ct);

            public ValueTask SetStatusAsync(TenantId tenant, TenantStatus status, CancellationToken ct) => inner.SetStatusAsync(tenant, status, ct);

            public ValueTask WriteQuotaAsync(TenantId tenant, QuotaLimit limit, CancellationToken ct) => inner.WriteQuotaAsync(tenant, limit, ct);

            public ValueTask<IReadOnlyList<QuotaLimit>> ReadQuotasAsync(TenantId tenant, CancellationToken ct) => inner.ReadQuotasAsync(tenant, ct);
        }
    }
}

/// <summary>Decorates the registered tenant store.</summary>
internal static class TenantStoreDecoration
{
    public static void Decorate(this IServiceCollection services, FailClosedTests.FailingSettingsStore failing)
    {
        var registered = services.Last(d => d.ServiceType == typeof(ITenantStore));
        services.Replace(ServiceDescriptor.Singleton<ITenantStore>(sp => failing.Wrap((ITenantStore)(registered.ImplementationFactory?.Invoke(sp)
            ?? registered.ImplementationInstance ?? ActivatorUtilities.CreateInstance(sp, registered.ImplementationType!)))));
    }
}
