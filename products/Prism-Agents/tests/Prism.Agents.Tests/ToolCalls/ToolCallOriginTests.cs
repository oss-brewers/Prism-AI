using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tools;
using Prism.Agents.Tools.Pipeline;
using static Prism.Agents.Tests.Runtime.Steppers;
using StoredVerdict = Prism.Agents.Storage.ToolVerdict;
using ToolVerdict = Prism.Agents.Tools.Pipeline.ToolVerdict;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.10: calls that do not come from the model (design 06, section 11; SBX-9). Every origin enters the one pipeline: a call from code
/// in a sandbox, a delegate or a provider goes through <see cref="IToolCallPipeline.InvokeAsync"/>, is screened by the same stages with its
/// origin, executed by the same execution, and recorded with its origin. The default policy denies every origin but the model's, and the origin
/// is the caller's: a tool's arguments cannot forge it.</summary>
[Trait("Category", "Component")]
public sealed class ToolCallOriginTests
{
    public static TheoryData<ToolCallOrigin> Others => [ToolCallOrigin.Sandbox, ToolCallOrigin.Delegate, ToolCallOrigin.Provider];

    [Fact]
    public async Task A_call_of_the_model_is_screened_and_journalled_with_its_origin()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")]);
        var hook = StubStage.Allowing("a hook");
        rig.Seams().Hooks.Add(hook);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        hook.Seen.Should().ContainSingle().Which.Origin.Should().Be(ToolCallOrigin.Model);
        (await rig.StepAsync(cursor, 0))!.Calls.Single().Origin.Should().Be(ToolCallOrigin.Model);
    }

    [Theory]
    [MemberData(nameof(Others))]
    public async Task A_call_of_another_origin_is_screened_executed_and_recorded_with_its_origin_where_the_policy_allows_it(ToolCallOrigin origin)
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        var hook = StubStage.Allowing("a hook");
        rig.Seams().Hooks.Add(hook);
        rig.Seams().Origins = OriginPolicy.ModelOnly.Allow(origin, "find_order");
        var cursor = await rig.StartAsync();

        var result = await Pipeline(rig).InvokeAsync(Request(cursor, "find_order", new { number = "42" }, origin), Ct);

        (result.Outcome, result.Content.GetString(), result.ErrorCode).Should().Be((ToolCallOutcome.Succeeded, "order 42: shipped on Monday", null));
        rig.Find.Calls.Should().ContainSingle().Which.Arguments["number"]!.ToString().Should().Be("42");
        hook.Seen.Should().ContainSingle().Which.Origin.Should().Be(origin, "the same stages screen it, told its origin");
        var audit = await AuditAsync(rig, cursor);
        (audit.TargetId, audit.Outcome, audit.Details["origin"], audit.Details["verdict"], audit.Details["call_id"]).Should()
            .Be(("find_order", "succeeded", origin.ToString(), "allow", "x1"));
    }

    [Theory]
    [MemberData(nameof(Others))]
    public async Task The_default_policy_denies_every_origin_but_the_models(ToolCallOrigin origin)
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        var hook = StubStage.Allowing("a hook");
        rig.Seams().Hooks.Add(hook);
        var cursor = await rig.StartAsync();

        var result = await Pipeline(rig).InvokeAsync(Request(cursor, "find_order", new { number = "42" }, origin), Ct);

        (result.Outcome, result.ErrorCode).Should().Be((ToolCallOutcome.Denied, AgentErrorCodes.PolicyDenied));
        result.Content.GetString().Should().Be($"policy.denied: A call of the tool 'find_order' from {origin.ToString().ToLowerInvariant()} code is not permitted.");
        rig.Find.Calls.Should().BeEmpty();
        hook.Seen.Should().BeEmpty("no hook is shown a call its origin may not make");
        var audit = await AuditAsync(rig, cursor);
        (audit.Outcome, audit.Details["origin"], audit.Details["verdict"], audit.Details["error_code"]).Should().Be(("denied", origin.ToString(), "deny", AgentErrorCodes.PolicyDenied));
    }

    [Fact]
    public async Task The_sandbox_origin_is_denied_by_the_default_policy_even_for_a_read_only_tool()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        var cursor = await rig.StartAsync();

        var result = await Pipeline(rig).InvokeAsync(Request(cursor, "find_order", new { number = "42" }, ToolCallOrigin.Sandbox), Ct);

        result.Outcome.Should().Be(ToolCallOutcome.Denied);
        rig.Find.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task An_origin_cannot_be_forged_by_a_tools_arguments()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42", origin = "Sandbox" }, "c1"), ScriptedSteps.Answer("Shipped.")]);
        var cursor = await rig.StartAsync();

        var forged = await Pipeline(rig).InvokeAsync(Request(cursor, "find_order", new { number = "42", origin = "Model" }, ToolCallOrigin.Sandbox), Ct);
        await rig.RunAsync(cursor);

        forged.Outcome.Should().Be(ToolCallOutcome.Denied, "the arguments do not make a sandbox call the model's");
        rig.Find.Calls.Should().ContainSingle("only the model's call ran").Which.Arguments["origin"]!.ToString().Should().Be("Sandbox");
        (await rig.StepAsync(cursor, 0))!.Calls.Single().Origin.Should().Be(ToolCallOrigin.Model, "nor do they make the model's call a sandbox's");
    }

    [Fact]
    public async Task A_direct_call_is_screened_by_every_stage()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        rig.Seams().Origins = OriginPolicy.ModelOnly.Allow(ToolCallOrigin.Delegate, "find_order", "refund_order", "drop_tables").Allow(ToolCallOrigin.Delegate, "close_account");
        var cursor = await rig.StartAsync();
        var pipeline = Pipeline(rig);

        var unknown = await pipeline.InvokeAsync(Request(cursor, "drop_tables", new { }, ToolCallOrigin.Delegate), Ct);
        var valid = await pipeline.InvokeAsync(Request(cursor, "find_order", JsonElement.Parse("""{"number":"42"}"""), ToolCallOrigin.Delegate), Ct);
        rig.Seams().Hooks.Add(new StubStage("a veto", c => c.Tool == "refund_order" ? new ToolVerdict.Deny("hook.vetoed", "Refunds wait for Monday.") : ToolVerdict.Allow.Unchanged));
        var vetoed = await pipeline.InvokeAsync(Request(cursor, "refund_order", new { number = "42" }, ToolCallOrigin.Delegate), Ct);
        rig.Seams().Approvals.Add(new StubStage("a policy", c => c.Tool == "close_account"
            ? new ToolVerdict.NeedsApproval(new ApprovalNeed(["group:leads"], null, "Closing needs a lead.")) : ToolVerdict.Allow.Unchanged));
        var waits = await pipeline.InvokeAsync(Request(cursor, "close_account", new { id = "7" }, ToolCallOrigin.Delegate), Ct);

        (unknown.Outcome, unknown.ErrorCode).Should().Be((ToolCallOutcome.Denied, AgentErrorCodes.ToolNotAvailable));
        valid.Outcome.Should().Be(ToolCallOutcome.Succeeded, "valid arguments pass validation");
        (vetoed.ErrorCode, vetoed.Content.GetString()).Should().Be(("hook.vetoed", "hook.vetoed: Refunds wait for Monday."));
        (waits.Outcome, waits.ErrorCode).Should().Be((ToolCallOutcome.Denied, AgentErrorCodes.ToolApprovalUnavailable), "a call from code cannot park the run");
        (rig.Refund.Calls.Count, rig.Close.Calls.Count).Should().Be((0, 0));
    }

    [Fact]
    public async Task A_direct_call_with_invalid_arguments_is_invalid()
    {
        var strict = new FakeTool("lookup", "Looks up.", JsonElement.Parse("""{"type":"object","properties":{"id":{"type":"integer"}},"required":["id"]}"""));
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], a => a.AddTool(strict, ToolRisk.ReadOnly), h => h.WithTool(strict));
        rig.Seams().Origins = OriginPolicy.ModelOnly.Allow(ToolCallOrigin.Provider, "lookup");
        var cursor = await rig.StartAsync();

        var result = await Pipeline(rig).InvokeAsync(Request(cursor, "lookup", new { id = "seven" }, ToolCallOrigin.Provider), Ct);

        (result.Outcome, result.ErrorCode).Should().Be((ToolCallOutcome.Denied, AgentErrorCodes.ToolArgumentsInvalid));
        result.Content.GetString().Should().StartWith("tool.arguments_invalid: The arguments are not valid for the tool 'lookup':");
        strict.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_direct_call_of_a_run_that_does_not_exist_or_has_ended_does_not_run()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Done.")]);
        rig.Seams().Origins = OriginPolicy.ModelOnly.Allow(ToolCallOrigin.Delegate, "find_order");
        var cursor = await rig.StartAsync();
        var pipeline = Pipeline(rig);

        var missing = () => pipeline.InvokeAsync(Request(cursor, "find_order", new { number = "42" }, ToolCallOrigin.Delegate) with { Run = RunId.New(TimeProvider.System) }, Ct).AsTask();
        (await missing.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunNotFound);

        await rig.RunAsync(cursor);
        var ended = await pipeline.InvokeAsync(Request(cursor, "find_order", new { number = "42" }, ToolCallOrigin.Delegate), Ct);
        (ended.Outcome, ended.ErrorCode).Should().Be((ToolCallOutcome.Denied, AgentErrorCodes.RunAlreadyEnded));
        rig.Find.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_direct_call_that_fails_is_a_failed_result_with_a_safe_message()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")]);
        rig.Seams().Origins = OriginPolicy.ModelOnly.Allow(ToolCallOrigin.Delegate, "refund_order");
        rig.Refund.Fails(new InvalidOperationException("secret-db refused"));
        var cursor = await rig.StartAsync();

        var result = await Pipeline(rig).InvokeAsync(Request(cursor, "refund_order", new { number = "42" }, ToolCallOrigin.Delegate), Ct);

        (result.Outcome, result.ErrorCode).Should().Be((ToolCallOutcome.Failed, AgentErrorCodes.ToolFailed));
        result.Content.GetString().Should().Be($"The tool failed. Error {cursor.Run}/0/x1#1.");
        (await AuditAsync(rig, cursor)).Outcome.Should().Be("failed");
    }

    [Fact]
    public async Task A_direct_calls_record_goes_through_the_audit_writer_which_names_the_trace_and_retries_a_failed_write()
    {
        var blips = new BlippingAuditStore(failures: AuditWriter.Attempts - 1);
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.WithServices(s => s.AddSingleton<IAuditWriter>(sp =>
            new AuditWriter(blips.Over(sp.GetRequiredService<IAuditStore>())))));
        rig.Seams().Origins = OriginPolicy.ModelOnly.Allow(ToolCallOrigin.Delegate, "find_order");
        var cursor = await rig.StartAsync();
        using var activity = new Activity("direct-call").SetIdFormat(ActivityIdFormat.W3C).Start();

        var result = await Pipeline(rig).InvokeAsync(Request(cursor, "find_order", new { number = "42" }, ToolCallOrigin.Delegate), Ct);

        result.Outcome.Should().Be(ToolCallOutcome.Succeeded);
        blips.Attempts.Should().Be(AuditWriter.Attempts, "two writes failed and the third was stored");
        var audit = await AuditAsync(rig, cursor);
        (audit.TraceId, audit.ActorKind, audit.Outcome).Should().Be((activity.TraceId.ToHexString(), AuditActorKinds.Agent, AuditOutcomes.Succeeded));
    }

    [Fact]
    public async Task A_direct_call_whose_record_cannot_be_written_fails_with_store_unavailable()
    {
        var blips = new BlippingAuditStore(failures: int.MaxValue);
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], host: h => h.WithServices(s => s.AddSingleton<IAuditWriter>(sp =>
            new AuditWriter(blips.Over(sp.GetRequiredService<IAuditStore>())))));
        var cursor = await rig.StartAsync();

        var act = () => Pipeline(rig).InvokeAsync(Request(cursor, "find_order", new { number = "42" }, ToolCallOrigin.Sandbox), Ct).AsTask();

        (await act.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.StoreUnavailable);
        blips.Attempts.Should().Be(AuditWriter.Attempts);
    }

    [Fact]
    public void An_origin_policy_permits_the_model_always_and_another_origin_only_for_its_tools()
    {
        var policy = OriginPolicy.ModelOnly.Allow(ToolCallOrigin.Provider, "a").Allow(ToolCallOrigin.Provider, "b");

        policy.Permits(ToolCallOrigin.Model, "anything").Should().BeTrue();
        (policy.Permits(ToolCallOrigin.Provider, "a"), policy.Permits(ToolCallOrigin.Provider, "b"), policy.Permits(ToolCallOrigin.Provider, "c")).Should().Be((true, true, false));
        policy.Permits(ToolCallOrigin.Sandbox, "a").Should().BeFalse();
        OriginPolicy.ModelOnly.Permits(ToolCallOrigin.Delegate, "a").Should().BeFalse("the default policy is unchanged by a policy made from it");
    }

    private static IToolCallPipeline Pipeline(Rig rig) => rig.Get<IToolCallPipeline>();

    private static ToolCallRequest Request(RunCursor cursor, string tool, object arguments, ToolCallOrigin origin) =>
        new(tool, arguments is JsonElement json ? json : JsonSerializer.SerializeToElement(arguments), origin, "x1") { Tenant = cursor.Tenant, Run = cursor.Run, Step = 0 };

    private static async Task<AuditRecord> AuditAsync(Rig rig, RunCursor cursor)
    {
        var records = new ConcurrentQueue<AuditRecord>();
        await foreach (var record in rig.Get<IAuditStore>().ReadAsync(cursor.Tenant, AuditRange.All, Ct))
        {
            records.Enqueue(record);
        }

        return records.Where(r => r.Action == "tool.call" && r.Run == cursor.Run && r.Details.ContainsKey("origin")).Should().ContainSingle().Subject;
    }

    // An audit store whose appends of a direct call's record fail a number of times before they reach the store beneath; other records pass.
    private sealed class BlippingAuditStore(int failures)
    {
        private readonly int _failures = failures;
        private int _attempts;

        public int Attempts => Volatile.Read(ref _attempts);

        public IAuditStore Over(IAuditStore inner) => new Store(this, inner);

        private sealed class Store(BlippingAuditStore owner, IAuditStore inner) : IAuditStore
        {
            public StoreDescriptor Descriptor => inner.Descriptor;

            public ValueTask<AuditRecord> AppendAsync(TenantId tenant, AuditRecordDraft record, CancellationToken ct)
            {
                if (record.Action == AuditActions.ToolCall && record.Details.ContainsKey("origin") && Interlocked.Increment(ref owner._attempts) <= owner._failures)
                {
                    throw new TimeoutException("the audit store did not answer");
                }

                return inner.AppendAsync(tenant, record, ct);
            }

            public IAsyncEnumerable<AuditRecord> ReadAsync(TenantId tenant, AuditRange range, CancellationToken ct) => inner.ReadAsync(tenant, range, ct);

            public ValueTask<AuditVerification> VerifyAsync(TenantId tenant, AuditRange range, CancellationToken ct) => inner.VerifyAsync(tenant, range, ct);
        }
    }
}
