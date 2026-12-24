using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;

namespace Prism.Agents.Tests.Audit;

/// <summary>WP-3.8, <c>AuditContentReferenceTests</c> (design 09, section 8.2; SEC-13): a record holds identifiers, counts and hashes, never the
/// text of a message, a tool's arguments or its result; and its references resolve to the content while the content exists, by the same
/// hashes the journal keeps.</summary>
[Trait("Category", "Component")]
public sealed class AuditContentReferenceTests
{
    private const string Message = "my order number is marker-message-7731";
    private const string Argument = "marker-argument-5521";
    private const string Result = "shipped on Monday";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task No_record_holds_message_text_arguments_or_results()
    {
        await using var rig = await RigAsync();
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Steppers.Ask(Message)] }, Ct);
        await handle.WaitAsync(Ct);

        var records = await AuditScenes.RecordsAsync(rig.Host.Services, handle.Tenant);
        records.Select(r => r.Action).Should().Contain([AuditActions.ToolCall, AuditActions.ToolDenied]);
        foreach (var record in records)
        {
            var text = string.Join('\n', record.ActorId, record.TargetId, record.TargetKind, record.Outcome, string.Join('\n', record.Details.Select(d => d.Key + "=" + d.Value)));
            text.Should().NotContain("marker-", "the record {0} ({1}) holds no message or argument", record.Sequence, record.Action)
                .And.NotContain(Result, "nor the tool's result");
        }
    }

    [Fact]
    public async Task A_records_reference_resolves_while_the_content_exists()
    {
        await using var rig = await RigAsync();
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Steppers.Ask(Message)] }, Ct);
        await handle.WaitAsync(Ct);

        var records = await AuditScenes.RecordsAsync(rig.Host.Services, handle.Tenant);
        foreach (var record in records.Where(r => r.Action is AuditActions.ToolCall or AuditActions.ToolDenied))
        {
            var step = int.Parse(record.Details["step"], System.Globalization.CultureInfo.InvariantCulture);
            var read = await rig.Host.Services.GetRequiredService<IStepJournal>().ReadAsync(record.Tenant, record.Run!.Value, step, Ct);
            var call = read.Step!.Calls.Should().ContainSingle(c => c.CallId == record.Details["call_id"], "the record names its call").Which;
            call.Tool.Should().Be(record.TargetId);
            call.ArgumentsSha256.Should().Be(record.Details["arguments_sha256"], "the record names the arguments by the hash the journal keeps");
            if (record.Action == AuditActions.ToolCall)
            {
                call.ResultSha256.Should().Be(record.Details["result_sha256"], "and the result too");
            }
        }
    }

    // The find_order tool answers "order 42: shipped on Monday"; wipe_disk is a tool the agent does not have, so screening denies it.
    private static Task<Rig> RigAsync() => Steppers.RigAsync(
    [
        ScriptedSteps.ToolCalls(("find_order", new { number = Argument }, "c1"), ("wipe_disk", new { path = Argument }, "c2")),
        ScriptedSteps.Answer("It shipped."),
    ], runHost: true);
}
