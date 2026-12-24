using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Prism.Agents.Approvals;
using Prism.Agents.Audit;
using Prism.Agents.Guardrails;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Guardrails;
using Prism.Agents.Tests.Hosting;
using Prism.Agents.Tests.Management;
using Prism.Agents.Tests.Runtime;
using Prism.Gateway.Testing;

namespace Prism.Agents.Tests.Audit;

/// <summary>What the audit tests of WP-3.8 share: a scene for every audited action that the runtime performs today, which does the action once
/// and returns the host's records of the tenant; and the table of design 09, section 8.1, read from the design itself.</summary>
internal static partial class AuditScenes
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The actions that no work package has written yet, with the work package that writes them. The coverage test requires every
    /// action to have a scene or to be listed here.</summary>
    public static IReadOnlyDictionary<string, string> Waiting { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // Written by the Prism-RAG connection (WP-5.8), an adapter this project does not reference: PrismRagTelemetryTests in
        // tests/Prism.Agents.PrismRag.Tests holds its scene.
        [AuditActions.KnowledgeRetrieve] = "WP-5.8 (Prism.Agents.PrismRag; its scene is PrismRagTelemetryTests)",
    };

    /// <summary>The scenes, by action: each performs the action once in a new host and returns the records of the tenant it acted in.</summary>
    public static IReadOnlyDictionary<string, Func<Task<IReadOnlyList<AuditRecord>>>> Scenes { get; } =
        new Dictionary<string, Func<Task<IReadOnlyList<AuditRecord>>>>(StringComparer.Ordinal)
        {
            [AuditActions.ToolCall] = () => RunAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("It shipped.")]),
            [AuditActions.ToolDenied] = () => RunAsync([ScriptedSteps.ToolCall("drop_tables", new { all = true }, "c1"), ScriptedSteps.Answer("I cannot.")]),
            [AuditActions.SettingsChange] = SettingsAsync,
            [AuditActions.TenantCreate] = SettingsAsync,
            [AuditActions.RunCancel] = () => ControlAsync((c, caller, run) => c.CancelAsync(caller, run, "the customer left", Ct)),
            [AuditActions.RunSuspend] = () => ControlAsync((c, caller, run) => c.SuspendAsync(caller, run, "maintenance", Ct)),
            [AuditActions.RunResume] = () => ControlAsync((c, caller, run) => c.ResumeAsync(caller, run, "maintenance over", Ct)),
            [AuditActions.AuditExport] = () => ReaderAsync(async r =>
            {
                using var stream = new MemoryStream();
                await r.ExportAsync(Callers.With(Permissions.AuditExport), TenantId.Default, AuditRange.All, stream, Ct);
            }),
            [AuditActions.AuditVerify] = () => ReaderAsync(async r => await r.VerifyAsync(Callers.With(Permissions.AuditVerify), TenantId.Default, AuditRange.All, Ct)),
            [AuditActions.AuthorizationRefused] = () => ReaderAsync(async r =>
            {
                var read = async () => await r.ReadAsync(Callers.With(), TenantId.Default, AuditRange.All, Ct).ToListAsync(Ct);
                await AwesomeAssertions.AssertionExtensions.Should(read).ThrowAsync<PermissionDeniedException>();
            }),
            [AuditActions.TenantUnresolved] = UnresolvedAsync,
            [AuditActions.OutboundBlocked] = OutboundAsync,
            [AuditActions.RunReconstruct] = ReconstructAsync,
            [AuditActions.ApprovalRequested] = () => ApprovalAsync("user:lead"),
            [AuditActions.ApprovalDecision] = () => ApprovalAsync("user:lead"),
            [AuditActions.ApprovalDecisionRefused] = () => ApprovalAsync("user:mallory"),
            [AuditActions.ApprovalEscalated] = EscalationAsync,
            [AuditActions.PolicyUnavailable] = PolicyUnavailableAsync,
            [AuditActions.PolicyChange] = () => LifecycleAsync(async (admin, caller, tenant) => await admin.UpdateApprovalPolicyAsync(caller, tenant,
                new TenantApprovalPolicy { Rules = [new TenantApprovalRule { Subject = "tool:refund_order", Assignees = ["group:leads"] }] }, Ct)),
            [AuditActions.GuardrailVerdict] = GuardrailAsync,
            [AuditActions.SandboxExecution] = SandboxExecutionAsync,
            [AuditActions.QuotaChange] = () => LifecycleAsync((admin, caller, tenant) => admin.UpdateQuotasAsync(caller, tenant, [new QuotaLimit(QuotaKind.ConcurrentRuns, 3)], Ct)),
            [AuditActions.TenantSuspend] = () => LifecycleAsync((admin, caller, tenant) => admin.SuspendAsync(caller, tenant, "maintenance", Ct)),
            [AuditActions.TenantResume] = () => LifecycleAsync(async (admin, caller, tenant) =>
            {
                await admin.SuspendAsync(caller, tenant, "maintenance", Ct);
                await admin.ResumeAsync(caller, tenant, Ct);
            }),
            [AuditActions.TenantDelete] = () => LifecycleAsync(async (admin, caller, tenant) => await admin.RequestDeletionAsync(caller, tenant, Ct)),
            [AuditActions.TenantExport] = () => LifecycleAsync(async (admin, caller, tenant) => await admin.ExportAsync(caller, tenant, new MemoryStream(), Ct)),
            [AuditActions.DataDelete] = () => LifecycleAsync(async (admin, caller, tenant) => await admin.DeleteUserMemoryAsync(caller, tenant, new UserId("user:bea"), Ct)),
            [AuditActions.RunsReadAllTenants] = AcrossTenantsAsync,
        };

    /// <summary>The actions of design 09, section 8.1, in the order of its table, read from the design document; Prism AI Workflow's own actions,
    /// which its adapter writes under their own names, are not among them.</summary>
    public static IReadOnlyList<string> DesignTable()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), "design", "Prism-Agents", "design", "09-tenancy-security-and-audit.md")).ReplaceLineEndings("\n");
        var start = text.IndexOf("### 8.1", StringComparison.Ordinal);
        var end = text.IndexOf("### 8.2", start, StringComparison.Ordinal);
        var actions = new List<string>();
        foreach (var row in text[start..end].Split('\n').Where(l => l.StartsWith("| `", StringComparison.Ordinal)))
        {
            var first = row.Split('|')[1];
            actions.AddRange(ActionName().Matches(first).Select(m => m.Groups[1].Value));
        }

        return actions;
    }

    // An operation of tenant administration (WP-3.10), by a caller granted every permission, on a tenant of its own.
    private static async Task<IReadOnlyList<AuditRecord>> LifecycleAsync(Func<ITenantAdministration, ClaimsPrincipal, TenantId, ValueTask> act)
    {
        await using var host = await RunHosts.MultiTenantAsync();
        var acme = new TenantId("acme");
        await host.Services.GetRequiredService<ITenantStore>().CreateAsync(acme, new NewTenant { CreatedAt = host.Time.GetUtcNow() }, Ct);
        await act(host.Services.GetRequiredService<ITenantAdministration>(), Callers.Of("acme"), acme);
        return await RecordsAsync(host.Services, acme);
    }

    // A read across tenants (WP-3.6), audited in the system chain.
    private static async Task<IReadOnlyList<AuditRecord>> AcrossTenantsAsync()
    {
        await using var host = await RunHosts.MultiTenantAsync();
        await host.Services.GetRequiredService<IRunReader>().ListAcrossTenantsAsync(Callers.Of("ops"), new ManagementRunQuery(), Ct);
        return await RecordsAsync(host.Services, TenantId.System);
    }

    /// <summary>The records of a tenant in the host.</summary>
    public static async Task<IReadOnlyList<AuditRecord>> RecordsAsync(IServiceProvider services, TenantId tenant) =>
        await services.GetRequiredService<IAuditStore>().ReadAsync(tenant, AuditRange.All, Ct).ToListAsync(Ct);

    [GeneratedRegex(@"`([a-z_]+\.[a-z_]+)`")]
    private static partial Regex ActionName();

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "design", "Prism-Agents")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("The repository's design folder was not found above the test's directory.");
    }

    private static async Task<IReadOnlyList<AuditRecord>> RunAsync(ScriptedResponse[] script)
    {
        await using var rig = await Steppers.RigAsync(script, runHost: true);
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Steppers.Ask()] }, Ct);
        await handle.WaitAsync(Ct);
        return await RecordsAsync(rig.Host.Services, handle.Tenant);
    }

    private static async Task<IReadOnlyList<AuditRecord>> SettingsAsync()
    {
        await using var host = await RunHosts.MultiTenantAsync();
        var admin = host.Services.GetRequiredService<ITenantAdministration>();
        var acme = new TenantId("acme");
        await admin.CreateAsync(Callers.Operator, acme, new NewTenant { CreatedAt = host.Time.GetUtcNow() }, Ct);
        await admin.UpdateSettingsAsync(Callers.Operator, acme, new TenantSettings { LimitCeiling = RunLimits.Default with { MaxSteps = 12 } }, expectedVersion: 0, Ct);
        return await RecordsAsync(host.Services, acme);
    }

    // A run held by a run host that takes every control and can suspend, so that the control alone is what the scene does.
    private static async Task<IReadOnlyList<AuditRecord>> ControlAsync(Func<IRunControl, ClaimsPrincipal, RunId, ValueTask> act)
    {
        var host = Substitute.For<IRunHost>();
        host.Descriptor.Returns(new RunHostDescriptor("obliging", Durable: false, RunHostCapabilities.OperatorSuspend));
        await using var rig = await Steppers.RigAsync([ScriptedSteps.Answer("unused")], host: h => h.Authorizing().WithServices(s => s.AddSingleton(host)), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Steppers.Ask()] }, Ct);
        await act(rig.Host.Control(), Callers.Operator, handle.Id);
        return await RecordsAsync(rig.Host.Services, handle.Tenant);
    }

    // A step reconstructed for a caller with runs.read_content (WP-8.3).
    private static async Task<IReadOnlyList<AuditRecord>> ReconstructAsync()
    {
        await using var rig = await Steppers.RigAsync([ScriptedSteps.Answer("It shipped.")], host: h => h.Authorizing(), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Steppers.Ask()] }, Ct);
        await handle.WaitAsync(Ct);
        await rig.Host.Reader().ReconstructStepAsync(Callers.With(Permissions.RunsReadContent), handle.Id, 0, Ct);
        return await RecordsAsync(rig.Host.Services, handle.Tenant);
    }

    // http_fetch asked for the cloud's metadata address, which the outbound guard refuses (WP-2.9).
    private static async Task<IReadOnlyList<AuditRecord>> OutboundAsync()
    {
        var services = new ServiceCollection();
        services.AddPrismAgents();
        await using var provider = services.BuildServiceProvider();
        var tools = Prism.Agents.Tools.BuiltInTools.Create(t => t.AddHttpFetch(o => o.AllowedHosts.Add("*")));
        var run = RunId.New(TimeProvider.System);
        var fetch = (await tools.CreateToolsAsync(new Prism.Agents.Tools.ToolActivationContext(TenantId.Default, run, "support", null, provider), Ct)).Single();
        var context = new Prism.Agents.Tools.ToolContext
        {
            Tenant = TenantId.Default,
            Session = SessionId.New(TimeProvider.System),
            Run = run,
            Agent = "support",
            Step = 0,
            CallId = "c1",
            Logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            Services = provider,
        };
        var arguments = new Microsoft.Extensions.AI.AIFunctionArguments(new Dictionary<string, object?> { ["url"] = "https://169.254.169.254/latest/meta-data/" })
        {
            Context = new Dictionary<object, object?> { [typeof(Prism.Agents.Tools.ToolContext)] = context },
        };
        var call = async () => await fetch.InvokeAsync(arguments, Ct);
        await AwesomeAssertions.AssertionExtensions.Should(call).ThrowAsync<Prism.Agents.Tools.ToolException>();
        return await RecordsAsync(provider, TenantId.Default);
    }

    private static async Task<IReadOnlyList<AuditRecord>> ReaderAsync(Func<IAuditReader, Task> act)
    {
        await using var host = await AgentTestHost.Create().Authorizing().BuildAsync(Ct);
        await act(host.Services.GetRequiredService<IAuditReader>());
        return await RecordsAsync(host.Services, TenantId.Default);
    }

    // A call that waits for the approval of user:lead (WP-4.6, WP-4.11), decided by the decider: the lead's approval runs it, anyone else's is
    // refused and changes nothing.
    private static async Task<IReadOnlyList<AuditRecord>> ApprovalAsync(string decider)
    {
        await using var rig = await Steppers.RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead")), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Steppers.Ask("Refund order 42.")] }, Ct);
        var parked = await rig.StatusAsync(handle, RunStatus.WaitingForApproval);
        var decide = async () => await handle.DecideAsync(parked.Pending.Single().RequestId, ApprovalOutcome.Approve(decider), Ct);
        if (decider == "user:lead")
        {
            await decide();
            await handle.WaitAsync(Ct);
        }
        else
        {
            await AwesomeAssertions.AssertionExtensions.Should(decide).ThrowAsync<AgentException>();
        }

        return await RecordsAsync(rig.Host.Services, handle.Tenant);
    }

    // An approval whose time passes with escalation approvers (WP-4.8): the host offers it to them as well, and audits the escalation.
    private static async Task<IReadOnlyList<AuditRecord>> EscalationAsync()
    {
        await using var rig = await Steppers.RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead").ExpiresAfter(TimeSpan.FromHours(1)).EscalateTo("user:boss")), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Steppers.Ask("Refund order 42.")] }, Ct);
        await rig.StatusAsync(handle, RunStatus.WaitingForApproval);
        rig.Host.Time.Advance(TimeSpan.FromHours(1) + TimeSpan.FromMinutes(1));
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(20));
        while (!(await RecordsAsync(rig.Host.Services, handle.Tenant)).Any(r => r.Action == AuditActions.ApprovalEscalated))
        {
            await Task.Delay(10, patience.Token);
        }

        return await RecordsAsync(rig.Host.Services, handle.Tenant);
    }

    // A tenant's approval policy that cannot be read (WP-4.9): the call that a rule covers waits, and the failure is audited.
    private static async Task<IReadOnlyList<AuditRecord>> PolicyUnavailableAsync()
    {
        var broken = Substitute.For<IApprovalPolicyOverrides>();
        broken.GetAsync(default, default!, default, default).ReturnsForAnyArgs<ValueTask<IReadOnlyList<TenantApprovalRule>>>(_ => throw new TimeoutException("the store did not answer"));
        await using var rig = await Steppers.RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead")), h => h.WithServices(s => s.AddSingleton(broken)), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Steppers.Ask("Refund order 42.")] }, Ct);
        await rig.StatusAsync(handle, RunStatus.WaitingForApproval);
        return await RecordsAsync(rig.Host.Services, handle.Tenant);
    }

    // An input guardrail that blocks the run's input (WP-2.8): the start is refused before any model call, with the guardrail's verdict audited.
    private static async Task<IReadOnlyList<AuditRecord>> GuardrailAsync()
    {
        var guardrail = new InputGuardrail("pii", _ => new GuardrailVerdict.Block("it mentions a card number"));
        await using var rig = await Steppers.RigAsync([ScriptedSteps.Answer("unused")], a => a.AddGuardrail(guardrail), runHost: true);
        var start = () => rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Steppers.Ask("My card is 4111-1111.")] }, Ct).AsTask();
        await AwesomeAssertions.AssertionExtensions.Should(start).ThrowAsync<RunRefusedException>();
        return await RecordsAsync(rig.Host.Services, TenantId.Default);
    }

    // A call of execute_code that runs in the fake provider's sandbox (WP-6.8): its execution is audited with a hash of the code.
    private static async Task<IReadOnlyList<AuditRecord>> SandboxExecutionAsync()
    {
        await using var rig = await Sandboxes.CodeTools.RigAsync(Sandboxes.CodeTools.Fake(), [Sandboxes.CodeTools.Call("print hello", "c1"), ScriptedSteps.Answer("Done.")]);
        await rig.Host.Runner.RunAsync(new RunRequest { Agent = "support", Input = [Steppers.Ask("Run it.")] }, Ct);
        return await RecordsAsync(rig.Host.Services, rig.Host.Tenant);
    }

    private static async Task<IReadOnlyList<AuditRecord>> UnresolvedAsync()
    {
        await using var host = await RunHosts.MultiTenantAsync(b => b.WithServices(s => s.AddSingleton(TenantResolvers.From(_ => null))));
        var start = () => host.Runner.StartAsync(RunHosts.Request("acme"), Ct).AsTask();
        await AwesomeAssertions.AssertionExtensions.Should(start).ThrowAsync<RunRefusedException>();
        return await RecordsAsync(host.Services, TenantId.System);
    }
}
