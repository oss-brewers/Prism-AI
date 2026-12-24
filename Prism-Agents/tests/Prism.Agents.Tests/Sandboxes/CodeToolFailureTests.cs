using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Files;
using Prism.Agents.Hosting;
using Prism.Agents.Sandbox;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Testing.Sandbox;
using Prism.Agents.Tests.ToolCalls;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Sandboxes;

/// <summary>WP-6.8: what the model reads, and what the audit records, when a sandbox fails: during the execution, the program may have run and is
/// not run again; before it, nothing ran; a busy or unreachable sandbox can be tried again; every message names no host, path or credential. A
/// session whose history holds a call of the tool, and whose sandbox is new, is told that its state was lost.</summary>
[Trait("Category", "Component")]
public sealed class CodeToolFailureTests
{
    [Fact]
    public async Task A_sandbox_that_fails_during_the_execution_is_a_failure_the_model_reads_and_the_audit_records()
    {
        var failing = new FailingProvider(CodeTools.Fake()) { OnExecute = new PermanentPortException("executor.internal:8443 dropped the connection") };
        await using var rig = await RigAsync([CodeTools.Call("print hi", "c1"), ScriptedSteps.Answer("It failed.")], a => a.AddCodeExecution(),
            h => h.WithServices(s => s.AddSingleton<ISandboxProvider>(failing)), runHost: true);
        var result = await rig.Host.Runner.RunAsync(new RunRequest { Agent = "support", Input = [Ask("Run it.")] }, Ct);

        var text = await rig.ResultTextAsync(RunCursor.Start(rig.Host.Tenant, result.Run), "c1");
        text.Should().Contain("may have run").And.NotContain("executor.internal");
        var record = (await rig.Host.Services.GetRequiredService<IAuditStore>().ReadAsync(rig.Host.Tenant, AuditRange.All, Ct).ToListAsync(Ct))
            .Single(r => r.Action == AuditActions.SandboxExecution);
        (record.Outcome, record.Details["error"]).Should().Be((AuditOutcomes.Failed, AgentErrorCodes.SandboxUnavailable));
        record.Details.Should().ContainKey("isolation").And.NotContainKey("exitCode");
    }

    [Fact]
    public async Task A_sandbox_that_refuses_a_file_before_the_execution_is_a_failure_in_which_nothing_ran()
    {
        var failing = new FailingProvider(CodeTools.Fake()) { OnCopyIn = new TransientPortException("the engine at 10.0.0.5 is not answering") };
        var session = SessionId.New(TimeProvider.System);
        await using var rig = await RigAsync([CodeTools.Call("read data.csv", "c1"), ScriptedSteps.Answer("It failed.")], a => a.AddCodeExecution(),
            h => h.WithServices(s => s.AddSingleton<ISandboxProvider>(failing)), runHost: true);
        await rig.Host.Services.GetRequiredService<IFileStore>().WriteAsync(rig.Host.Tenant,
            new NewFile { Name = "data.csv", MediaType = "text/csv", Session = session, Origin = FileOrigin.Input, CreatedAt = rig.Host.Time.GetUtcNow() }, new MemoryStream([1, 2, 3]), Ct);

        var result = await rig.Host.Runner.RunAsync(new RunRequest { Agent = "support", Input = [Ask("Read it.")], Session = session }, Ct);

        (await rig.ResultTextAsync(RunCursor.Start(rig.Host.Tenant, result.Run), "c1")).Should().Contain("Nothing ran").And.NotContain("10.0.0.5");
        failing.Executions.Should().Be(0);
    }

    [Fact]
    public async Task A_session_whose_history_holds_a_call_of_the_tool_is_told_that_its_state_was_lost_when_its_sandbox_is_new()
    {
        var fake = CodeTools.Fake();
        var session = SessionId.New(TimeProvider.System);
        await using var rig = await CodeTools.RigAsync(fake, [CodeTools.Call("print first", "c1"), ScriptedSteps.Answer("Ran."), CodeTools.Call("print second", "c2"), ScriptedSteps.Answer("Ran again.")]);
        await rig.Host.Runner.RunAsync(new RunRequest { Agent = "support", Input = [Ask("Run.")], Session = session }, Ct);
        await fake.EndSessionAsync(rig.Host.Tenant, session, Ct);

        // A day later the session manager has forgotten the session, as one in another process never knew it, and the program left no file:
        // only the session's history says that code ran.
        rig.Host.Time.Advance(TimeSpan.FromDays(2));
        var store = rig.Host.Services.GetRequiredService<ISessionStore>();
        var second = await rig.Host.Runner.RunAsync(new RunRequest { Agent = "support", Input = [Ask("Run again.")], Session = session }, Ct);

        var answer = await CodeTools.ResultAsync(rig, second.Run, "c2");
        answer.GetProperty("sandboxReset").GetBoolean().Should().BeTrue();
        (await store.ReadMessagesAsync(rig.Host.Tenant, session, MessageRange.All, Ct).CountAsync(Ct)).Should().BeGreaterThan(0);
    }

