using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents.Approvals;
using Prism.Agents.Audit;
using Prism.Agents.Definition;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway.Testing;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>An agent with the tools <c>find_order</c> (read-only) and <c>refund_order</c> (state-changing) and the built-in <c>ask_user</c>,
/// running on the Prism AI Workflow host over Prism Gateway's scripted model, with a recording audit trail and an authorizer that grants each
/// caller the permissions its claims name (WP-4.7 to WP-4.10). Processes share one rig of stores, so a second process resumes the first's runs.</summary>
internal sealed class AgentRig : IAsyncDisposable
{
    public static readonly JsonElement OrderSchema = JsonElement.Parse("""{"type":"object","properties":{"number":{"type":"string"}},"required":["number"],"additionalProperties":false}""");

    private readonly GatewayTestHost _models;
    private readonly Action<AgentBuilder> _agent;
    private readonly Action<WorkflowProcessOptions>? _configure;

    private AgentRig(GatewayTestHost models, Action<AgentBuilder> agent, Action<WorkflowProcessOptions>? configure)
    {
        _models = models;
        _agent = agent;
        _configure = configure;
    }

    public WorkflowHostRig Stores { get; } = new();

    public FakeTool Find { get; } = new FakeTool("find_order", "Finds an order.", OrderSchema).Returns("Order 42: shipped.");

    public FakeTool Refund { get; } = new FakeTool("refund_order", "Refunds an order.", OrderSchema).Returns("Refunded.");

    public RecordingAuditWriter Audit { get; } = new();

    public WorkflowHostProcess Process { get; private set; } = null!;

    public IRunControl Control => Process.Services.GetRequiredService<IRunControl>();

    public IRunHost Host => Process.Host;

    public IStepJournal Journal => Process.Services.GetRequiredService<IStepJournal>();

    /// <summary>A rig with one process, whose agent <c>support</c> has the rules <paramref name="agent"/> adds.</summary>
    public static async Task<AgentRig> StartAsync(ScriptedResponse[] script, Action<AgentBuilder>? agent = null, Action<WorkflowProcessOptions>? configure = null)
    {
        // The gateway's clock starts now: Prism AI Workflow and the engine run on the system clock, against which a call's deadline is set.
        var models = await GatewayTestHost.Create().WithTenant(Runs.Tenant.Value).StartingAt(DateTimeOffset.UtcNow).WithModel("helper", script).BuildAsync();
        var rig = new AgentRig(models, agent ?? (_ => { }), configure);
        rig.Process = await rig.StartProcessAsync("a");
        return rig;
    }

    /// <summary>Starts another process over the rig's stores.</summary>
    public Task<WorkflowHostProcess> StartProcessAsync(string name) => Stores.StartAsync(name, o =>
    {
        o.Agents = a =>
        {
            a.Tenancy.SingleTenant(Runs.Tenant.Value);
            a.Approvals.DefaultExpiry = TimeSpan.FromHours(1);
        };
        o.AgentsBuilder = agents => agents.AddAgent("support", a =>
        {
            a.WithInstructions("You resolve order problems.").UseModel("scripted/helper")
                .AddTool(Find, ToolRisk.ReadOnly).AddTool(Refund, ToolRisk.StateChanging).AddTool(RuntimeTools.AskUser());
            _agent(a);
        });
        o.Services += s =>
        {
            s.AddSingleton(_models.Gateway);
            s.AddSingleton(_models.Catalogue);
            s.Replace(ServiceDescriptor.Singleton<IPermissionAuthorizer>(new ClaimsAuthorizer()));
            s.Replace(ServiceDescriptor.Singleton<IAuditWriter>(Audit));
        };
        o.Workflow = host => host.ConfigureWorkflow(w => w.Approvals.SweepIntervalSeconds = 1);
        _configure?.Invoke(o);
    });

    /// <summary>Starts a run of <c>support</c> for the user <c>cust-1</c>.</summary>
    public async Task<RunHandle> StartRunAsync(string text = "Refund order 42.", string user = "cust-1") =>
        await Process.Services.GetRequiredService<IAgentRunner>().StartAsync(new RunRequest
        {
            Agent = "support",
            Input = [new ChatMessage(ChatRole.User, text)],
            User = new RunPrincipal(new UserId(user)),
        }, Runs.Ct);

    public Task<RunHostState> StateAsync(RunId run, Func<RunHostState, bool> until, IRunHost? host = null) => Runs.StateAsync(host ?? Host, run, until);

    public Task<RunHostState> ParkedAsync(RunId run, RunStatus status = RunStatus.WaitingForApproval, IRunHost? host = null) =>
        StateAsync(run, s => s.Status == status && s.Pending.Count > 0, host);

    public async Task<RunResult> ResultAsync(RunHandle handle) => await handle.WaitAsync(Runs.Ct).AsTask().WaitAsync(Runs.Patience, Runs.Ct);

    public async Task<ToolCallView> CallAsync(RunId run, string callId, int step = 0, WorkflowHostProcess? process = null) =>
        (await (process?.Services.GetRequiredService<IStepJournal>() ?? Journal).ReadAsync(Runs.Tenant, run, step, Runs.Ct)).Step!.Calls.Single(c => c.CallId == callId);

    /// <summary>The tool results the model read in the run's session, in order.</summary>
    public async Task<List<string>> ToolResultsAsync(RunHandle handle)
    {
        var results = new List<string>();
        await foreach (var message in Process.Services.GetRequiredService<ISessionStore>().ReadMessagesAsync(Runs.Tenant, handle.Session, MessageRange.All, Runs.Ct))
        {
            results.AddRange(message.ToChatMessage().Contents.OfType<FunctionResultContent>().Select(r => r.Result?.ToString() ?? string.Empty));
        }

        return results;
    }

    public async ValueTask DisposeAsync()
    {
        await Stores.DisposeAsync();
        await _models.DisposeAsync();
    }
}

/// <summary>Callers of the run controls: a name, the roles it holds as groups, and the permissions its claims grant (<see cref="ClaimsAuthorizer"/>).</summary>
internal static class Callers
{
    public static ClaimsPrincipal Of(string name, IEnumerable<string>? permissions = null, params string[] roles)
    {
        var claims = new List<Claim> { new("sub", name), new(ClaimTypes.Name, name) };
        claims.AddRange((permissions ?? [Permissions.ApprovalsDecide, Permissions.RunsReadContent, Permissions.RunsAnswer]).Select(p => new Claim("permission", p)));
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
    }
}

/// <summary>Grants a caller the permissions its <c>permission</c> claims name.</summary>
internal sealed class ClaimsAuthorizer : IPermissionAuthorizer
{
    public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) =>
        ValueTask.FromResult(caller.HasClaim("permission", permission));
}
