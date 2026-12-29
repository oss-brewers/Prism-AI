using Prism.Studio.Kernel;
using Prism.Studio.Planes;
using Prism.Studio.Testing;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Contract.Tests;

/// <summary>A binding of the three planes under test, and the agent it knows: one that asks for one approval, assigned to
/// <c>group:approvers</c>.</summary>
public interface IPlaneBinding
{
    IModelPlane Models { get; }

    IAgentPlane Agents { get; }

    IRunPlane Runs { get; }
}

/// <summary>The principals and names a contract uses; each test takes workspaces of its own, so that tests sharing a binding never meet.</summary>
public static class Contract
{
    public const string Agent = "helper";

    public const string AgentVersion = "1";

    public const string ApproverGroup = "approvers";

    public static WorkspaceId NewWorkspace() => new("c" + Guid.NewGuid().ToString("N")[..12]);

    public static Principal Member(WorkspaceId workspace, WorkspaceRole role, params string[] groups) =>
        new Principal(workspace, "user:ana", PrincipalKind.User) { Groups = groups }.WithPermissions(PermissionMap.For(role));

    public static Principal Provisioning(WorkspaceId workspace) =>
        new Principal(workspace, "system:provisioning", PrincipalKind.System)
            .WithPermissions(PermissionMap.Components.SelectMany(c => PermissionMap.ForSystem("provisioning", c)));

    public static async Task<AgentRunInfo> WaitForAsync(IAgentPlane agents, Principal by, RunId run, string status, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(60);
        AgentRunInfo? info = null;
        while (DateTimeOffset.UtcNow < deadline)
        {
            info = await agents.GetRunAsync(by, run, ct);
            if (info?.Status == status && (status != "WaitingForApproval" || info.Pending.Count > 0))
            {
                return info;
            }

            await Task.Delay(100, ct);
        }

        throw new TimeoutException($"The run is {info?.Status ?? "unknown"}, not {status}.");
    }
}

/// <summary>The fakes of <c>Prism.Studio.Testing</c>, new for each test.</summary>
public sealed class FakeBinding : IPlaneBinding
{
    public IModelPlane Models { get; } = new FakeModelPlane();

    public IAgentPlane Agents { get; } = new FakeAgentPlane().AddAgent(new FakeAgent(Contract.Agent, Contract.AgentVersion)
    {
        ApprovalAssignees = ["group:" + Contract.ApproverGroup],
    });

    public IRunPlane Runs { get; } = new FakeRunPlane();
}