    [Theory]
    [InlineData("isolation", false, AgentErrorCodes.SandboxIsolationTooLow, "isolation level")]
    [InlineData("unavailable", false, AgentErrorCodes.SandboxUnavailable, "no sandbox could be provided")]
    [InlineData("control", false, AgentErrorCodes.SandboxControlUnavailable, "cannot apply a control")]
    [InlineData("other-agent", false, AgentErrorCodes.FileLimitExceeded, "refused the request")]
    [InlineData("other-agent", true, AgentErrorCodes.FileLimitExceeded, "may have run")]
    [InlineData("busy", false, AgentErrorCodes.SandboxUnavailable, "busy")]
    [InlineData("transient", false, AgentErrorCodes.SandboxUnavailable, "could not be reached")]
    [InlineData("transient", true, AgentErrorCodes.SandboxUnavailable, "may have run")]
    [InlineData("permanent", false, AgentErrorCodes.SandboxUnavailable, "refused the request")]
    [InlineData("corrupt", false, AgentErrorCodes.FileCorrupt, "integrity check")]
    public void Each_failure_is_told_to_the_model_with_its_code_and_no_detail(string kind, bool ran, string code, string told)
    {
        Exception exception = kind switch
        {
            "isolation" => new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.SandboxIsolationTooLow, "needs UserSpaceKernel at secret-host")),
            "unavailable" => new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.SandboxUnavailable, "secret-host down")),
            "control" => new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.SandboxControlUnavailable, "secret-host lacks it")),
            "other-agent" => new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.FileLimitExceeded, "secret-host full")),
            "busy" => new ThrottledPortException("secret-host busy"),
            "transient" => new TransientPortException("secret-host unreachable"),
            "permanent" => new PermanentPortException("secret-host refused"),
            _ => new FileIntegrityException(FileId.New(TimeProvider.System), "failed its check at secret-host"),
        };

        var (actual, message) = CodeExecutor.Refusal(exception, ran);

        (actual, message.Contains(told, StringComparison.Ordinal), message.Contains("secret-host", StringComparison.Ordinal)).Should().Be((code, true, false));
    }

    /// <summary>A provider whose sandboxes fail where a test says: at the copy of a file in, or at the execution.</summary>
    private sealed class FailingProvider(FakeSandboxProvider inner) : ISandboxProvider
    {
        private int _executions;

        public Exception? OnExecute { get; init; }

        public Exception? OnCopyIn { get; init; }

        public int Executions => _executions;

        public SandboxProviderDescriptor Descriptor => inner.Descriptor;

        public ValueTask<SandboxIsolation> ProbeIsolationAsync(CancellationToken ct) => inner.ProbeIsolationAsync(ct);

        public async ValueTask<ISandbox> AcquireAsync(SandboxSpec spec, CancellationToken ct) => new Failing(await inner.AcquireAsync(spec, ct), this);

        public ValueTask<SandboxHealth> CheckHealthAsync(CancellationToken ct) => inner.CheckHealthAsync(ct);

        private sealed class Failing(ISandbox sandbox, FailingProvider provider) : ISandbox
        {
            public string Id => sandbox.Id;

            public SandboxIsolation Isolation => sandbox.Isolation;

            public string ImageDigest => sandbox.ImageDigest;

            public bool IsNew => sandbox.IsNew;

            public ValueTask CopyInAsync(string name, Stream content, long length, CancellationToken ct) =>
                provider.OnCopyIn is { } failure ? ValueTask.FromException(failure) : sandbox.CopyInAsync(name, content, length, ct);

            public ValueTask<SandboxExecution> ExecuteAsync(SandboxRequest request, CancellationToken ct)
            {
                Interlocked.Increment(ref provider._executions);
                return provider.OnExecute is { } failure ? ValueTask.FromException<SandboxExecution>(failure) : sandbox.ExecuteAsync(request, ct);
            }

            public ValueTask<IReadOnlyList<SandboxFileInfo>> ListOutputAsync(CancellationToken ct) => sandbox.ListOutputAsync(ct);

            public ValueTask<Stream> CopyOutAsync(string name, CancellationToken ct) => sandbox.CopyOutAsync(name, ct);

            public ValueTask DisposeAsync() => sandbox.DisposeAsync();
        }
    }
}
