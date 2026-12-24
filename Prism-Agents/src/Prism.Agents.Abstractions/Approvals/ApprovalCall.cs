using System.Text.Json;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.Approvals;

/// <summary>A call as an approval rule's predicate (<see cref="ApprovalRule.When"/>) sees it at screening (design 08, section 4.1): the tool,
/// the arguments as the stages before it left them, where the call came from, and whose run it is.</summary>
/// <param name="Tenant">The run's tenant.</param>
/// <param name="Run">The run.</param>
/// <param name="Agent">The agent.</param>
/// <param name="Step">The step.</param>
/// <param name="CallId">The call.</param>
/// <param name="Tool">The tool's descriptor.</param>
/// <param name="Arguments">The arguments.</param>
/// <param name="Origin">Where the call came from.</param>
/// <param name="User">The user the run acts for.</param>
public sealed record ApprovalCall(TenantId Tenant, RunId Run, string Agent, int Step, string CallId, ToolDescriptor Tool, JsonElement Arguments, ToolCallOrigin Origin,
    string? User);
