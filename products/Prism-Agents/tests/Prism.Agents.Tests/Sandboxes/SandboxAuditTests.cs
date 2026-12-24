using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Hosting;
using Prism.Agents.Sandbox;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Sandboxes;

/// <summary>WP-6.8: the audit of code execution (design 10, section 13; SBX-10): each execution has its <c>sandbox.execution</c> record with
/// every field, the record holds a hash of the code and not the code, and a refused execution is recorded too.</summary>
[Trait("Category", "Component")]
public sealed class SandboxAuditTests
{
    private const string Marker = "SECRET-MARKER-7f3a";

    [Fact]
    public async Task Each_execution_has_its_record_with_every_field()
    {
        await using var rig = await CodeTools.RigAsync(CodeTools.Fake(), [CodeTools.Call("write out.txt done\nprint hi", "c1"), ScriptedSteps.Answer("Done.")]);
        var result = await rig.Host.Runner.RunAsync(new RunRequest { Agent = "support", Input = [Ask("Run it.")] }, Ct);

        var record = (await RecordsAsync(rig)).Should().ContainSingle(r => r.Action == AuditActions.SandboxExecution).Which;
        (record.ActorKind, record.ActorId, record.Outcome, record.Run, record.TargetKind).Should().Be((AuditActorKinds.Agent, "support", AuditOutcomes.Succeeded, result.Run, "sandbox"));
        record.Details.Keys.Should().Contain(["call", "step", "language", "codeSha256", "provider", "isolation", "imageDigest", "limits", "network", "stateLost", "exitCode",
            "durationMs", "timedOut", "limitsReached", "sessionReset", "filesIn", "filesOut"]);
        new[] { record.Details["provider"], record.Details["isolation"], record.Details["network"], record.Details["exitCode"], record.Details["filesOut"] }
            .Should().Equal("fake", nameof(SandboxIsolation.UserSpaceKernel), "none", "0", "1");
        record.Details["imageDigest"].Should().StartWith("sha256:");
        record.Details["limits"].Should().Contain("WallClock=60s").And.Contain("MemoryBytes=536870912");
    }

    [Fact]
    public async Task The_record_holds_a_hash_of_the_code_and_not_the_code()
    {
        var code = $"print {Marker}";
        await using var rig = await CodeTools.RigAsync(CodeTools.Fake(), [CodeTools.Call(code, "c1"), ScriptedSteps.Answer("Done.")]);
        await rig.Host.Runner.RunAsync(new RunRequest { Agent = "support", Input = [Ask("Run it.")] }, Ct);

        var record = (await RecordsAsync(rig)).Single(r => r.Action == AuditActions.SandboxExecution);
        record.Details["codeSha256"].Should().Be(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(code))));
        record.Details.Values.Should().NotContain(v => v.Contains(Marker, StringComparison.Ordinal));
        record.TargetId.Should().NotContain(Marker);
    }

    [Fact]
    public async Task A_refused_execution_is_recorded_too()
    {
        var fake = CodeTools.Fake();
        await using var rig = await CodeTools.RigAsync(fake, [CodeTools.Call("print never", "c1"), ScriptedSteps.Answer("It was refused.")],
            a => a.WithSandbox(new SandboxPolicy { MinimumIsolation = SandboxIsolation.UserSpaceKernel }));
        fake.EstablishedIsolation = SandboxIsolation.SharedKernel;

        var result = await rig.Host.Runner.RunAsync(new RunRequest { Agent = "support", Input = [Ask("Run it.")] }, Ct);

        result.Status.Should().Be(Runs.RunStatus.Completed, "a refusal is a result the model reads");
        var text = await Prism.Agents.Tests.ToolCalls.ToolRigs.ResultTextAsync(rig, RunCursor.Start(rig.Host.Tenant, result.Run), "c1");
        text.Should().Contain("Nothing ran").And.NotContain("fake-", "the model is told no internal detail");
        var record = (await RecordsAsync(rig)).Should().ContainSingle(r => r.Action == AuditActions.SandboxExecution).Which;
        new[] { record.Outcome, record.TargetId }.Should().Equal(AuditOutcomes.Denied, "none");
        record.Details["error"].Should().StartWith("sandbox.");
        record.Details.Should().ContainKey("codeSha256").And.NotContainKey("exitCode");
    }

    [Fact]
    public async Task A_program_that_fails_or_times_out_is_recorded_as_failed_with_the_limit_reached()
    {
        await using var rig = await CodeTools.RigAsync(CodeTools.Fake(), [CodeTools.Call("sleep", "c1"), ScriptedSteps.Answer("Too slow.")],
            a => a.WithSandbox(new SandboxPolicy { Limits = SandboxLimits.Default with { WallClock = TimeSpan.FromMilliseconds(150) } }));
        await rig.Host.Runner.RunAsync(new RunRequest { Agent = "support", Input = [Ask("Run it.")] }, Ct);

        var record = (await RecordsAsync(rig)).Single(r => r.Action == AuditActions.SandboxExecution);
        new[] { record.Outcome, record.Details["timedOut"], record.Details["limitsReached"] }.Should().Equal(AuditOutcomes.Failed, "true", nameof(SandboxLimits.WallClock));
    }

    private static async Task<List<AuditRecord>> RecordsAsync(Rig rig) =>
        await rig.Host.Services.GetRequiredService<IAuditStore>().ReadAsync(rig.Host.Tenant, AuditRange.All, Ct).ToListAsync(Ct);
}
